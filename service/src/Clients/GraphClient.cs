using System.Text.Json;
using System.Text.Json.Nodes;
using UpsSync.Infrastructure;
using UpsSync.Models;

namespace UpsSync.Clients;

/// <summary>Microsoft Graph über REST (kein SDK).</summary>
public sealed class GraphClient
{
    public const string Resource = "https://graph.microsoft.com";
    private const string Base = "https://graph.microsoft.com/v1.0";
    private readonly RestClient _rest;

    public GraphClient(RestClient rest) => _rest = rest;

    private static readonly Dictionary<string, string> Eventual = new() { ["ConsistencyLevel"] = "eventual" };

    /// <summary>Alle Benutzer im Bereich des Profils mit den angegebenen Feldern.</summary>
    public async IAsyncEnumerable<JsonElement> ListUsersAsync(SyncScope scope, IEnumerable<string> select, bool expandManager,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var sel = string.Join(",", select);
        var query = $"$select={Uri.EscapeDataString(sel)}&$top=999&$count=true";
        if (!string.IsNullOrWhiteSpace(scope.UserFilter)) query += "&$filter=" + Uri.EscapeDataString(scope.UserFilter);
        if (expandManager) query += "&$expand=" + Uri.EscapeDataString("manager($select=userPrincipalName)");
        string? url = string.IsNullOrWhiteSpace(scope.GroupId)
            ? $"{Base}/users?{query}"
            : $"{Base}/groups/{Uri.EscapeDataString(scope.GroupId)}/transitiveMembers/microsoft.graph.user?{query}";

        while (url != null)
        {
            using var doc = await _rest.SendAsync(HttpMethod.Get, url, Resource, headers: Eventual, ct: ct);
            if (doc == null) yield break;
            foreach (var u in doc.RootElement.GetProperty("value").EnumerateArray())
                yield return u.Clone();
            url = doc.RootElement.TryGetProperty("@odata.nextLink", out var next) ? next.GetString() : null;
        }
    }

    /// <summary>Delta-Abfrage: gibt geänderte Benutzer-IDs und den neuen deltaLink zurück.</summary>
    public async Task<(HashSet<string> ChangedIds, string DeltaLink)> GetDeltaAsync(string? deltaLink, IEnumerable<string> select, CancellationToken ct)
    {
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? url = deltaLink ?? $"{Base}/users/delta?$select={Uri.EscapeDataString(string.Join(",", select))}";
        string? newDelta = null;
        while (url != null)
        {
            using var doc = await _rest.SendAsync(HttpMethod.Get, url, Resource, ct: ct);
            if (doc == null) break;
            foreach (var u in doc.RootElement.GetProperty("value").EnumerateArray())
                if (u.TryGetProperty("id", out var id) && !u.TryGetProperty("@removed", out _))
                    changed.Add(id.GetString()!);
            if (doc.RootElement.TryGetProperty("@odata.nextLink", out var next)) url = next.GetString();
            else
            {
                newDelta = doc.RootElement.TryGetProperty("@odata.deltaLink", out var d) ? d.GetString() : null;
                url = null;
            }
        }
        return (changed, newDelta ?? deltaLink ?? "");
    }

    public async Task<JsonElement?> GetUserAsync(string idOrUpn, IEnumerable<string> select, bool expandManager, CancellationToken ct)
    {
        var url = $"{Base}/users/{Uri.EscapeDataString(idOrUpn)}?$select={Uri.EscapeDataString(string.Join(",", select))}";
        if (expandManager) url += "&$expand=" + Uri.EscapeDataString("manager($select=userPrincipalName)");
        try
        {
            using var doc = await _rest.SendAsync(HttpMethod.Get, url, Resource, ct: ct);
            return doc?.RootElement.Clone();
        }
        catch (RestException ex) when (ex.Status == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public Task PatchUserAsync(string userId, JsonObject patch, CancellationToken ct) =>
        _rest.SendAsync(HttpMethod.Patch, $"{Base}/users/{Uri.EscapeDataString(userId)}", Resource, patch.ToJsonString(), ct: ct);

    /// <summary>Alle im Tenant verfügbaren Verzeichniserweiterungen für Benutzer.</summary>
    public async Task<List<JsonElement>> GetAvailableExtensionPropertiesAsync(CancellationToken ct)
    {
        using var doc = await _rest.SendAsync(HttpMethod.Post, $"{Base}/directoryObjects/getAvailableExtensionProperties", Resource,
            new { isSyncedFromOnPremises = (bool?)null }, ct: ct);
        var list = new List<JsonElement>();
        if (doc == null) return list;
        foreach (var e in doc.RootElement.GetProperty("value").EnumerateArray())
        {
            if (e.TryGetProperty("targetObjects", out var targets) && targets.EnumerateArray().Any(t => t.GetString() == "User"))
                list.Add(e.Clone());
        }
        return list;
    }

    /// <summary>Legt eine Verzeichniserweiterung auf der eigenen App-Registrierung an
    /// (Managed Identity muss Besitzerin sein und Application.ReadWrite.OwnedBy haben).</summary>
    public async Task<JsonElement> CreateExtensionPropertyAsync(string appObjectId, CreateExtensionRequest req, CancellationToken ct)
    {
        using var doc = await _rest.SendAsync(HttpMethod.Post, $"{Base}/applications/{appObjectId}/extensionProperties", Resource, new
        {
            name = req.Name,
            dataType = req.DataType,
            isMultiValued = req.IsMultiValued,
            targetObjects = new[] { "User" }
        }, ct: ct);
        return doc!.RootElement.Clone();
    }

    public async Task<JsonElement?> GetApplicationAsync(string appObjectId, CancellationToken ct)
    {
        using var doc = await _rest.SendAsync(HttpMethod.Get, $"{Base}/applications/{appObjectId}?$select=id,appId,displayName", Resource, ct: ct);
        return doc?.RootElement.Clone();
    }

    public async Task<bool> CanReadUsersAsync(CancellationToken ct)
    {
        using var doc = await _rest.SendAsync(HttpMethod.Get, $"{Base}/users?$top=1&$select=id", Resource, ct: ct);
        return doc != null;
    }
}
