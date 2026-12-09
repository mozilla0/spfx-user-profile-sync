using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using UpsSync.Models;

namespace UpsSync.Sync;

/// <summary>Ein Attributwert: leer, einzelner oder mehrere Werte.</summary>
public sealed record AttrValue(IReadOnlyList<string> Values)
{
    public static readonly AttrValue Empty = new(Array.Empty<string>());
    public static AttrValue Of(string? s) => string.IsNullOrEmpty(s) ? Empty : new AttrValue(new[] { s });
    public bool IsEmpty => Values.Count == 0 || Values.All(string.IsNullOrEmpty);
    public string Display => IsEmpty ? "—" : string.Join("; ", Values);
    public string Normalized => string.Join("\u001f", Values.Select(v => v.Trim()).Where(v => v.Length > 0));
    public string Hash => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Normalized)))[..16];
    public bool SameAs(AttrValue other) => string.Equals(Normalized, other.Normalized, StringComparison.Ordinal);
}

/// <summary>Lesen und Schreiben von Entra-Attributen anhand eines Pfads.</summary>
public static class EntraAttributes
{
    /// <summary>Attribute, die in Graph Arrays sind.</summary>
    private static readonly HashSet<string> ArrayAttributes = new(StringComparer.OrdinalIgnoreCase)
        { "businessPhones", "otherMails", "imAddresses", "proxyAddresses", "interests", "skills", "schools", "pastProjects", "responsibilities" };

    /// <summary>Nur lesbar bzw. nicht per PATCH schreibbar.</summary>
    private static readonly HashSet<string> ReadOnlyAttributes = new(StringComparer.OrdinalIgnoreCase)
        { "manager", "id", "userPrincipalName", "mail", "proxyAddresses", "imAddresses", "onPremisesSyncEnabled", "createdDateTime" };

    public static bool IsDirectoryExtension(string path) => path.StartsWith("extension_", StringComparison.OrdinalIgnoreCase);

    public static bool IsWritable(string path) => !ReadOnlyAttributes.Contains(path.Split('.')[0]);

    /// <summary>Feld für $select.</summary>
    public static string SelectField(string path) => path.Split('.')[0];

    public static AttrValue Read(JsonElement user, string path)
    {
        if (string.Equals(path, "manager", StringComparison.OrdinalIgnoreCase))
        {
            return user.TryGetProperty("manager", out var m) && m.ValueKind == JsonValueKind.Object && m.TryGetProperty("userPrincipalName", out var mu)
                ? AttrValue.Of(mu.GetString())
                : AttrValue.Empty;
        }
        var current = user;
        foreach (var seg in path.Split('.'))
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(seg, out var next)) return AttrValue.Empty;
            current = next;
        }
        return FromElement(current);
    }

    public static AttrValue FromElement(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => AttrValue.Of(e.GetString()),
        JsonValueKind.Number => AttrValue.Of(e.GetRawText()),
        JsonValueKind.True => AttrValue.Of("true"),
        JsonValueKind.False => AttrValue.Of("false"),
        JsonValueKind.Array => new AttrValue(e.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() ?? "" : x.GetRawText()).Where(s => s.Length > 0).ToList()),
        _ => AttrValue.Empty
    };

    /// <summary>Fügt den Wert in den PATCH-Body ein. dataType stammt aus dem Schema der Verzeichniserweiterung.</summary>
    public static void Write(JsonObject patch, string path, AttrValue value, JsonElement user, string? dataType, bool isMultiValued)
    {
        var segs = path.Split('.');
        var currentEl = ReadElement(user, segs);
        var asArray = isMultiValued || ArrayAttributes.Contains(segs[0]) || currentEl is { ValueKind: JsonValueKind.Array };
        JsonNode? node;
        if (asArray)
        {
            var arr = new JsonArray();
            foreach (var v in value.Values) arr.Add(Convert(v, dataType, currentEl));
            node = arr;
        }
        else
        {
            node = value.IsEmpty ? null : Convert(value.Values[0], dataType, currentEl);
        }

        if (segs.Length == 1)
        {
            patch[segs[0]] = node;
            return;
        }
        if (patch[segs[0]] is not JsonObject parent)
        {
            parent = new JsonObject();
            patch[segs[0]] = parent;
        }
        parent[segs[1]] = node;
    }

    private static JsonElement? ReadElement(JsonElement user, string[] segs)
    {
        var current = user;
        foreach (var seg in segs)
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(seg, out var next)) return null;
            current = next;
        }
        return current;
    }

    private static JsonNode? Convert(string v, string? dataType, JsonElement? current)
    {
        var kind = dataType?.ToLowerInvariant() ?? (current?.ValueKind switch
        {
            JsonValueKind.Number => "integer",
            JsonValueKind.True or JsonValueKind.False => "boolean",
            _ => "string"
        });
        return kind switch
        {
            "integer" when long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) => JsonValue.Create(l),
            "boolean" when bool.TryParse(v, out var b) => JsonValue.Create(b),
            "datetime" when DateTimeOffset.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) => JsonValue.Create(d.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ")),
            _ => JsonValue.Create(v)
        };
    }
}

/// <summary>Werte aus dem SharePoint User Profile.</summary>
public static class UpsAttributes
{
    public static AttrValue Read(IReadOnlyDictionary<string, string> props, string property, bool multi)
    {
        if (!props.TryGetValue(property, out var raw) || string.IsNullOrEmpty(raw)) return AttrValue.Empty;
        if (!multi) return AttrValue.Of(raw);
        // Mehrwertige UPS-Eigenschaften kommen durch "|" getrennt zurück.
        return new AttrValue(raw.Split('|', ';').Select(x => x.Trim()).Where(x => x.Length > 0).ToList());
    }
}
