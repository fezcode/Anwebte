using Anwebte.Core.State;

namespace Anwebte.Core.Tests.State;

public class ScheduleClockTests
{
    static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
    static DateTimeOffset Utc(string s) => DateTimeOffset.Parse(s + "Z", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public void ScheduleClock_NextDue()
    {
        var every = new ScheduleDef("s", "c", EveryMinutes: 15);
        var now = Utc("2026-06-01T10:00:00");
        Assert.Equal(now, ScheduleClock.NextDue(every, null, now, Berlin));                     // never run: due now
        Assert.Equal(Utc("2026-06-01T10:10:00"), ScheduleClock.NextDue(every, Utc("2026-06-01T09:55:00"), now, Berlin));

        var daily = new ScheduleDef("d", "c", DailyAt: "07:30");
        // 07:30 in Berlin in June is 05:30Z. Not run yet today and it is past: due today's time (one catch-up run).
        Assert.Equal(Utc("2026-06-01T05:30:00"), ScheduleClock.NextDue(daily, Utc("2026-05-31T05:30:00"), now, Berlin));
        // Already ran today: tomorrow.
        Assert.Equal(Utc("2026-06-02T05:30:00"), ScheduleClock.NextDue(daily, Utc("2026-06-01T05:31:00"), now, Berlin));
        // Never run and today's time has passed: tomorrow (no surprise run when the schedule is made).
        Assert.Equal(Utc("2026-06-02T05:30:00"), ScheduleClock.NextDue(daily, null, now, Berlin));
        Assert.Equal(Utc("2026-06-01T05:30:00"), ScheduleClock.NextDue(daily, null, Utc("2026-06-01T04:00:00"), Berlin));

        // DST: 02:30 does not exist on 2026-03-29 in Berlin (clocks jump 02:00 -> 03:00): it runs at 03:30 local, 01:30Z.
        var night = new ScheduleDef("n", "c", DailyAt: "02:30");
        Assert.Equal(Utc("2026-03-29T01:30:00"), ScheduleClock.NextDue(night, Utc("2026-03-28T01:30:00"), Utc("2026-03-28T12:00:00"), Berlin));

        Assert.Null(ScheduleClock.Parse("25:00"));
        Assert.Equal(new TimeOnly(7, 5), ScheduleClock.Parse("7:05"));
        Assert.Equal(DateTimeOffset.MaxValue, ScheduleClock.NextDue(daily with { Enabled = false }, null, now, Berlin));
    }

    [Fact]
    public void Schedules_RoundTrip_InLocalState()
    {
        var dir = Path.Combine(Path.GetTempPath(), "anwebte-sched-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var s = new LocalState();
            s.Schedules.Add(new ScheduleDef("Nightly", "users-api", "admin", "ci", 0, "02:00", true));
            s.Schedules.Add(new ScheduleDef("Often", "users-api", EveryMinutes: 5, Enabled: false));
            s.ScheduleRuns["Nightly"] = new ScheduleRun(Utc("2026-06-01T00:00:00"), false, "2 of 3 tests passed");
            s.Save(dir);
            var back = LocalState.Load(dir);
            Assert.Equal(s.Schedules, back.Schedules);
            Assert.Equal(s.ScheduleRuns["Nightly"], back.ScheduleRuns["Nightly"]);
        }
        finally { Directory.Delete(dir, true); }
    }
}
