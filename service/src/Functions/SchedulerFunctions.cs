using System.Text.Json;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using UpsSync.Models;
using UpsSync.Storage;
using UpsSync.Sync;

namespace UpsSync.Functions;

public sealed class SchedulerFunctions
{
    private readonly SyncStore _store;
    private readonly SyncEngine _engine;
    private readonly ILogger<SchedulerFunctions> _log;

    public SchedulerFunctions(SyncStore store, SyncEngine engine, ILogger<SchedulerFunctions> log)
    {
        _store = store;
        _engine = engine;
        _log = log;
    }

    /// <summary>Prüft alle 5 Minuten, welche Profile gemäss Zeitplan fällig sind, und reiht sie ein.</summary>
    [Function("Scheduler")]
    public async Task Scheduler([TimerTrigger("0 */5 * * * *")] TimerInfo timer, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (p, _, runningRunId, runningSince, _) in await _store.ListProfilesRawAsync(ct))
        {
            if (!p.Enabled) continue;
            try
            {
                var from = p.LastScheduledUtc ?? now.AddMinutes(-5);
                if (from < now.AddDays(-1)) from = now.AddMinutes(-5); // nach langem Stillstand nicht alles nachholen
                var due = ScheduleEvaluator.IsDue(p.Schedule, from, now);
                var busy = !string.IsNullOrEmpty(runningRunId) && runningSince > now.AddHours(-3);
                if (due && !busy)
                {
                    var run = new RunRecord { RunId = SyncStore.NewRunId(), ProfileId = p.Id, ProfileName = p.Name, Trigger = RunTrigger.Schedule, StartedBy = "Zeitplan" };
                    await _store.SaveRunAsync(run, ct);
                    await _store.AddEnqueueAsync(new RunRequest { RunId = run.RunId, ProfileId = p.Id }, ct);
                    _log.LogInformation("Profil {Name} eingereiht ({RunId})", p.Name, run.RunId);
                }
                else if (due) _log.LogInformation("Profil {Name} fällig, aber noch in Arbeit – übersprungen", p.Name);
                await _store.UpdateScheduleInfoAsync(p.Id, now, ScheduleEvaluator.Next(p.Schedule, now), ct);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Zeitplan von Profil {Name} konnte nicht ausgewertet werden", p.Name);
            }
        }

        // Einmal täglich alte Läufe und Protokolle entfernen
        var settings = await _store.GetSettingsAsync(ct);
        if (settings.LastCleanupUtc == null || settings.LastCleanupUtc < now.AddDays(-1))
        {
            var removed = await _store.CleanupAsync(settings.RetentionDays, ct);
            settings.LastCleanupUtc = now;
            await _store.SaveSettingsAsync(settings, ct);
            _log.LogInformation("Aufräumen: {Count} alte Läufe entfernt", removed);
        }
    }

    /// <summary>Führt einen eingereihten Lauf aus.</summary>
    [Function("Runner")]
    public async Task Runner([QueueTrigger("ups-sync-runs", Connection = "AzureWebJobsStorage")] string message, CancellationToken ct)
    {
        var req = JsonSerializer.Deserialize<RunRequest>(message, Json.Options);
        if (req == null) return;
        var run = await _store.GetRunAsync(req.RunId, ct) ?? new RunRecord { RunId = req.RunId, ProfileId = req.ProfileId };
        if (run.Status is RunStatus.Succeeded or RunStatus.Warning or RunStatus.Failed) return; // bereits erledigt (Wiederholung)

        var entity = await _store.GetProfileEntityAsync(req.ProfileId, ct);
        if (entity == null)
        {
            run.Status = RunStatus.Failed;
            run.Message = "Profil existiert nicht mehr.";
            run.EndedUtc = DateTimeOffset.UtcNow;
            await _store.SaveRunAsync(run, ct);
            return;
        }
        if (!await _store.TryAcquireAsync(req.ProfileId, req.RunId, ct))
        {
            run.Status = RunStatus.Failed;
            run.Message = "Für dieses Profil läuft bereits ein Abgleich.";
            run.EndedUtc = DateTimeOffset.UtcNow;
            await _store.SaveRunAsync(run, ct);
            return;
        }

        var profile = entity.Value.Profile;
        var deltaLink = entity.Value.Entity.GetString("DeltaLink");
        var settings = await _store.GetSettingsAsync(ct);
        run.ProfileName = profile.Name;
        run.Status = RunStatus.Running;
        run.StartedUtc = DateTimeOffset.UtcNow;
        run.Full = req.Full;
        run.DryRun = req.DryRun || profile.DryRunOnly;
        await _store.SaveRunAsync(run, ct);

        string? newDelta = null;
        var clearDelta = false;
        try
        {
            (newDelta, clearDelta) = await _engine.RunAsync(profile, run, deltaLink, settings, ct);
            run.Status = run.Errors > 0 ? RunStatus.Warning : run.Conflicts > 0 ? RunStatus.Warning : RunStatus.Succeeded;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Lauf {RunId} fehlgeschlagen", run.RunId);
            run.Status = RunStatus.Failed;
            run.Message = ex is Infrastructure.RestException re ? re.ShortMessage : ex.Message;
        }
        finally
        {
            run.EndedUtc = DateTimeOffset.UtcNow;
            await _store.SaveRunAsync(run, CancellationToken.None);
            await _store.ReleaseAsync(req.ProfileId, run, newDelta, clearDelta, CancellationToken.None);
        }
    }
}
