using System.Text.Json;
using Azure;
using Azure.Core;
using Azure.Data.Tables;
using Azure.Storage.Queues;
using UpsSync.Infrastructure;
using UpsSync.Models;

namespace UpsSync.Storage;

/// <summary>
/// Ablage in Azure Table Storage (Zugriff nur per Managed Identity, keine Schlüssel).
/// Tabellen: SyncProfiles, SyncRuns, SyncLogs, SyncState, SyncSettings.
/// </summary>
public sealed class SyncStore
{
    private readonly TableClient _profiles, _runs, _logs, _state, _settings;
    private readonly QueueClient _queue;
    private bool _initialized;

    public SyncStore(ServiceConfig config, TokenCredential credential)
    {
        var tableUri = new Uri($"https://{config.StorageAccountName}.table.core.windows.net");
        var svc = new TableServiceClient(tableUri, credential);
        _profiles = svc.GetTableClient("SyncProfiles");
        _runs = svc.GetTableClient("SyncRuns");
        _logs = svc.GetTableClient("SyncLogs");
        _state = svc.GetTableClient("SyncState");
        _settings = svc.GetTableClient("SyncSettings");
        _queue = new QueueClient(new Uri($"https://{config.StorageAccountName}.queue.core.windows.net/{config.QueueName}"), credential,
            new QueueClientOptions { MessageEncoding = QueueMessageEncoding.Base64 });
    }

    public async Task EnsureAsync(CancellationToken ct = default)
    {
        if (_initialized) return;
        foreach (var t in new[] { _profiles, _runs, _logs, _state, _settings })
            await t.CreateIfNotExistsAsync(ct);
        await _queue.CreateIfNotExistsAsync(cancellationToken: ct);
        _initialized = true;
    }

    // ---------- Profile ----------
    private const string ProfilePk = "profile";

    public async Task<List<(SyncProfile Profile, ETag ETag, string? RunningRunId, DateTimeOffset? RunningSince, string? DeltaLink)>> ListProfilesRawAsync(CancellationToken ct)
    {
        await EnsureAsync(ct);
        var list = new List<(SyncProfile, ETag, string?, DateTimeOffset?, string?)>();
        await foreach (var e in _profiles.QueryAsync<TableEntity>(x => x.PartitionKey == ProfilePk, cancellationToken: ct))
            list.Add((Deserialize<SyncProfile>(e), e.ETag, e.GetString("RunningRunId"), e.GetDateTimeOffset("RunningSince"), e.GetString("DeltaLink")));
        return list;
    }

    public async Task<List<SyncProfile>> ListProfilesAsync(CancellationToken ct) =>
        (await ListProfilesRawAsync(ct)).Select(x => x.Profile).OrderBy(p => p.Name).ToList();

    public async Task<(SyncProfile Profile, TableEntity Entity)?> GetProfileEntityAsync(string id, CancellationToken ct)
    {
        await EnsureAsync(ct);
        var resp = await _profiles.GetEntityIfExistsAsync<TableEntity>(ProfilePk, id, cancellationToken: ct);
        if (!resp.HasValue || resp.Value == null) return null;
        return (Deserialize<SyncProfile>(resp.Value), resp.Value);
    }

    public async Task<SyncProfile?> GetProfileAsync(string id, CancellationToken ct) => (await GetProfileEntityAsync(id, ct))?.Profile;

    /// <summary>Speichert die Konfiguration; Laufzeitfelder (Sperre, deltaLink) bleiben erhalten.</summary>
    public async Task SaveProfileAsync(SyncProfile p, CancellationToken ct, bool resetDelta = false)
    {
        await EnsureAsync(ct);
        var existing = await GetProfileEntityAsync(p.Id, ct);
        var e = existing?.Entity ?? new TableEntity(ProfilePk, p.Id);
        e["Json"] = JsonSerializer.Serialize(p, Json.Options);
        if (resetDelta) e["DeltaLink"] = null;
        await _profiles.UpsertEntityAsync(e, TableUpdateMode.Replace, ct);
    }

    public async Task DeleteProfileAsync(string id, CancellationToken ct)
    {
        await EnsureAsync(ct);
        await _profiles.DeleteEntityAsync(ProfilePk, id, cancellationToken: ct);
        await foreach (var s in _state.QueryAsync<TableEntity>(x => x.PartitionKey == id, select: new[] { "PartitionKey", "RowKey" }, cancellationToken: ct))
            await _state.DeleteEntityAsync(s.PartitionKey, s.RowKey, cancellationToken: ct);
    }

    /// <summary>Setzt die Laufsperre atomar (ETag). False, wenn bereits ein Lauf aktiv ist.</summary>
    public async Task<bool> TryAcquireAsync(string profileId, string runId, CancellationToken ct)
    {
        var current = await GetProfileEntityAsync(profileId, ct);
        if (current == null) return false;
        var e = current.Value.Entity;
        var running = e.GetString("RunningRunId");
        var since = e.GetDateTimeOffset("RunningSince");
        if (!string.IsNullOrEmpty(running) && running != runId && since > DateTimeOffset.UtcNow.AddHours(-3)) return false;
        e["RunningRunId"] = runId;
        e["RunningSince"] = DateTimeOffset.UtcNow;
        try
        {
            await _profiles.UpdateEntityAsync(e, e.ETag, TableUpdateMode.Replace, ct);
            return true;
        }
        catch (RequestFailedException ex) when (ex.Status == 412)
        {
            return false;
        }
    }

    public async Task ReleaseAsync(string profileId, RunRecord run, string? newDeltaLink, bool clearDelta, CancellationToken ct)
    {
        for (var i = 0; i < 5; i++)
        {
            var current = await GetProfileEntityAsync(profileId, ct);
            if (current == null) return;
            var (p, e) = current.Value;
            p.LastRunId = run.RunId;
            p.LastRunStatus = run.Status.ToString();
            p.LastRunUtc = run.EndedUtc;
            p.LastRunSummary = $"{run.Checked} geprüft · {run.Changed} geändert" +
                               (run.Conflicts > 0 ? $" · {run.Conflicts} Konflikte" : "") + (run.Errors > 0 ? $" · {run.Errors} Fehler" : "");
            e["Json"] = JsonSerializer.Serialize(p, Json.Options);
            e["RunningRunId"] = null;
            e["RunningSince"] = null;
            if (newDeltaLink != null) e["DeltaLink"] = newDeltaLink;
            if (clearDelta) e["DeltaLink"] = null;
            try
            {
                await _profiles.UpdateEntityAsync(e, e.ETag, TableUpdateMode.Replace, ct);
                return;
            }
            catch (RequestFailedException ex) when (ex.Status == 412) { /* erneut lesen */ }
        }
    }

    public async Task UpdateScheduleInfoAsync(string profileId, DateTimeOffset lastScheduled, DateTimeOffset? next, CancellationToken ct)
    {
        for (var i = 0; i < 5; i++)
        {
            var current = await GetProfileEntityAsync(profileId, ct);
            if (current == null) return;
            var (p, e) = current.Value;
            p.LastScheduledUtc = lastScheduled;
            p.NextRunUtc = next;
            e["Json"] = JsonSerializer.Serialize(p, Json.Options);
            try
            {
                await _profiles.UpdateEntityAsync(e, e.ETag, TableUpdateMode.Replace, ct);
                return;
            }
            catch (RequestFailedException ex) when (ex.Status == 412) { }
        }
    }

    // ---------- Läufe ----------
    private const string RunPk = "run";

    /// <summary>RowKey absteigend nach Zeit, damit die neuesten Läufe zuerst kommen.</summary>
    public static string NewRunId() => $"{DateTime.MaxValue.Ticks - DateTime.UtcNow.Ticks:D19}-{Guid.NewGuid().ToString("N")[..6]}";

    public async Task SaveRunAsync(RunRecord run, CancellationToken ct)
    {
        await EnsureAsync(ct);
        var e = new TableEntity(RunPk, run.RunId) { ["Json"] = JsonSerializer.Serialize(run, Json.Options), ["ProfileId"] = run.ProfileId };
        await _runs.UpsertEntityAsync(e, TableUpdateMode.Replace, ct);
    }

    public async Task<RunRecord?> GetRunAsync(string runId, CancellationToken ct)
    {
        await EnsureAsync(ct);
        var resp = await _runs.GetEntityIfExistsAsync<TableEntity>(RunPk, runId, cancellationToken: ct);
        return resp.HasValue && resp.Value != null ? Deserialize<RunRecord>(resp.Value) : null;
    }

    public async Task<List<RunRecord>> ListRunsAsync(string? profileId, int top, CancellationToken ct)
    {
        await EnsureAsync(ct);
        var list = new List<RunRecord>();
        var filter = profileId == null
            ? TableClient.CreateQueryFilter($"PartitionKey eq {RunPk}")
            : TableClient.CreateQueryFilter($"PartitionKey eq {RunPk} and ProfileId eq {profileId}");
        await foreach (var e in _runs.QueryAsync<TableEntity>(filter, maxPerPage: Math.Min(top, 1000), cancellationToken: ct))
        {
            list.Add(Deserialize<RunRecord>(e));
            if (list.Count >= top) break;
        }
        return list;
    }

    public async Task AddEnqueueAsync(RunRequest req, CancellationToken ct)
    {
        await EnsureAsync(ct);
        await _queue.SendMessageAsync(JsonSerializer.Serialize(req, Json.Options), ct);
    }

    // ---------- Protokoll ----------
    public async Task AddLogsAsync(string runId, IReadOnlyList<LogEntry> entries, int offset, CancellationToken ct)
    {
        if (entries.Count == 0) return;
        await EnsureAsync(ct);
        for (var i = 0; i < entries.Count; i += 100)
        {
            var batch = entries.Skip(i).Take(100)
                .Select((le, j) => new TableTransactionAction(TableTransactionActionType.UpsertReplace,
                    new TableEntity(runId, $"{offset + i + j:D7}")
                    {
                        ["Json"] = JsonSerializer.Serialize(le, Json.Options),
                        ["Kind"] = le.Kind.ToString()
                    }))
                .ToList();
            await _logs.SubmitTransactionAsync(batch, ct);
        }
    }

    public async Task<List<LogEntry>> GetLogsAsync(string runId, string? kind, int top, CancellationToken ct)
    {
        await EnsureAsync(ct);
        var filter = string.IsNullOrEmpty(kind)
            ? TableClient.CreateQueryFilter($"PartitionKey eq {runId}")
            : TableClient.CreateQueryFilter($"PartitionKey eq {runId} and Kind eq {kind}");
        var list = new List<LogEntry>();
        await foreach (var e in _logs.QueryAsync<TableEntity>(filter, cancellationToken: ct))
        {
            list.Add(Deserialize<LogEntry>(e));
            if (list.Count >= top) break;
        }
        return list;
    }

    /// <summary>Entfernt Läufe und Protokolle, die älter als die Aufbewahrungsdauer sind.</summary>
    public async Task<int> CleanupAsync(int retentionDays, CancellationToken ct)
    {
        await EnsureAsync(ct);
        var cutoff = DateTimeOffset.UtcNow.AddDays(-retentionDays);
        var removed = 0;
        await foreach (var e in _runs.QueryAsync<TableEntity>(x => x.PartitionKey == RunPk, cancellationToken: ct))
        {
            var run = Deserialize<RunRecord>(e);
            if (run.QueuedUtc >= cutoff) continue;
            await foreach (var l in _logs.QueryAsync<TableEntity>(x => x.PartitionKey == run.RunId, select: new[] { "PartitionKey", "RowKey" }, cancellationToken: ct))
                await _logs.DeleteEntityAsync(l.PartitionKey, l.RowKey, cancellationToken: ct);
            await _runs.DeleteEntityAsync(e.PartitionKey, e.RowKey, cancellationToken: ct);
            removed++;
        }
        return removed;
    }

    // ---------- Sync-Zustand (letzter abgeglichener Wert je Benutzer und Zuordnung) ----------
    public async Task<Dictionary<string, string>> GetStateAsync(string profileId, string userId, CancellationToken ct)
    {
        var resp = await _state.GetEntityIfExistsAsync<TableEntity>(profileId, userId, cancellationToken: ct);
        if (!resp.HasValue || resp.Value == null) return new();
        var json = resp.Value.GetString("Values");
        return string.IsNullOrEmpty(json) ? new() : JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new();
    }

    public Task SaveStateAsync(string profileId, string userId, Dictionary<string, string> values, CancellationToken ct) =>
        _state.UpsertEntityAsync(new TableEntity(profileId, userId) { ["Values"] = JsonSerializer.Serialize(values) }, TableUpdateMode.Replace, ct);

    // ---------- Einstellungen ----------
    public async Task<ServiceSettings> GetSettingsAsync(CancellationToken ct)
    {
        await EnsureAsync(ct);
        var resp = await _settings.GetEntityIfExistsAsync<TableEntity>("settings", "global", cancellationToken: ct);
        return resp.HasValue && resp.Value != null ? Deserialize<ServiceSettings>(resp.Value) : new ServiceSettings();
    }

    public async Task SaveSettingsAsync(ServiceSettings s, CancellationToken ct)
    {
        await EnsureAsync(ct);
        s.MaxParallel = Math.Clamp(s.MaxParallel, 1, 32);
        s.RetentionDays = Math.Clamp(s.RetentionDays, 1, 365);
        s.MaxLogEntriesPerRun = Math.Clamp(s.MaxLogEntriesPerRun, 100, 50000);
        await _settings.UpsertEntityAsync(new TableEntity("settings", "global") { ["Json"] = JsonSerializer.Serialize(s, Json.Options) }, TableUpdateMode.Replace, ct);
    }

    private static T Deserialize<T>(TableEntity e) where T : new() =>
        JsonSerializer.Deserialize<T>(e.GetString("Json") ?? "{}", Json.Options) ?? new T();
}
