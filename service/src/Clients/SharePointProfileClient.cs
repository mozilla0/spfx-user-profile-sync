using System.Text.Json;
using UpsSync.Infrastructure;

namespace UpsSync.Clients;

/// <summary>
/// SharePoint Online User Profile Service über REST (PeopleManager) auf der Admin-Site.
/// App-only mit Managed Identity; benötigt die SharePoint-Anwendungsberechtigung User.ReadWrite.All.
/// </summary>
public sealed class SharePointProfileClient
{
    private const string Accept = "application/json;odata=nometadata";
    private readonly RestClient _rest;
    private readonly ServiceConfig _config;

    public SharePointProfileClient(RestClient rest, ServiceConfig config)
    {
        _rest = rest;
        _config = config;
    }

    public static string AccountName(string upn) => $"i:0#.f|membership|{upn}";

    private string Api => $"{_config.SpoAdminUrl}/_api/SP.UserProfiles.PeopleManager";

    /// <summary>Alle Profileigenschaften eines Benutzers; null, wenn (noch) kein Profil existiert.</summary>
    public async Task<Dictionary<string, string>?> GetPropertiesAsync(string upn, CancellationToken ct)
    {
        var account = Uri.EscapeDataString("'" + AccountName(upn).Replace("'", "''") + "'");
        var url = $"{Api}/GetPropertiesFor(accountName=@v)?@v={account}";
        using var doc = await _rest.SendAsync(HttpMethod.Get, url, _config.SpoResource, accept: Accept, ct: ct);
        if (doc == null || !doc.RootElement.TryGetProperty("UserProfileProperties", out var props) || props.ValueKind != JsonValueKind.Array)
            return null;
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in props.EnumerateArray())
        {
            var key = p.GetProperty("Key").GetString();
            if (key == null) continue;
            result[key] = p.TryGetProperty("Value", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        }
        return result;
    }

    public Task SetSingleValueAsync(string upn, string property, string value, CancellationToken ct) =>
        _rest.SendAsync(HttpMethod.Post, $"{Api}/SetSingleValueProfileProperty", _config.SpoResource,
            new Dictionary<string, object> { ["accountName"] = AccountName(upn), ["propertyName"] = property, ["propertyValue"] = value },
            accept: Accept, ct: ct);

    public Task SetMultiValueAsync(string upn, string property, IReadOnlyList<string> values, CancellationToken ct) =>
        _rest.SendAsync(HttpMethod.Post, $"{Api}/SetMultiValuedProfileProperty", _config.SpoResource,
            new Dictionary<string, object> { ["accountName"] = AccountName(upn), ["propertyName"] = property, ["propertyValues"] = values },
            accept: Accept, ct: ct);
}
