using Bullseye.Control.Domain.Analysis;

namespace Bullseye.Tests.Unit.Control;

public class AlertRuleTests
{
    private const string Off = "000000000000000000000000";

    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    /// <summary>A week with the given hour on every day.</summary>
    private static WeekSchedule Hour(int hour)
    {
        string day = Off[..hour] + "1" + Off[(hour + 1)..];
        Assert.True(WeekSchedule.TryParse([.. Enumerable.Repeat(day, 7)], out WeekSchedule? schedule));
        return schedule;
    }

    private static Zone ZoneOf(ZoneKind kind = ZoneKind.Zone, string[]? labels = null, WeekSchedule? schedule = null) =>
        new("z1", "Gate", kind, [new(0, 0), new(1, 0), new(1, 1)], labels ?? ["person"], schedule, null, "zone-1");

    [Fact]
    public void An_alert_needs_the_label_the_zone_and_the_schedule()
    {
        // 22:00 UTC is midnight in Berlin's summer: the schedule's 0 hour.
        var at = new DateTimeOffset(2026, 7, 1, 22, 30, 0, TimeSpan.Zero);
        Zone night = ZoneOf(schedule: Hour(0));

        Assert.True(AlertRule.Fires("person", night, at, Berlin));
        Assert.False(AlertRule.Fires("vehicle", night, at, Berlin));
        Assert.False(AlertRule.Fires("person", night, at.AddHours(1), Berlin));
        Assert.False(AlertRule.Fires("person", ZoneOf(ZoneKind.ObjectMask, labels: []), at, Berlin));
        Assert.False(AlertRule.Fires("person", ZoneOf(ZoneKind.MotionMask, labels: []), at, Berlin));
    }

    [Fact]
    public void The_schedule_is_read_in_the_box_zone_across_a_daylight_saving_change()
    {
        // Berlin leaves summer time at 01:00 UTC on 2026-10-25: 08:00 local is 06:00 UTC before and 07:00 UTC after.
        Zone morning = ZoneOf(schedule: Hour(8));

        Assert.True(AlertRule.Fires("person", morning, new DateTimeOffset(2026, 10, 24, 6, 15, 0, TimeSpan.Zero), Berlin));
        Assert.False(AlertRule.Fires("person", morning, new DateTimeOffset(2026, 10, 26, 6, 15, 0, TimeSpan.Zero), Berlin));
        Assert.True(AlertRule.Fires("person", morning, new DateTimeOffset(2026, 10, 26, 7, 15, 0, TimeSpan.Zero), Berlin));
    }

    [Fact]
    public void A_zone_without_a_schedule_is_always_on()
    {
        Zone always = ZoneOf(labels: ["person", "animal"]);

        for (int hour = 0; hour < 24; hour++)
        {
            Assert.True(AlertRule.Fires("animal", always, new DateTimeOffset(2026, 1, 5, hour, 0, 0, TimeSpan.Zero), Berlin));
        }
    }
}
