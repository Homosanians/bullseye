using Bullseye.Control.Domain.Analysis;

namespace Bullseye.Tests.Unit.Control;

public class WeekScheduleTests
{
    private const string Off = "000000000000000000000000";

    /// <summary>A week with only the given hour of the given day on (0 is Monday).</summary>
    private static WeekSchedule Only(int day, int hour)
    {
        string[] days = [.. Enumerable.Repeat(Off, 7)];
        days[day] = Off[..hour] + "1" + Off[(hour + 1)..];
        Assert.True(WeekSchedule.TryParse(days, out WeekSchedule? schedule));
        return schedule;
    }

    [Fact]
    public void An_hour_block_is_on_in_the_box_zone_not_in_utc()
    {
        TimeZoneInfo tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

        // Monday 22:00 to 23:00 in Tokyo is Monday 13:00 to 14:00 UTC.
        WeekSchedule schedule = Only(0, 22);
        var mondayTenPmTokyo = new DateTimeOffset(2026, 11, 2, 13, 30, 0, TimeSpan.Zero);
        var mondayTenPmUtc = new DateTimeOffset(2026, 11, 2, 22, 30, 0, TimeSpan.Zero);

        Assert.True(schedule.IsOn(mondayTenPmTokyo, tokyo));
        Assert.False(schedule.IsOn(mondayTenPmUtc, tokyo));
        Assert.True(schedule.IsOn(mondayTenPmUtc, TimeZoneInfo.Utc));

        // The day is the zone's too: Sunday 23:30 UTC is already Monday 08:30 in Tokyo, so Monday's first hour starts there.
        WeekSchedule mondayEight = Only(0, 8);
        Assert.True(mondayEight.IsOn(new DateTimeOffset(2026, 11, 1, 23, 30, 0, TimeSpan.Zero), tokyo));
    }

    [Fact]
    public void The_schedule_follows_the_wall_clock_across_a_daylight_saving_change()
    {
        TimeZoneInfo berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

        // Saturday 07:00 to 08:00 in Berlin; summer time ends on Sunday 25 October 2026.
        WeekSchedule schedule = Only(5, 7);
        var summer = new DateTimeOffset(2026, 10, 24, 5, 15, 0, TimeSpan.Zero);
        var winter = new DateTimeOffset(2026, 10, 31, 6, 15, 0, TimeSpan.Zero);

        Assert.True(schedule.IsOn(summer, berlin));
        Assert.True(schedule.IsOn(winter, berlin));

        // The same UTC hour a week apart is a different wall-clock hour, so it is off once the clocks went back.
        Assert.False(schedule.IsOn(winter.AddHours(-1), berlin));
        Assert.False(schedule.IsOn(summer.AddHours(1), berlin));
    }

    [Fact]
    public void A_malformed_schedule_is_refused()
    {
        string on = new('1', 24);
        string[] week = [.. Enumerable.Repeat(on, 7)];

        Assert.True(WeekSchedule.TryParse(week, out WeekSchedule? full));
        Assert.Equal(week, full.Days);

        Assert.False(WeekSchedule.TryParse(null, out _));
        Assert.False(WeekSchedule.TryParse([.. week.Take(6)], out _));
        Assert.False(WeekSchedule.TryParse([.. week, on], out _));
        Assert.False(WeekSchedule.TryParse([.. week.Take(6), on[..23]], out _));
        Assert.False(WeekSchedule.TryParse([.. week.Take(6), on + "0"], out _));
        Assert.False(WeekSchedule.TryParse([.. week.Take(6), "1111111111112111111111111"[..24]], out _));
        Assert.False(WeekSchedule.TryParse([.. week.Take(6), null], out WeekSchedule? none));
        Assert.Null(none);
    }

    [Fact]
    public void Monday_comes_first_and_sunday_last()
    {
        WeekSchedule sunday = Only(6, 12);
        WeekSchedule monday = Only(0, 12);
        var sundayNoon = new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero);

        Assert.True(sunday.IsOn(sundayNoon, TimeZoneInfo.Utc));
        Assert.False(monday.IsOn(sundayNoon, TimeZoneInfo.Utc));
        Assert.True(monday.IsOn(sundayNoon.AddDays(1), TimeZoneInfo.Utc));
    }
}
