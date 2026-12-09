using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using UpsSync.Clients;
using UpsSync.Infrastructure;
using UpsSync.Models;
using UpsSync.Storage;
using UpsSync.Sync;

namespace UpsSync.Functions;

/// <summary>
/// HTTP-API für das SPFx-WebPart. Authentifizierung über Easy Auth (Entra ID),
/// Verwaltung nur mit der App-Rolle UpsSync.Admin.
/// </summary>
public sealed class ApiFunctions
{
    private readonly SyncStore _store;
    private readonly GraphClient _graph;
    private readonly SharePointProfileClient _spo;
    private readonly SyncEngine _engine;
    private readonly RestClient _rest;
    private readonly ServiceConfig _config;
    private readonly ILogger<ApiFunctions> _log;

    public ApiFunctions(SyncStore store, GraphClient graph, SharePointProfileClient spo, SyncEngine engine, RestClient rest, ServiceConfig config, ILogger<ApiFunctions> log)
    {
        _store = store;
        _graph = graph;
        _spo = spo;
        _engine = engine;
        _rest = rest;
        _config = config;
        _log = log;
    }

    private async Task<(CallerContext? Caller, HttpResponseData? Denied)> AuthorizeAsync(HttpRequestData req, bool requireAdmin = true)
    {
        var caller = CallerContext.From(req, _config);
        if (caller == null) return (null, await Http.ErrorAsync(req, HttpStatusCode.Unauthorized, "Nicht angemeldet."));
        if (requireAdmin && !caller.IsAdmin)
            return (caller, await Http.ErrorAsync(req, HttpStatusCode.Forbidden, $"Die Rolle «{_config.AdminRole}» fehlt."));
        return (caller, null);
    }

    // ---------------- Status ----------------

    [Function("Health")]
    public async Task<HttpResponseData> Health([HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "health")] HttpRequestData req)
    {
        var (caller, denied) = await AuthorizeAsync(req, requireAdmin: false);
        if (denied != null) return denied;
        return await Http.JsonAsync(req, new
        {
            service = "Entra UPS Sync",
            version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3),
            caller = caller!.Upn,
            isAdmin = caller.IsAdmin,
            adminRole = _config.AdminRole,
            spoAdminUrl = _config.SpoAdminUrl,
            extensionAppId = _config.ExtensionAppId,
            timeUtc = DateTimeOffset.UtcNow
        });
    }

    [Function("HealthPermissions")]
    public async Task<HttpResponseData> Permissions([HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "health/permissions")] HttpRequestData req, CancellationToken ct)
    {
        var (caller, denied) = await AuthorizeAsync(req);
        if (denied != null) return denied;
        var checks = new List<PermissionCheck>();

        async Task Check(string name, string purpose, Func<Task<(bool, string?)>> test)
        {
            try
            {
                var (ok, detail) = await test();
                checks.Add(new PermissionCheck { Name = name, Purpose = purpose, Ok = ok, Detail = detail });
            }
            catch (Exception ex)
            {
                checks.Add(new PermissionCheck { Name = name, Purpose = purpose, Ok = false, Detail = ex is RestException re ? re.ShortMessage : ex.Message });
            }
        }

        IReadOnlyList<string> graphRoles = Array.Empty<string>(), spoRoles = Array.Empty<string>();
        await Check("Managed Identity", "Token für Graph und SharePoint", async () =>
        {
            graphRoles = RestClient.RolesFromToken((await _rest.GetTokenAsync(GraphClient.Resource, ct)).Token);
            spoRoles = RestClient.RolesFromToken((await _rest.GetTokenAsync(_config.SpoResource, ct)).Token);
            return (true, null);
        });
        (bool, string?) HasRole(IReadOnlyList<string> roles, string role) =>
            (roles.Contains(role, StringComparer.OrdinalIgnoreCase), roles.Contains(role, StringComparer.OrdinalIgnoreCase) ? null : "Im Token nicht enthalten – Berechtigung erteilen oder bis zu 24 h warten (Token-Cache)");

        await Check("Graph · User.ReadWrite.All", "Benutzer lesen, Attribute zurückschreiben", () => Task.FromResult(HasRole(graphRoles, "User.ReadWrite.All")));
        await Check("Graph · GroupMember.Read.All", "Profilbereich nach Gruppe", () => Task.FromResult(HasRole(graphRoles, "GroupMember.Read.All")));
        await Check("Graph · Application.ReadWrite.OwnedBy", "Verzeichniserweiterungen anlegen", () => Task.FromResult(HasRole(graphRoles, "Application.ReadWrite.OwnedBy")));
        await Check("SharePoint · User.ReadWrite.All", "User Profile lesen und schreiben", () => Task.FromResult(HasRole(spoRoles, "User.ReadWrite.All")));
        await Check("Graph · Benutzer lesen (Test)", "Echter Lesezugriff", async () => (await _graph.CanReadUsersAsync(ct), null));
        await Check("SharePoint · Profil lesen (Test)", "GetPropertiesFor für den angemeldeten Benutzer", async () =>
        {
            var props = await _spo.GetPropertiesAsync(caller!.Upn, ct);
            return (props != null, props == null ? "Kein Profil gefunden" : $"{props.Count} Eigenschaften gelesen");
        });
        await Check("Besitzer der API-App", "Managed Identity ist Besitzerin (für Verzeichniserweiterungen)", async () =>
        {
            if (string.IsNullOrEmpty(_config.ExtensionAppObjectId)) return (false, "UPSSYNC_EXTENSION_APP_OBJECT_ID nicht gesetzt");
            var app = await _graph.GetApplicationAsync(_config.ExtensionAppObjectId, ct);
            return (app != null, null);
        });

        return await Http.JsonAsync(req, checks);
    }

    // ---------------- Profile ----------------

    [Function("ListProfiles")]
    public async Task<HttpResponseData> ListProfiles([HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "profiles")] HttpRequestData req, CancellationToken ct)
    {
        var (_, denied) = await AuthorizeAsync(req);
        if (denied != null) return denied;
        var raw = await _store.ListProfilesRawAsync(ct);
        return await Http.JsonAsync(req, raw.OrderBy(x => x.Profile.Name).Select(x => new
        {
            profile = x.Profile,
            running = !string.IsNullOrEmpty(x.RunningRunId) && x.RunningSince > DateTimeOffset.UtcNow.AddHours(-3),
            runningRunId = x.RunningRunId
        }));
    }

    [Function("GetProfile")]
    public async Task<HttpResponseData> GetProfile([HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "profiles/{id}")] HttpRequestData req, string id, CancellationToken ct)
    {
        var (_, denied) = await AuthorizeAsync(req);
        if (denied != null) return denied;
        var p = await _store.GetProfileAsync(id, ct);
        return p == null ? await Http.ErrorAsync(req, HttpStatusCode.NotFound, "Profil nicht gefunden.") : await Http.JsonAsync(req, p);
    }

    [Function("SaveProfile")]
    public async Task<HttpResponseData> SaveProfile([HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "profiles/{id}")] HttpRequestData req, string id, CancellationToken ct)
    {
        var (_, denied) = await AuthorizeAsync(req);
        if (denied != null) return denied;
        var p = await Http.ReadAsync<SyncProfile>(req);
        if (p == null) return await Http.ErrorAsync(req, HttpStatusCode.BadRequest, "Ungültiger Inhalt.");
        p.Id = id;

        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(p.Name)) errors.Add("Name fehlt.");
        if (!ScheduleEvaluator.TryValidate(p.Schedule.Cron, out var cronError)) errors.Add($"Zeitplan ungültig: {cronError}");
        foreach (var m in p.Mappings)
        {
            if (string.IsNullOrWhiteSpace(m.Id)) m.Id = Guid.NewGuid().ToString("N")[..8];
            errors.AddRange(Transformer.Validate(m));
        }
        if (p.Mappings.GroupBy(m => m.Id).Any(g => g.Count() > 1)) errors.Add("Doppelte Zuordnungs-IDs.");
        if (p.Mappings.Where(m => m.Direction != SyncDirection.ToUps).GroupBy(m => m.EntraAttribute, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
            errors.Add("Ein Entra-Attribut darf nur von einer Zuordnung beschrieben werden.");
        if (p.Mappings.Where(m => m.Direction != SyncDirection.ToEntra).GroupBy(m => m.UpsProperty, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
            errors.Add("Eine UPS-Eigenschaft darf nur von einer Zuordnung beschrieben werden.");
        if (errors.Count > 0) return await Http.ErrorAsync(req, HttpStatusCode.BadRequest, "Profil ist nicht gültig.", errors);

        var existing = await _store.GetProfileAsync(id, ct);
        if (existing != null)
        {
            p.LastRunId = existing.LastRunId;
            p.LastRunStatus = existing.LastRunStatus;
            p.LastRunUtc = existing.LastRunUtc;
            p.LastRunSummary = existing.LastRunSummary;
            p.LastScheduledUtc = existing.LastScheduledUtc;
        }
        p.NextRunUtc = p.Enabled ? ScheduleEvaluator.Next(p.Schedule, DateTimeOffset.UtcNow) : null;
        // Geänderte Zuordnungen oder Bereich: deltaLink verwerfen, damit der nächste Lauf vollständig ist.
        var resetDelta = existing == null
            || JsonSerializer.Serialize(existing.Mappings, Json.Options) != JsonSerializer.Serialize(p.Mappings, Json.Options)
            || JsonSerializer.Serialize(existing.Scope, Json.Options) != JsonSerializer.Serialize(p.Scope, Json.Options);
        await _store.SaveProfileAsync(p, ct, resetDelta);
        return await Http.JsonAsync(req, p);
    }

    [Function("DeleteProfile")]
    public async Task<HttpResponseData> DeleteProfile([HttpTrigger(AuthorizationLevel.Anonymous, "delete", Route = "profiles/{id}")] HttpRequestData req, string id, CancellationToken ct)
    {
        var (_, denied) = await AuthorizeAsync(req);
        if (denied != null) return denied;
        await _store.DeleteProfileAsync(id, ct);
        return req.CreateResponse(HttpStatusCode.NoContent);
    }

    public sealed class RunBody { public bool Full { get; set; } public bool DryRun { get; set; } }

    [Function("RunProfile")]
    public async Task<HttpResponseData> RunProfile([HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "profiles/{id}/run")] HttpRequestData req, string id, CancellationToken ct)
    {
        var (caller, denied) = await AuthorizeAsync(req);
        if (denied != null) return denied;
        var body = await Http.ReadAsync<RunBody>(req) ?? new RunBody();
        var p = await _store.GetProfileAsync(id, ct);
        if (p == null) return await Http.ErrorAsync(req, HttpStatusCode.NotFound, "Profil nicht gefunden.");
        var run = new RunRecord
        {
            RunId = SyncStore.NewRunId(), ProfileId = p.Id, ProfileName = p.Name, StartedBy = caller!.Upn,
            Trigger = body.DryRun ? RunTrigger.DryRun : body.Full ? RunTrigger.Full : RunTrigger.Manual,
            DryRun = body.DryRun, Full = body.Full
        };
        await _store.SaveRunAsync(run, ct);
        await _store.AddEnqueueAsync(new RunRequest { RunId = run.RunId, ProfileId = p.Id, Full = body.Full, DryRun = body.DryRun }, ct);
        return await Http.JsonAsync(req, run, HttpStatusCode.Accepted);
    }

    [Function("PreviewProfile")]
    public async Task<HttpResponseData> Preview([HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "profiles/{id}/preview")] HttpRequestData req, string id, CancellationToken ct)
    {
        var (_, denied) = await AuthorizeAsync(req);
        if (denied != null) return denied;
        var body = await Http.ReadAsync<PreviewRequest>(req);
        if (body == null || string.IsNullOrWhiteSpace(body.Upn)) return await Http.ErrorAsync(req, HttpStatusCode.BadRequest, "UPN fehlt.");
        var p = body.Profile ?? await _store.GetProfileAsync(id, ct);
        if (p == null) return await Http.ErrorAsync(req, HttpStatusCode.NotFound, "Profil nicht gefunden.");
        p.Id = id;
        var errors = p.Mappings.SelectMany(Transformer.Validate).ToList();
        if (errors.Count > 0) return await Http.ErrorAsync(req, HttpStatusCode.BadRequest, "Zuordnungen sind nicht gültig.", errors);
        try
        {
            return await Http.JsonAsync(req, await _engine.PreviewAsync(p, body.Upn.Trim(), ct));
        }
        catch (RestException ex)
        {
            return await Http.ErrorAsync(req, HttpStatusCode.BadGateway, ex.ShortMessage);
        }
    }

    // ---------------- Läufe ----------------

    [Function("ListRuns")]
    public async Task<HttpResponseData> ListRuns([HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "runs")] HttpRequestData req, CancellationToken ct)
    {
        var (_, denied) = await AuthorizeAsync(req);
        if (denied != null) return denied;
        var q = System.Web.HttpUtility.ParseQueryString(req.Url.Query);
        var top = int.TryParse(q["top"], out var t) ? Math.Clamp(t, 1, 500) : 50;
        return await Http.JsonAsync(req, await _store.ListRunsAsync(q["profileId"], top, ct));
    }

    [Function("GetRunLog")]
    public async Task<HttpResponseData> GetRunLog([HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "runs/{runId}/log")] HttpRequestData req, string runId, CancellationToken ct)
    {
        var (_, denied) = await AuthorizeAsync(req);
        if (denied != null) return denied;
        var q = System.Web.HttpUtility.ParseQueryString(req.Url.Query);
        var kind = q["kind"];
        if (kind != null && !Enum.TryParse<LogKind>(kind, true, out _)) kind = null;
        var top = int.TryParse(q["top"], out var t) ? Math.Clamp(t, 1, 5000) : 1000;
        return await Http.JsonAsync(req, await _store.GetLogsAsync(runId, kind, top, ct));
    }

    // ---------------- Schema ----------------

    [Function("EntraSchema")]
    public async Task<HttpResponseData> EntraSchema([HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "schema/entra")] HttpRequestData req, CancellationToken ct)
    {
        var (_, denied) = await AuthorizeAsync(req);
        if (denied != null) return denied;
        var exts = await _graph.GetAvailableExtensionPropertiesAsync(ct);
        var appIdNoDash = _config.ExtensionAppId.Replace("-", "");
        return await Http.JsonAsync(req, new
        {
            standard = new[]
            {
                "department", "jobTitle", "companyName", "officeLocation", "employeeId", "employeeType", "employeeHireDate",
                "employeeOrgData.costCenter", "employeeOrgData.division", "mobilePhone", "businessPhones", "faxNumber",
                "streetAddress", "postalCode", "city", "state", "country", "usageLocation", "preferredLanguage", "manager"
            },
            onPremisesExtensionAttributes = Enumerable.Range(1, 15).Select(i => $"onPremisesExtensionAttributes.extensionAttribute{i}"),
            directoryExtensions = exts.Select(e => new
            {
                name = e.GetProperty("name").GetString(),
                dataType = e.TryGetProperty("dataType", out var dt) ? dt.GetString() : "String",
                isMultiValued = e.TryGetProperty("isMultiValued", out var mv) && mv.ValueKind == JsonValueKind.True,
                isSyncedFromOnPremises = e.TryGetProperty("isSyncedFromOnPremises", out var so) && so.ValueKind == JsonValueKind.True,
                ownApp = appIdNoDash.Length > 0 && (e.GetProperty("name").GetString() ?? "").StartsWith($"extension_{appIdNoDash}_", StringComparison.OrdinalIgnoreCase)
            }),
            extensionPrefix = appIdNoDash.Length > 0 ? $"extension_{appIdNoDash}_" : null
        });
    }

    [Function("CreateEntraExtension")]
    public async Task<HttpResponseData> CreateExtension([HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "schema/entra/extensions")] HttpRequestData req, CancellationToken ct)
    {
        var (caller, denied) = await AuthorizeAsync(req);
        if (denied != null) return denied;
        var body = await Http.ReadAsync<CreateExtensionRequest>(req);
        var allowedTypes = new[] { "String", "Integer", "Boolean", "DateTime" };
        if (body == null || !System.Text.RegularExpressions.Regex.IsMatch(body.Name ?? "", "^[A-Za-z][A-Za-z0-9]{0,99}$"))
            return await Http.ErrorAsync(req, HttpStatusCode.BadRequest, "Name: nur Buchstaben und Ziffern, mit einem Buchstaben beginnend.");
        if (!allowedTypes.Contains(body.DataType)) return await Http.ErrorAsync(req, HttpStatusCode.BadRequest, "Datentyp nicht unterstützt.");
        if (string.IsNullOrEmpty(_config.ExtensionAppObjectId)) return await Http.ErrorAsync(req, HttpStatusCode.Conflict, "UPSSYNC_EXTENSION_APP_OBJECT_ID ist nicht konfiguriert.");
        try
        {
            var created = await _graph.CreateExtensionPropertyAsync(_config.ExtensionAppObjectId, body, ct);
            _log.LogInformation("Verzeichniserweiterung {Name} angelegt von {Caller}", body.Name, caller!.Upn);
            return await Http.JsonAsync(req, created, HttpStatusCode.Created);
        }
        catch (RestException ex)
        {
            return await Http.ErrorAsync(req, ex.Status == HttpStatusCode.Forbidden ? HttpStatusCode.Forbidden : HttpStatusCode.BadGateway, ex.ShortMessage);
        }
    }

    // ---------------- Einstellungen ----------------

    [Function("GetSettings")]
    public async Task<HttpResponseData> GetSettings([HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "settings")] HttpRequestData req, CancellationToken ct)
    {
        var (_, denied) = await AuthorizeAsync(req);
        if (denied != null) return denied;
        return await Http.JsonAsync(req, await _store.GetSettingsAsync(ct));
    }

    [Function("SaveSettings")]
    public async Task<HttpResponseData> SaveSettings([HttpTrigger(AuthorizationLevel.Anonymous, "put", Route = "settings")] HttpRequestData req, CancellationToken ct)
    {
        var (_, denied) = await AuthorizeAsync(req);
        if (denied != null) return denied;
        var s = await Http.ReadAsync<ServiceSettings>(req);
        if (s == null) return await Http.ErrorAsync(req, HttpStatusCode.BadRequest, "Ungültiger Inhalt.");
        var current = await _store.GetSettingsAsync(ct);
        s.LastCleanupUtc = current.LastCleanupUtc;
        await _store.SaveSettingsAsync(s, ct);
        return await Http.JsonAsync(req, s);
    }
}
