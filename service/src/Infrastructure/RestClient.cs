using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Azure.Core;
using Microsoft.Extensions.Logging;

namespace UpsSync.Infrastructure;

public sealed class RestException : Exception
{
    public HttpStatusCode Status { get; }
    public string Body { get; }
    public RestException(HttpStatusCode status, string body, string message) : base(message)
    {
        Status = status;
        Body = body;
    }

    /// <summary>Kurze, lesbare Fehlermeldung aus einer Graph- oder SharePoint-Antwort.</summary>
    public string ShortMessage
    {
        get
        {
            try
            {
                using var doc = JsonDocument.Parse(Body);
                var root = doc.RootElement;
                if (root.TryGetProperty("error", out var err))
                {
                    if (err.TryGetProperty("message", out var m))
                        return $"{(int)Status} – {(m.ValueKind == JsonValueKind.Object && m.TryGetProperty("value", out var v) ? v.GetString() : m.GetString())}";
                }
                if (root.TryGetProperty("odata.error", out var oerr) && oerr.TryGetProperty("message", out var om) && om.TryGetProperty("value", out var ov))
                    return $"{(int)Status} – {ov.GetString()}";
            }
            catch (JsonException) { }
            return $"{(int)Status} – {(Body.Length > 200 ? Body[..200] : Body)}";
        }
    }
}

/// <summary>
/// Schlanker REST-Client für Graph und SharePoint: Managed-Identity-Token als Bearer,
/// Wiederholung bei Drosselung (429/503/504) mit Retry-After.
/// </summary>
public sealed class RestClient
{
    private readonly HttpClient _http;
    private readonly TokenCredential _credential;
    private readonly ILogger<RestClient> _log;
    private readonly ConcurrentDictionary<string, AccessToken> _tokens = new();
    private const int MaxAttempts = 6;

    public RestClient(HttpClient http, TokenCredential credential, ILogger<RestClient> log)
    {
        _http = http;
        _credential = credential;
        _log = log;
    }

    public async Task<AccessToken> GetTokenAsync(string resource, CancellationToken ct)
    {
        if (_tokens.TryGetValue(resource, out var cached) && cached.ExpiresOn > DateTimeOffset.UtcNow.AddMinutes(5))
            return cached;
        var token = await _credential.GetTokenAsync(new TokenRequestContext(new[] { $"{resource}/.default" }), ct);
        _tokens[resource] = token;
        return token;
    }

    public async Task<JsonDocument?> SendAsync(
        HttpMethod method, string url, string resource, object? body = null,
        IDictionary<string, string>? headers = null, string accept = "application/json",
        CancellationToken ct = default)
    {
        for (var attempt = 1; ; attempt++)
        {
            var token = await GetTokenAsync(resource, ct);
            using var req = new HttpRequestMessage(method, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
            req.Headers.Accept.ParseAdd(accept);
            if (headers != null)
                foreach (var h in headers) req.Headers.TryAddWithoutValidation(h.Key, h.Value);
            if (body != null)
            {
                var json = body is string s ? s : JsonSerializer.Serialize(body, Models.Json.Options);
                var contentType = accept.Contains("odata=nometadata") ? "application/json;odata=nometadata" : "application/json";
                req.Content = new StringContent(json, Encoding.UTF8);
                req.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
            }

            HttpResponseMessage resp;
            try
            {
                resp = await _http.SendAsync(req, ct);
            }
            catch (HttpRequestException ex) when (attempt < MaxAttempts)
            {
                _log.LogWarning(ex, "Netzwerkfehler bei {Url}, Versuch {Attempt}", url, attempt);
                await Task.Delay(Backoff(attempt, null), ct);
                continue;
            }

            using (resp)
            {
                var status = (int)resp.StatusCode;
                if ((status == 429 || status == 503 || status == 504) && attempt < MaxAttempts)
                {
                    var wait = Backoff(attempt, resp.Headers.RetryAfter);
                    _log.LogInformation("Gedrosselt ({Status}) bei {Url}, warte {Wait}", status, url, wait);
                    await Task.Delay(wait, ct);
                    continue;
                }
                if (status == 401 && attempt == 1)
                {
                    _tokens.TryRemove(resource, out _);
                    continue;
                }

                var text = resp.Content == null ? "" : await resp.Content.ReadAsStringAsync(ct);
                if (!resp.IsSuccessStatusCode)
                    throw new RestException(resp.StatusCode, text, $"{method} {url} → {status}");
                if (string.IsNullOrWhiteSpace(text)) return null;
                return JsonDocument.Parse(text);
            }
        }
    }

    private static TimeSpan Backoff(int attempt, RetryConditionHeaderValue? retryAfter)
    {
        if (retryAfter?.Delta is { } delta) return delta + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 500));
        if (retryAfter?.Date is { } date) return (date - DateTimeOffset.UtcNow) is var d && d > TimeSpan.Zero ? d : TimeSpan.FromSeconds(1);
        return TimeSpan.FromSeconds(Math.Min(60, Math.Pow(2, attempt))) + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 1000));
    }

    /// <summary>Liest die Rollen (roles-Claim) aus einem Token, für den Berechtigungs-Selbsttest.</summary>
    public static IReadOnlyList<string> RolesFromToken(string jwt)
    {
        var parts = jwt.Split('.');
        if (parts.Length < 2) return Array.Empty<string>();
        var payload = parts[1].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
        using var doc = JsonDocument.Parse(Convert.FromBase64String(payload));
        return doc.RootElement.TryGetProperty("roles", out var roles) && roles.ValueKind == JsonValueKind.Array
            ? roles.EnumerateArray().Select(r => r.GetString() ?? "").ToList()
            : Array.Empty<string>();
    }
}
