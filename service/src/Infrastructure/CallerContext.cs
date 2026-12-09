using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Azure.Functions.Worker.Http;
using UpsSync.Models;

namespace UpsSync.Infrastructure;

/// <summary>
/// Aufrufer aus der App-Service-Authentifizierung (Easy Auth). Der Token wird bereits von der Plattform geprüft
/// (Aussteller, Zielgruppe, Signatur); hier werden nur Identität und Rollen gelesen.
/// </summary>
public sealed record CallerContext(string Upn, string? Name, IReadOnlyList<string> Roles, bool IsAdmin)
{
    public static CallerContext? From(HttpRequestData req, ServiceConfig config)
    {
        if (config.AuthDisabledForLocalDev)
            return new CallerContext("dev@localhost", "Lokale Entwicklung", new[] { config.AdminRole }, true);

        if (!req.Headers.TryGetValues("X-MS-CLIENT-PRINCIPAL", out var values)) return null;
        var raw = values.FirstOrDefault();
        if (string.IsNullOrEmpty(raw)) return null;
        using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(raw)));
        var root = doc.RootElement;
        var roleType = root.TryGetProperty("role_typ", out var rt) ? rt.GetString() : "roles";
        var claims = root.GetProperty("claims").EnumerateArray()
            .Select(c => (Typ: c.GetProperty("typ").GetString() ?? "", Val: c.GetProperty("val").GetString() ?? ""))
            .ToList();
        string? Claim(params string[] types) => claims.FirstOrDefault(c => types.Contains(c.Typ, StringComparer.OrdinalIgnoreCase)).Val;

        var roles = claims.Where(c => c.Typ == roleType || c.Typ == "roles" || c.Typ.EndsWith("/claims/role", StringComparison.OrdinalIgnoreCase))
            .Select(c => c.Val).Distinct().ToList();
        var upn = Claim("upn", "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/upn", "preferred_username",
            "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/name") ?? "";
        var name = Claim("name");
        return new CallerContext(upn, name, roles, roles.Contains(config.AdminRole, StringComparer.OrdinalIgnoreCase));
    }
}

public static class Http
{
    public static async Task<HttpResponseData> JsonAsync(HttpRequestData req, object? body, HttpStatusCode status = HttpStatusCode.OK)
    {
        var resp = req.CreateResponse(status);
        resp.Headers.Add("Content-Type", "application/json; charset=utf-8");
        await resp.WriteStringAsync(JsonSerializer.Serialize(body, Json.Options));
        return resp;
    }

    public static Task<HttpResponseData> ErrorAsync(HttpRequestData req, HttpStatusCode status, string message, IEnumerable<string>? details = null) =>
        JsonAsync(req, new { error = message, details }, status);

    public static async Task<T?> ReadAsync<T>(HttpRequestData req)
    {
        try
        {
            return await JsonSerializer.DeserializeAsync<T>(req.Body, Json.Options);
        }
        catch (JsonException)
        {
            return default;
        }
    }
}
