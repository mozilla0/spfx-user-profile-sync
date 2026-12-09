using System.Text.Json;
using System.Text.Json.Nodes;
using UpsSync.Models;
using UpsSync.Sync;
using Xunit;

namespace UpsSync.Tests;

public class TransformerTests
{
    private static AttributeMapping M(TransformKind k, string? p = null, SyncDirection d = SyncDirection.ToUps) =>
        new() { EntraAttribute = "city", UpsProperty = "Standort", Transform = k, TransformParameter = p, Direction = d };

    [Fact]
    public void Map_ersetzt_Werte_und_nutzt_Ersatzwert()
    {
        var m = M(TransformKind.Map, "ZH=Zürich; UR=Altdorf; *=Andere");
        Assert.Equal("Zürich", Transformer.Apply(AttrValue.Of("ZH"), m, _ => null).Display);
        Assert.Equal("Altdorf", Transformer.Apply(AttrValue.Of(" ur "), m, _ => null).Display);
        Assert.Equal("Andere", Transformer.Apply(AttrValue.Of("BE"), m, _ => null).Display);
    }

    [Fact]
    public void Map_ohne_Ersatzwert_laesst_Wert_stehen()
    {
        var m = M(TransformKind.Map, "ZH=Zürich");
        Assert.Equal("BE", Transformer.Apply(AttrValue.Of("BE"), m, _ => null).Display);
    }

    [Fact]
    public void Vorlage_setzt_Platzhalter_ein_und_entfernt_leere_Trenner()
    {
        var m = M(TransformKind.Template, "{department} / {city}");
        var values = new Dictionary<string, string?> { ["department"] = "Informatik", ["city"] = "Altdorf" };
        Assert.Equal("Informatik / Altdorf", Transformer.Apply(AttrValue.Empty, m, k => values.GetValueOrDefault(k)).Display);
        values["department"] = null;
        Assert.Equal("Altdorf", Transformer.Apply(AttrValue.Empty, m, k => values.GetValueOrDefault(k)).Display);
    }

    [Fact]
    public void Mehrwertig_trennt_und_entfernt_Duplikate()
    {
        var v = Transformer.Apply(AttrValue.Of("SharePoint; Azure;;SharePoint"), M(TransformKind.MultiValue), _ => null);
        Assert.Equal(new[] { "SharePoint", "Azure" }, v.Values);
    }

    [Theory]
    [InlineData(TransformKind.Trim, "  x  ", "x")]
    [InlineData(TransformKind.Upper, "zh", "ZH")]
    [InlineData(TransformKind.Lower, "ZH", "zh")]
    public void Einfache_Transformationen(TransformKind k, string input, string expected) =>
        Assert.Equal(expected, Transformer.Apply(AttrValue.Of(input), M(k), _ => null).Display);

    [Fact]
    public void Beidseitig_mit_Wertzuordnung_ist_ungueltig() =>
        Assert.NotEmpty(Transformer.Validate(M(TransformKind.Map, "A=B", SyncDirection.Both)));

    [Fact]
    public void Manager_kann_nicht_nach_Entra_geschrieben_werden() =>
        Assert.NotEmpty(Transformer.Validate(new AttributeMapping { EntraAttribute = "manager", UpsProperty = "Manager", Direction = SyncDirection.ToEntra }));
}

public class AttributeTests
{
    private static readonly JsonElement User = JsonDocument.Parse("""
        { "id": "1", "department": "IT", "businessPhones": ["+41 41 000 00 00"],
          "employeeOrgData": { "costCenter": "4100", "division": null },
          "onPremisesExtensionAttributes": { "extensionAttribute3": "ZH" },
          "extension_abc_skills": ["A", "B"], "manager": { "userPrincipalName": "chef@contoso.ch" } }
        """).RootElement;

    [Theory]
    [InlineData("department", "IT")]
    [InlineData("employeeOrgData.costCenter", "4100")]
    [InlineData("employeeOrgData.division", "—")]
    [InlineData("onPremisesExtensionAttributes.extensionAttribute3", "ZH")]
    [InlineData("extension_abc_skills", "A; B")]
    [InlineData("manager", "chef@contoso.ch")]
    [InlineData("jobTitle", "—")]
    public void Liest_Pfade(string path, string expected) => Assert.Equal(expected, EntraAttributes.Read(User, path).Display);

    [Fact]
    public void Patch_fuer_verschachtelte_und_mehrwertige_Attribute()
    {
        var patch = new JsonObject();
        EntraAttributes.Write(patch, "employeeOrgData.costCenter", AttrValue.Of("4120"), User, null, false);
        EntraAttributes.Write(patch, "onPremisesExtensionAttributes.extensionAttribute3", AttrValue.Empty, User, null, false);
        EntraAttributes.Write(patch, "extension_abc_skills", new AttrValue(new[] { "C" }), User, "String", true);
        EntraAttributes.Write(patch, "extension_abc_level", AttrValue.Of("3"), User, "Integer", false);
        Assert.Equal("""{"employeeOrgData":{"costCenter":"4120"},"onPremisesExtensionAttributes":{"extensionAttribute3":null},"extension_abc_skills":["C"],"extension_abc_level":3}""",
            patch.ToJsonString());
    }

    [Fact]
    public void Hash_ist_unabhaengig_von_Leerzeichen() =>
        Assert.Equal(AttrValue.Of(" IT ").Hash, AttrValue.Of("IT").Hash);

    [Fact]
    public void Ups_mehrwertig_wird_an_Pipe_getrennt() =>
        Assert.Equal(new[] { "A", "B" }, UpsAttributes.Read(new Dictionary<string, string> { ["Skills"] = "A|B" }, "Skills", true).Values);
}

public class ScheduleTests
{
    [Fact]
    public void Mehrere_Ausdruecke_werden_unterstuetzt()
    {
        var s = new SyncSchedule { Cron = "30 7 * * 1-5 | 15 17 * * 1-5", TimeZone = "Europe/Zurich" };
        Assert.True(ScheduleEvaluator.TryValidate(s.Cron, out _));
        // Mittwoch, 9.12.2026 07:29 Zürich = 06:29 UTC
        var from = new DateTimeOffset(2026, 12, 9, 6, 29, 0, TimeSpan.Zero);
        Assert.True(ScheduleEvaluator.IsDue(s, from, from.AddMinutes(5)));
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 16, 15, 0, TimeSpan.Zero), ScheduleEvaluator.Next(s, from.AddMinutes(5)));
    }

    [Fact]
    public void Ungueltiger_Ausdruck_wird_erkannt() => Assert.False(ScheduleEvaluator.TryValidate("jede Stunde", out _));

    [Fact]
    public void Samstag_nicht_faellig_bei_Werktagen()
    {
        var s = new SyncSchedule { Cron = "0 6 * * 1-5" };
        var sat = new DateTimeOffset(2026, 12, 12, 4, 0, 0, TimeSpan.Zero);
        Assert.False(ScheduleEvaluator.IsDue(s, sat, sat.AddHours(4)));
    }
}
