using System.Text.RegularExpressions;
using UpsSync.Models;

namespace UpsSync.Sync;

/// <summary>
/// Wendet die Transformation einer Zuordnung auf den Quellwert an (Richtung Quelle → Ziel).
/// </summary>
public static partial class Transformer
{
    /// <param name="lookup">Liefert weitere Werte der Quelle für Vorlagen, z. B. {department}.</param>
    public static AttrValue Apply(AttrValue source, AttributeMapping m, Func<string, string?> lookup)
    {
        switch (m.Transform)
        {
            case TransformKind.None:
                return source;
            case TransformKind.Trim:
                return new AttrValue(source.Values.Select(v => v.Trim()).Where(v => v.Length > 0).ToList());
            case TransformKind.Upper:
                return new AttrValue(source.Values.Select(v => v.ToUpperInvariant()).ToList());
            case TransformKind.Lower:
                return new AttrValue(source.Values.Select(v => v.ToLowerInvariant()).ToList());
            case TransformKind.Map:
            {
                var map = ParseMap(m.TransformParameter);
                map.TryGetValue("*", out var fallback);
                var result = source.Values.Select(v => map.TryGetValue(v.Trim(), out var mapped) ? mapped : fallback ?? v).Where(v => v.Length > 0).ToList();
                return new AttrValue(result);
            }
            case TransformKind.Template:
            {
                var template = m.TransformParameter ?? "{value}";
                var text = Placeholder().Replace(template, match =>
                {
                    var key = match.Groups[1].Value;
                    return key.Equals("value", StringComparison.OrdinalIgnoreCase) ? source.Display.Replace("—", "") : lookup(key) ?? "";
                });
                // Trennzeichen am Rand entfernen, falls Platzhalter leer waren (z. B. " / Altdorf").
                text = text.Trim().Trim('/', '-', ',', '|').Trim();
                return AttrValue.Of(text);
            }
            case TransformKind.MultiValue:
            {
                var sep = string.IsNullOrEmpty(m.TransformParameter) ? ";" : m.TransformParameter;
                return new AttrValue(source.Values.SelectMany(v => v.Split(sep)).Select(v => v.Trim()).Where(v => v.Length > 0).Distinct().ToList());
            }
            default:
                return source;
        }
    }

    /// <summary>"ZH=Zürich; UR=Altdorf" (auch zeilenweise). "*=Wert" ist der Ersatzwert für alles andere.</summary>
    public static Dictionary<string, string> ParseMap(string? parameter)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(parameter)) return map;
        foreach (var pair in parameter.Split(new[] { ';', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            if (idx < 0) continue;
            map[pair[..idx].Trim()] = pair[(idx + 1)..].Trim();
        }
        return map;
    }

    /// <summary>Prüft eine Zuordnung; liefert Fehlertexte für das WebPart.</summary>
    public static IEnumerable<string> Validate(AttributeMapping m)
    {
        if (string.IsNullOrWhiteSpace(m.EntraAttribute)) yield return "Entra-Attribut fehlt.";
        if (string.IsNullOrWhiteSpace(m.UpsProperty)) yield return "UPS-Eigenschaft fehlt.";
        if (m.Direction == SyncDirection.Both && m.Transform is not (TransformKind.None or TransformKind.Trim))
            yield return $"«{m.EntraAttribute}»: Bei beidseitigem Sync sind nur «Keine» und «Trim» möglich.";
        if (m.Direction != SyncDirection.ToUps && !EntraAttributes.IsWritable(m.EntraAttribute))
            yield return $"«{m.EntraAttribute}» kann in Entra ID nicht geschrieben werden.";
        if (m.Transform == TransformKind.Map && Transformer.ParseMap(m.TransformParameter).Count == 0)
            yield return $"«{m.EntraAttribute}»: Wertzuordnung ohne Einträge (Format: A=B; C=D).";
        if (m.Transform == TransformKind.Template && string.IsNullOrWhiteSpace(m.TransformParameter))
            yield return $"«{m.EntraAttribute}»: Vorlage ist leer.";
    }

    [GeneratedRegex(@"\{([A-Za-z0-9_.\-]+)\}")]
    private static partial Regex Placeholder();
}
