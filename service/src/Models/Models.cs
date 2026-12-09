using System.Text.Json;
using System.Text.Json.Serialization;

namespace UpsSync.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SyncDirection { ToUps, ToEntra, Both }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ConflictPolicy { EntraWins, UpsWins, Skip }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TransformKind { None, Trim, Upper, Lower, Map, Template, MultiValue }

public sealed class AttributeMapping
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    /// <summary>Entra-Attribut, z. B. "department", "employeeOrgData.costCenter",
    /// "onPremisesExtensionAttributes.extensionAttribute3" oder "extension_{appId}_name".</summary>
    public string EntraAttribute { get; set; } = "";
    /// <summary>Interner Name der UPS-Eigenschaft.</summary>
    public string UpsProperty { get; set; } = "";
    public SyncDirection Direction { get; set; } = SyncDirection.ToUps;
    public ConflictPolicy Conflict { get; set; } = ConflictPolicy.EntraWins;
    public TransformKind Transform { get; set; } = TransformKind.None;
    /// <summary>Parameter der Transformation: bei Map "ZH=Zürich; UR=Altdorf", bei Template "{department} / {city}",
    /// bei MultiValue das Trennzeichen (Standard ";").</summary>
    public string? TransformParameter { get; set; }
    /// <summary>Leere Quellwerte ebenfalls schreiben (löscht den Zielwert).</summary>
    public bool WriteEmpty { get; set; }
}

public sealed class SyncSchedule
{
    /// <summary>Ein oder mehrere Cron-Ausdrücke (5 Felder), getrennt durch "|".</summary>
    public string Cron { get; set; } = "0 * * * *";
    public string TimeZone { get; set; } = "Europe/Zurich";
    /// <summary>Darstellung im WebPart (Häufigkeit, Uhrzeiten, Tage). Für den Dienst ohne Bedeutung.</summary>
    public JsonElement? Ui { get; set; }
    /// <summary>Lesbarer Text, vom WebPart erzeugt, z. B. "2× täglich um 07:00 und 17:00 Uhr".</summary>
    public string? Description { get; set; }
}

public sealed class SyncScope
{
    /// <summary>Graph-OData-Filter, z. B. "accountEnabled eq true and userType eq 'Member'".</summary>
    public string? UserFilter { get; set; } = "accountEnabled eq true and userType eq 'Member'";
    /// <summary>Optional: nur (transitive) Mitglieder dieser Gruppe.</summary>
    public string? GroupId { get; set; }
    public string? GroupDisplayName { get; set; }
}

public sealed class SyncProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "Neues Profil";
    public bool Enabled { get; set; } = true;
    public bool UseDelta { get; set; } = true;
    public bool DryRunOnly { get; set; }
    public SyncSchedule Schedule { get; set; } = new();
    public SyncScope Scope { get; set; } = new();
    public List<AttributeMapping> Mappings { get; set; } = new();

    // Laufzeitinformationen (vom Dienst gepflegt)
    public DateTimeOffset? LastScheduledUtc { get; set; }
    public string? LastRunId { get; set; }
    public string? LastRunStatus { get; set; }
    public DateTimeOffset? LastRunUtc { get; set; }
    public string? LastRunSummary { get; set; }
    public DateTimeOffset? NextRunUtc { get; set; }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RunStatus { Queued, Running, Succeeded, Warning, Failed }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RunTrigger { Schedule, Manual, Full, DryRun }

public sealed class RunRecord
{
    public string RunId { get; set; } = "";
    public string ProfileId { get; set; } = "";
    public string ProfileName { get; set; } = "";
    public RunTrigger Trigger { get; set; }
    public RunStatus Status { get; set; } = RunStatus.Queued;
    public string? StartedBy { get; set; }
    public DateTimeOffset QueuedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedUtc { get; set; }
    public DateTimeOffset? EndedUtc { get; set; }
    public int Checked { get; set; }
    public int Changed { get; set; }
    public int Conflicts { get; set; }
    public int Errors { get; set; }
    public bool DryRun { get; set; }
    public bool Full { get; set; }
    public string? Message { get; set; }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LogKind { Change, Conflict, Error, Info }

public sealed class LogEntry
{
    public DateTimeOffset TimeUtc { get; set; } = DateTimeOffset.UtcNow;
    public string? Upn { get; set; }
    public string? DisplayName { get; set; }
    public string? Attribute { get; set; }
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
    public string? Direction { get; set; }
    public string Result { get; set; } = "";
    public LogKind Kind { get; set; }
}

public sealed class RunRequest
{
    public string RunId { get; set; } = "";
    public string ProfileId { get; set; } = "";
    public bool Full { get; set; }
    public bool DryRun { get; set; }
}

public sealed class ServiceSettings
{
    public int MaxParallel { get; set; } = 8;
    public int RetentionDays { get; set; } = 30;
    public int MaxLogEntriesPerRun { get; set; } = 5000;
    public DateTimeOffset? LastCleanupUtc { get; set; }
}

public sealed class CreateExtensionRequest
{
    public string Name { get; set; } = "";
    public string DataType { get; set; } = "String";
    public bool IsMultiValued { get; set; }
}

public sealed class PreviewRequest
{
    public string Upn { get; set; } = "";
    /// <summary>Optional: ungespeicherten Profilstand aus dem Editor prüfen.</summary>
    public SyncProfile? Profile { get; set; }
}

public sealed class PreviewDecision
{
    public string Attribute { get; set; } = "";
    public string? EntraValue { get; set; }
    public string? UpsValue { get; set; }
    public string? LastSyncedValue { get; set; }
    public string Action { get; set; } = "";
    public string? Target { get; set; }
    public string? NewValue { get; set; }
}

public sealed class PermissionCheck
{
    public string Name { get; set; } = "";
    public string Purpose { get; set; } = "";
    public bool Ok { get; set; }
    public string? Detail { get; set; }
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };
}
