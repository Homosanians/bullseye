using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;

namespace Bullseye.Tests.Unit.Control;

/// <summary>Armed and Disarmed (1d Task 15b): the switch, the weekly schedule, and a switch by hand until the schedule's next change.</summary>
public class ArmedStateTests
{
    /// <summary>Monday 2 November 2026, noon, UTC.</summary>
    private static readonly DateTimeOffset MondayNoon = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Armed at night: 22:00 to 07:00 every day.</summary>
    private static readonly WeekSchedule Nights = Schedule(new string('1', 7) + new string('0', 15) + "11");

    private static WeekSchedule Schedule(string day)
    {
        Assert.True(WeekSchedule.TryParse([.. Enumerable.Repeat(day, 7)], out WeekSchedule? schedule));
        return schedule;
    }

    private static ArmedNow At(ArmedSwitch hand, WeekSchedule? schedule, DateTimeOffset now) => ArmedState.At(hand, schedule, now, TimeZoneInfo.Utc);

    [Fact]
    public void Without_a_schedule_the_switch_decides_and_nothing_ends_it()
    {
        Assert.Equal(new ArmedNow(true, true, null), At(new ArmedSwitch(true, null), null, MondayNoon));
        Assert.Equal(new ArmedNow(false, true, null), At(new ArmedSwitch(false, MondayNoon), null, MondayNoon.AddDays(30)));
    }

    [Fact]
    public void The_schedule_arms_and_a_hand_switch_holds_until_its_next_change()
    {
        DateTimeOffset tenPm = MondayNoon.AddHours(10);
        DateTimeOffset sevenAm = MondayNoon.AddHours(19);

        // Never switched by hand: the schedule decides, and says when it next changes.
        Assert.Equal(new ArmedNow(false, false, tenPm), At(new ArmedSwitch(true, null), Nights, MondayNoon));
        Assert.Equal(new ArmedNow(true, false, sevenAm), At(new ArmedSwitch(false, null), Nights, tenPm));

        // Armed by hand at noon: armed until the schedule's next change at 22:00, which arms too; then the schedule holds it.
        var armedAtNoon = new ArmedSwitch(true, MondayNoon);
        Assert.Equal(new ArmedNow(true, true, tenPm), At(armedAtNoon, Nights, MondayNoon));
        Assert.Equal(new ArmedNow(true, true, tenPm), At(armedAtNoon, Nights, tenPm.AddMinutes(-1)));
        Assert.Equal(new ArmedNow(true, false, sevenAm), At(armedAtNoon, Nights, tenPm));
        Assert.Equal(new ArmedNow(false, false, sevenAm.AddHours(15)), At(armedAtNoon, Nights, sevenAm));

        // Disarmed by hand at 23:00: disarmed until 07:00, then the schedule (off by day) and its next change at 22:00.
        var disarmedAtEleven = new ArmedSwitch(false, tenPm.AddHours(1));
        Assert.Equal(new ArmedNow(false, true, sevenAm), At(disarmedAtEleven, Nights, sevenAm.AddMinutes(-1)));
        Assert.Equal(new ArmedNow(false, false, sevenAm.AddHours(15)), At(disarmedAtEleven, Nights, sevenAm));

        // A switch made after now is not in effect yet.
        Assert.Equal(new ArmedNow(false, false, tenPm), At(new ArmedSwitch(true, MondayNoon.AddHours(1)), Nights, MondayNoon));
    }

    [Fact]
    public void A_schedule_that_never_changes_lets_a_hand_switch_hold_for_good()
    {
        WeekSchedule always = Schedule(new string('1', 24));

        Assert.Equal(new ArmedNow(true, false, null), At(new ArmedSwitch(false, null), always, MondayNoon));
        Assert.Equal(new ArmedNow(false, true, null), At(new ArmedSwitch(false, MondayNoon), always, MondayNoon.AddDays(9)));
    }

    [Fact]
    public void The_hours_are_the_box_zone_s_wall_clock()
    {
        // 22:00 in a zone 3 hours east of UTC is 19:00 UTC.
        TimeZoneInfo east = TimeZoneInfo.CreateCustomTimeZone("east", TimeSpan.FromHours(3), "east", "east");

        ArmedNow now = ArmedState.At(new ArmedSwitch(false, null), Nights, MondayNoon, east);

        Assert.Equal(new ArmedNow(false, false, MondayNoon.AddHours(7)), now);
    }
}
