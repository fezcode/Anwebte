using System.Globalization;

namespace Anwebte.Core.State;

/// <summary>
/// A collection run on a schedule while the app is open: every N minutes, or daily at a local time (DailyAt wins when
/// set). Folder narrows it to part of the collection; Environment is an environment's slug.
/// </summary>
public sealed record ScheduleDef(string Name, string Collection, string Folder = "", string? Environment = null, int EveryMinutes = 60,
    string? DailyAt = null, bool Enabled = true);

/// <summary>The last time a schedule ran: when, whether every request and test passed, and a one-line summary.</summary>
public sealed record ScheduleRun(DateTimeOffset At, bool Passed, string Summary);

public static class ScheduleClock
{
    public static TimeOnly? Parse(string? hhmm) =>
        TimeOnly.TryParseExact(hhmm?.Trim() ?? "", ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;

    /// <summary>
    /// When the schedule is next due. Every N minutes: N after the last run (now when it never ran). Daily: today's
    /// time if it has not run since then (one catch-up run when the app was closed through it), else tomorrow's; a
    /// schedule that never ran starts at the next occurrence. A local time skipped by a DST change runs after the gap.
    /// </summary>
    public static DateTimeOffset NextDue(ScheduleDef d, DateTimeOffset? last, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (!d.Enabled) return DateTimeOffset.MaxValue;
        if (Parse(d.DailyAt) is not { } at)
            return last is { } l ? l.AddMinutes(Math.Max(1, d.EveryMinutes)) : now;
        var localNow = TimeZoneInfo.ConvertTime(now, zone);
        var today = Occurrence(DateOnly.FromDateTime(localNow.DateTime), at, zone);
        if (last is null) return today >= now ? today : Occurrence(DateOnly.FromDateTime(localNow.DateTime).AddDays(1), at, zone);
        if (last < today) return today;
        return Occurrence(DateOnly.FromDateTime(localNow.DateTime).AddDays(1), at, zone);
    }

    static DateTimeOffset Occurrence(DateOnly day, TimeOnly at, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(at, DateTimeKind.Unspecified);
        // A time the clocks skip (spring forward): the same wall time after the gap.
        if (zone.IsInvalidTime(local))
        {
            var gap = zone.GetAdjustmentRules().FirstOrDefault(r => r.DateStart <= local && r.DateEnd >= local)?.DaylightDelta ?? TimeSpan.FromHours(1);
            local = local.Add(gap);
        }
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset);
    }
}
