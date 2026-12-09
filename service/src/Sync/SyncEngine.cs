using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using UpsSync.Clients;
using UpsSync.Infrastructure;
using UpsSync.Models;
using UpsSync.Storage;

namespace UpsSync.Sync;

/// <summary>
/// Kern des Abgleichs. Pro Benutzer und Zuordnung wird der zuletzt abgeglichene Wert (als Hash) gespeichert.
/// Damit erkennt der beidseitige Sync, auf welcher Seite sich etwas geändert hat.
/// </summary>
public sealed class SyncEngine
{
    private readonly GraphClient _graph;
    private readonly SharePointProfileClient _spo;
    private readonly SyncStore _store;
    private readonly ILogger<SyncEngine> _log;

    public SyncEngine(GraphClient graph, SharePointProfileClient spo, SyncStore store, ILogger<SyncEngine> log)
    {
        _graph = graph;
        _spo = spo;
        _store = store;
        _log = log;
    }

    private sealed class RunContext
    {
        public required SyncProfile Profile { get; init; }
        public required RunRecord Run { get; init; }
        public required bool DryRun { get; init; }
        public required bool Full { get; init; }
        public required int MaxLogs { get; init; }
        public Dictionary<string, (string DataType, bool Multi, bool Synced)> Extensions { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public ConcurrentQueue<LogEntry> Logs { get; } = new();
        public int LogCount;
        public int Checked, Changed, Conflicts, Errors;
        public List<PreviewDecision>? Decisions { get; init; }

        public void AddLog(LogEntry e)
        {
            if (Interlocked.Increment(ref LogCount) <= MaxLogs) Logs.Enqueue(e);
        }
    }

    public static string[] SelectFields(SyncProfile p) =>
        new[] { "id", "userPrincipalName", "displayName", "onPremisesSyncEnabled" }
            .Concat(p.Mappings.Select(m => EntraAttributes.SelectField(m.EntraAttribute)))
            .Concat(TemplateFields(p))
            .Where(f => !f.Equals("manager", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private static IEnumerable<string> TemplateFields(SyncProfile p) =>
        p.Mappings.Where(m => m.Transform == TransformKind.Template && m.Direction == SyncDirection.ToUps && m.TransformParameter != null)
            .SelectMany(m => System.Text.RegularExpressions.Regex.Matches(m.TransformParameter!, @"\{([A-Za-z0-9_.\-]+)\}").Select(x => x.Groups[1].Value))
            .Where(f => !f.Equals("value", StringComparison.OrdinalIgnoreCase))
            .Select(f => f.Split('.')[0]);

    private static bool NeedsManager(SyncProfile p) => p.Mappings.Any(m => m.EntraAttribute.Equals("manager", StringComparison.OrdinalIgnoreCase));

    /// <summary>Führt einen Lauf aus. Rückgabe: neuer deltaLink (oder null) und ob der alte verworfen werden soll.</summary>
    public async Task<(string? NewDeltaLink, bool ClearDelta)> RunAsync(SyncProfile profile, RunRecord run, string? deltaLink, ServiceSettings settings, CancellationToken ct)
    {
        var ctx = new RunContext
        {
            Profile = profile, Run = run, DryRun = run.DryRun || profile.DryRunOnly, Full = run.Full, MaxLogs = settings.MaxLogEntriesPerRun,
            Extensions = await LoadExtensionsAsync(profile, ct)
        };
        var select = SelectFields(profile);
        var expandManager = NeedsManager(profile);
        var upsEveryUser = profile.Mappings.Any(m => m.Direction != SyncDirection.ToUps);
        var deltaPossible = profile.UseDelta && !upsEveryUser && !expandManager;
        string? newDelta = null;
        var clearDelta = false;
        var logOffset = 0;

        async Task FlushLogsAsync()
        {
            var batch = new List<LogEntry>();
            while (ctx.Logs.TryDequeue(out var e)) batch.Add(e);
            await _store.AddLogsAsync(run.RunId, batch, logOffset, ct);
            logOffset += batch.Count;
        }

        IAsyncEnumerable<JsonElement> users;
        if (deltaPossible && !ctx.Full && !string.IsNullOrEmpty(deltaLink))
        {
            HashSet<string> changed;
            try
            {
                (changed, newDelta) = await _graph.GetDeltaAsync(deltaLink, select, ct);
            }
            catch (RestException ex) when ((int)ex.Status is 400 or 410)
            {
                ctx.AddLog(new LogEntry { Kind = LogKind.Info, Result = "Delta-Token abgelaufen – vollständiger Abgleich" });
                return await RunFullAsync();
            }
            ctx.AddLog(new LogEntry { Kind = LogKind.Info, Result = $"Delta: {changed.Count} geänderte Benutzer im Verzeichnis" });
            if (changed.Count == 0)
            {
                await FinishAsync();
                return (ctx.DryRun ? null : newDelta, false);
            }
            var inScope = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await foreach (var u in _graph.ListUsersAsync(profile.Scope, new[] { "id" }, false, ct))
                inScope.Add(u.GetProperty("id").GetString()!);
            users = FetchUsersAsync(changed.Where(inScope.Contains), select, expandManager, ct);
            await ProcessAllAsync(users);
            await FinishAsync();
            return (ctx.DryRun ? null : newDelta, false);
        }

        return await RunFullAsync();

        async Task<(string?, bool)> RunFullAsync()
        {
            if (deltaPossible && !ctx.DryRun)
            {
                // deltaLink vor dem Abgleich holen: Änderungen während des Laufs gehen so nicht verloren.
                try { (_, newDelta) = await _graph.GetDeltaAsync(null, select, ct); }
                catch (RestException ex)
                {
                    _log.LogWarning("Delta nicht möglich: {Msg}", ex.ShortMessage);
                    ctx.AddLog(new LogEntry { Kind = LogKind.Info, Result = "Delta-Abfrage für diese Attribute nicht möglich – künftig vollständiger Abgleich" });
                    newDelta = null;
                    clearDelta = true;
                }
            }
            else clearDelta = !deltaPossible;
            await ProcessAllAsync(_graph.ListUsersAsync(profile.Scope, select, expandManager, ct));
            await FinishAsync();
            return (ctx.DryRun ? null : newDelta, clearDelta);
        }

        async Task ProcessAllAsync(IAsyncEnumerable<JsonElement> source)
        {
            var processed = 0;
            await Parallel.ForEachAsync(source, new ParallelOptions { MaxDegreeOfParallelism = settings.MaxParallel, CancellationToken = ct }, async (user, token) =>
            {
                await ProcessUserAsync(ctx, user, token);
                if (Interlocked.Increment(ref processed) % 500 == 0)
                {
                    run.Checked = ctx.Checked;
                    run.Changed = ctx.Changed;
                    await _store.SaveRunAsync(run, token);
                }
            });
            await FlushLogsAsync();
        }

        async Task FinishAsync()
        {
            await FlushLogsAsync();
            run.Checked = ctx.Checked;
            run.Changed = ctx.Changed;
            run.Conflicts = ctx.Conflicts;
            run.Errors = ctx.Errors;
            if (ctx.LogCount > ctx.MaxLogs)
                run.Message = $"Protokoll gekürzt: {ctx.LogCount - ctx.MaxLogs} weitere Einträge nicht gespeichert.";
        }
    }

    private async IAsyncEnumerable<JsonElement> FetchUsersAsync(IEnumerable<string> ids, string[] select, bool expandManager,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var id in ids)
        {
            var u = await _graph.GetUserAsync(id, select, expandManager, ct);
            if (u.HasValue) yield return u.Value;
        }
    }

    /// <summary>Vorschau für einen Benutzer, ohne zu schreiben.</summary>
    public async Task<List<PreviewDecision>> PreviewAsync(SyncProfile profile, string upn, CancellationToken ct)
    {
        var decisions = new List<PreviewDecision>();
        var user = await _graph.GetUserAsync(upn, SelectFields(profile), NeedsManager(profile), ct);
        if (user == null)
        {
            decisions.Add(new PreviewDecision { Attribute = "—", Action = $"Benutzer {upn} nicht gefunden" });
            return decisions;
        }
        var ctx = new RunContext
        {
            Profile = profile, Run = new RunRecord { RunId = "preview" }, DryRun = true, Full = true, MaxLogs = 1000,
            Extensions = await LoadExtensionsAsync(profile, ct), Decisions = decisions
        };
        await ProcessUserAsync(ctx, user.Value, ct);
        foreach (var e in ctx.Logs.Where(l => l.Kind == LogKind.Error))
            decisions.Add(new PreviewDecision { Attribute = e.Attribute ?? "—", Action = e.Result });
        return decisions;
    }

    private async Task<Dictionary<string, (string, bool, bool)>> LoadExtensionsAsync(SyncProfile p, CancellationToken ct)
    {
        var result = new Dictionary<string, (string, bool, bool)>(StringComparer.OrdinalIgnoreCase);
        if (!p.Mappings.Any(m => EntraAttributes.IsDirectoryExtension(m.EntraAttribute))) return result;
        try
        {
            foreach (var e in await _graph.GetAvailableExtensionPropertiesAsync(ct))
            {
                var name = e.GetProperty("name").GetString()!;
                result[name] = (e.TryGetProperty("dataType", out var dt) ? dt.GetString() ?? "String" : "String",
                    e.TryGetProperty("isMultiValued", out var mv) && mv.ValueKind == JsonValueKind.True,
                    e.TryGetProperty("isSyncedFromOnPremises", out var so) && so.ValueKind == JsonValueKind.True);
            }
        }
        catch (RestException ex)
        {
            _log.LogWarning("Verzeichniserweiterungen konnten nicht gelesen werden: {Msg}", ex.ShortMessage);
        }
        return result;
    }

    private async Task ProcessUserAsync(RunContext ctx, JsonElement user, CancellationToken ct)
    {
        var p = ctx.Profile;
        var userId = user.GetProperty("id").GetString()!;
        var upn = user.TryGetProperty("userPrincipalName", out var u) ? u.GetString() ?? "" : "";
        var display = user.TryGetProperty("displayName", out var d) ? d.GetString() : upn;
        var adSynced = user.TryGetProperty("onPremisesSyncEnabled", out var s) && s.ValueKind == JsonValueKind.True;
        Interlocked.Increment(ref ctx.Checked);

        try
        {
            var state = await _store.GetStateAsync(p.Id, userId, ct);
            var stateChanged = false;
            string? EntraLookup(string key) => EntraAttributes.Read(user, key) is var v && !v.IsEmpty ? v.Display : null;

            // Entra-Werte transformiert (Richtung Entra → UPS) vorbereiten
            var entraValues = p.Mappings.ToDictionary(m => m.Id, m => EntraAttributes.Read(user, m.EntraAttribute));

            // UPS nur lesen, wenn nötig
            var needUps = p.Mappings.Any(m => m.Direction != SyncDirection.ToUps) || ctx.Full ||
                          p.Mappings.Any(m => !state.TryGetValue(m.Id, out var h) || h != Transformer.Apply(entraValues[m.Id], m, EntraLookup).Hash);
            if (!needUps)
            {
                ctx.Decisions?.Add(new PreviewDecision { Attribute = "alle", Action = "Unverändert seit letztem Abgleich" });
                return;
            }

            Dictionary<string, string>? ups;
            try
            {
                ups = await _spo.GetPropertiesAsync(upn, ct);
            }
            catch (RestException ex) when ((int)ex.Status is 404 or 500 && ex.Body.Contains("does not exist", StringComparison.OrdinalIgnoreCase))
            {
                ups = null;
            }
            if (ups == null || ups.Count == 0)
            {
                ctx.AddLog(new LogEntry { Upn = upn, DisplayName = display, Kind = LogKind.Info, Result = "Kein UPS-Profil vorhanden – übersprungen" });
                ctx.Decisions?.Add(new PreviewDecision { Attribute = "alle", Action = "Kein UPS-Profil vorhanden" });
                return;
            }
            string? UpsLookup(string key) => ups.TryGetValue(key, out var v) && v.Length > 0 ? v : null;

            var entraPatch = new JsonObject();
            var patchLogs = new List<(AttributeMapping M, LogEntry Log, string NewHash)>();
            var userChanged = false;

            foreach (var m in p.Mappings)
            {
                var multi = m.Transform == TransformKind.MultiValue || (ctx.Extensions.TryGetValue(m.EntraAttribute, out var ext) && ext.Multi);
                var entraRaw = entraValues[m.Id];
                var upsRaw = UpsAttributes.Read(ups, m.UpsProperty, multi);
                state.TryGetValue(m.Id, out var lastHash);
                var label = $"{m.EntraAttribute} ↔ {m.UpsProperty}";

                LogEntry Log(string dir, AttrValue oldV, AttrValue newV, string result, LogKind kind) => new()
                {
                    Upn = upn, DisplayName = display, Attribute = label, Direction = dir,
                    OldValue = oldV.Display, NewValue = newV.Display, Result = result, Kind = kind
                };

                switch (m.Direction)
                {
                    case SyncDirection.ToUps:
                    {
                        var target = Transformer.Apply(entraRaw, m, EntraLookup);
                        if (target.SameAs(upsRaw) || (target.IsEmpty && !m.WriteEmpty))
                        {
                            if (lastHash != target.Hash && !target.IsEmpty) { state[m.Id] = target.Hash; stateChanged = true; }
                            ctx.Decisions?.Add(Decision(m, entraRaw, upsRaw, "Keine Änderung", null, null));
                            break;
                        }
                        ctx.Decisions?.Add(Decision(m, entraRaw, upsRaw, "Entra → UPS schreiben", "UPS", target));
                        if (await WriteUpsAsync(ctx, upn, m, target, multi, ct, Log("Entra → UPS", upsRaw, target, "", LogKind.Change)))
                        {
                            state[m.Id] = target.Hash;
                            stateChanged = userChanged = true;
                        }
                        break;
                    }
                    case SyncDirection.ToEntra:
                    {
                        var target = Transformer.Apply(upsRaw, m, UpsLookup);
                        if (target.SameAs(entraRaw) || (target.IsEmpty && !m.WriteEmpty))
                        {
                            if (lastHash != target.Hash && !target.IsEmpty) { state[m.Id] = target.Hash; stateChanged = true; }
                            ctx.Decisions?.Add(Decision(m, entraRaw, upsRaw, "Keine Änderung", null, null));
                            break;
                        }
                        if (!CanWriteEntra(ctx, m, adSynced, out var reason))
                        {
                            ctx.Decisions?.Add(Decision(m, entraRaw, upsRaw, reason, null, null));
                            ctx.AddLog(Log("UPS → Entra", entraRaw, target, reason, LogKind.Error));
                            Interlocked.Increment(ref ctx.Errors);
                            break;
                        }
                        ctx.Decisions?.Add(Decision(m, entraRaw, upsRaw, "UPS → Entra schreiben", "Entra", target));
                        AddToPatch(ctx, entraPatch, m, target, user, multi);
                        patchLogs.Add((m, Log("UPS → Entra", entraRaw, target, "", LogKind.Change), target.Hash));
                        break;
                    }
                    case SyncDirection.Both:
                    {
                        var e = Transformer.Apply(entraRaw, m, EntraLookup);
                        var up = Transformer.Apply(upsRaw, m, UpsLookup);
                        if (e.SameAs(up))
                        {
                            if (lastHash != e.Hash) { state[m.Id] = e.Hash; stateChanged = true; }
                            ctx.Decisions?.Add(Decision(m, entraRaw, upsRaw, "Beide Seiten gleich", null, null, lastHash));
                            break;
                        }
                        var entraChanged = e.Hash != lastHash;
                        var upsChanged = up.Hash != lastHash;
                        bool toUps;
                        if (lastHash == null && m.Conflict != ConflictPolicy.Skip)
                        {
                            // Erstabgleich ohne gemeinsamen Stand: die Konfliktregel bestimmt die führende Seite.
                            toUps = m.Conflict == ConflictPolicy.EntraWins;
                        }
                        else if (lastHash != null && entraChanged && !upsChanged) toUps = true;
                        else if (lastHash != null && upsChanged && !entraChanged) toUps = false;
                        else
                        {
                            // Konflikt: beide geändert oder noch kein gemeinsamer Stand
                            Interlocked.Increment(ref ctx.Conflicts);
                            if (m.Conflict == ConflictPolicy.Skip)
                            {
                                ctx.Decisions?.Add(Decision(m, entraRaw, upsRaw, "Konflikt – übersprungen", null, null, lastHash));
                                ctx.AddLog(Log("Beidseitig", up, e, "Konflikt – übersprungen", LogKind.Conflict));
                                break;
                            }
                            toUps = m.Conflict == ConflictPolicy.EntraWins;
                            ctx.AddLog(Log("Beidseitig", toUps ? up : e, toUps ? e : up,
                                $"Konflikt → {(toUps ? "Entra" : "UPS")} gewinnt", LogKind.Conflict));
                        }
                        if (toUps)
                        {
                            if (e.IsEmpty && !m.WriteEmpty) break;
                            ctx.Decisions?.Add(Decision(m, entraRaw, upsRaw, "Entra geändert → UPS schreiben", "UPS", e, lastHash));
                            if (await WriteUpsAsync(ctx, upn, m, e, multi, ct, Log("Entra → UPS", up, e, "", LogKind.Change)))
                            {
                                state[m.Id] = e.Hash;
                                stateChanged = userChanged = true;
                            }
                        }
                        else
                        {
                            if (up.IsEmpty && !m.WriteEmpty) break;
                            if (!CanWriteEntra(ctx, m, adSynced, out var reason))
                            {
                                ctx.Decisions?.Add(Decision(m, entraRaw, upsRaw, reason, null, null, lastHash));
                                ctx.AddLog(Log("UPS → Entra", e, up, reason, LogKind.Error));
                                Interlocked.Increment(ref ctx.Errors);
                                break;
                            }
                            ctx.Decisions?.Add(Decision(m, entraRaw, upsRaw, "UPS geändert → Entra schreiben", "Entra", up, lastHash));
                            AddToPatch(ctx, entraPatch, m, up, user, multi);
                            patchLogs.Add((m, Log("UPS → Entra", e, up, "", LogKind.Change), up.Hash));
                        }
                        break;
                    }
                }
            }

            if (patchLogs.Count > 0)
            {
                if (ctx.DryRun)
                {
                    foreach (var pl in patchLogs) { pl.Log.Result = "Testlauf – nicht geschrieben"; pl.Log.Kind = LogKind.Change; ctx.AddLog(pl.Log); }
                    userChanged = true;
                }
                else
                {
                    try
                    {
                        await _graph.PatchUserAsync(userId, entraPatch, ct);
                        foreach (var pl in patchLogs)
                        {
                            pl.Log.Result = "Geschrieben";
                            ctx.AddLog(pl.Log);
                            state[pl.M.Id] = pl.NewHash;
                        }
                        stateChanged = userChanged = true;
                    }
                    catch (RestException ex)
                    {
                        Interlocked.Increment(ref ctx.Errors);
                        foreach (var pl in patchLogs) { pl.Log.Result = ex.ShortMessage; pl.Log.Kind = LogKind.Error; ctx.AddLog(pl.Log); }
                    }
                }
            }

            if (userChanged) Interlocked.Increment(ref ctx.Changed);
            if (stateChanged && !ctx.DryRun) await _store.SaveStateAsync(p.Id, userId, state, ct);
        }
        catch (Exception ex) when (ex is RestException or HttpRequestException or JsonException)
        {
            Interlocked.Increment(ref ctx.Errors);
            ctx.AddLog(new LogEntry { Upn = upn, DisplayName = display, Kind = LogKind.Error, Result = ex is RestException re ? re.ShortMessage : ex.Message });
            _log.LogWarning(ex, "Fehler bei {Upn}", upn);
        }
    }

    private static PreviewDecision Decision(AttributeMapping m, AttrValue entra, AttrValue ups, string action, string? target, AttrValue? newValue, string? lastHash = null) => new()
    {
        Attribute = $"{m.EntraAttribute} ↔ {m.UpsProperty}",
        EntraValue = entra.Display, UpsValue = ups.Display,
        LastSyncedValue = lastHash == null ? null : "gespeichert",
        Action = action, Target = target, NewValue = newValue?.Display
    };

    private static bool CanWriteEntra(RunContext ctx, AttributeMapping m, bool adSynced, out string reason)
    {
        if (!EntraAttributes.IsWritable(m.EntraAttribute))
        {
            reason = $"{m.EntraAttribute} ist in Entra ID schreibgeschützt";
            return false;
        }
        var isExt = EntraAttributes.IsDirectoryExtension(m.EntraAttribute);
        if (isExt && ctx.Extensions.TryGetValue(m.EntraAttribute, out var ext) && ext.Synced)
        {
            reason = "Erweiterung stammt aus dem lokalen AD – nur dort änderbar";
            return false;
        }
        if (adSynced && !isExt)
        {
            reason = "Benutzer ist AD-synchronisiert – Rückschreiben nur in Verzeichniserweiterungen möglich";
            return false;
        }
        reason = "";
        return true;
    }

    private static void AddToPatch(RunContext ctx, JsonObject patch, AttributeMapping m, AttrValue value, JsonElement user, bool multi)
    {
        ctx.Extensions.TryGetValue(m.EntraAttribute, out var ext);
        EntraAttributes.Write(patch, m.EntraAttribute, value, user, ext.DataType, multi);
    }

    private async Task<bool> WriteUpsAsync(RunContext ctx, string upn, AttributeMapping m, AttrValue value, bool multi, CancellationToken ct, LogEntry log)
    {
        if (ctx.DryRun)
        {
            log.Result = "Testlauf – nicht geschrieben";
            ctx.AddLog(log);
            return true;
        }
        try
        {
            if (multi) await _spo.SetMultiValueAsync(upn, m.UpsProperty, value.Values, ct);
            else await _spo.SetSingleValueAsync(upn, m.UpsProperty, value.IsEmpty ? "" : value.Values[0], ct);
            log.Result = "Geschrieben";
            ctx.AddLog(log);
            return true;
        }
        catch (RestException ex)
        {
            Interlocked.Increment(ref ctx.Errors);
            log.Kind = LogKind.Error;
            log.Result = ex.ShortMessage.Contains("editable", StringComparison.OrdinalIgnoreCase) || ex.Status == System.Net.HttpStatusCode.Forbidden
                ? $"{ex.ShortMessage} (Eigenschaft «Benutzer dürfen nicht bearbeiten» setzen bzw. Berechtigung prüfen)"
                : ex.ShortMessage;
            ctx.AddLog(log);
            return false;
        }
    }
}
