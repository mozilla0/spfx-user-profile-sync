using Cronos;
using UpsSync.Models;

namespace UpsSync.Sync;

/// <summary>Wertet einen oder mehrere Cron-Ausdrücke (getrennt durch "|") in der Zeitzone des Profils aus.</summary>
public static class ScheduleEvaluator
{
    public static IReadOnlyList<CronExpression> Parse(string cron)
    {
        var list = new List<CronExpression>();
        foreach (var part in cron.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            list.Add(CronExpression.Parse(part, CronFormat.Standard));
        if (list.Count == 0) throw new FormatException("Kein Cron-Ausdruck angegeben.");
        return list;
    }

    public static bool TryValidate(string cron, out string? error)
    {
        try
        {
            Parse(cron);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is CronFormatException or FormatException)
        {
            error = ex.Message;
            return false;
        }
    }

    public static TimeZoneInfo Zone(SyncSchedule s)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(string.IsNullOrWhiteSpace(s.TimeZone) ? "Europe/Zurich" : s.TimeZone); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.Utc; }
    }

    /// <summary>True, wenn zwischen (fromUtc, toUtc] mindestens eine Ausführung fällig war.</summary>
    public static bool IsDue(SyncSchedule s, DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        var zone = Zone(s);
        return Parse(s.Cron).Any(c => c.GetNextOccurrence(fromUtc, zone) is { } next && next <= toUtc);
    }

    public static DateTimeOffset? Next(SyncSchedule s, DateTimeOffset afterUtc)
    {
        var zone = Zone(s);
        return Parse(s.Cron).Select(c => c.GetNextOccurrence(afterUtc, zone)).Where(x => x.HasValue).Min();
    }
}
