using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Control;

public class ModesTests
{
    // 12 October 2026 is a Monday. All times are local wall-clock times.
    private static readonly DateTime Monday = new(2026, 10, 12);

    /// <summary>Every day: Night until 07:00, Home until 18:00, Away until 22:00, then Night.</summary>
    private static readonly ModeSchedule Daily = Schedule((_, hour) => hour switch
    {
        < 7 => "Night",
        < 18 => "Home",
        < 22 => "Away",
        _ => "Night",
    });

    [Fact]
    public void Without_a_schedule_or_a_switch_the_one_mode_is_Default()
    {
        Assert.Equal(new ActiveMode("Default", ActiveModeReason.Schedule), Modes.Active(null, null, At(0, 14)));
    }

    [Theory]
    [InlineData(0, 0, "Night")]
    [InlineData(0, 6, "Night")]
    [InlineData(0, 7, "Home")]
    [InlineData(3, 17, "Home")]
    [InlineData(3, 18, "Away")]
    [InlineData(6, 21, "Away")]
    [InlineData(6, 23, "Night")]
    public void Without_a_switch_the_schedule_decides(int day, int hour, string mode)
    {
        Assert.Equal(new ActiveMode(mode, ActiveModeReason.Schedule), Modes.Active(Daily, null, At(day, hour, 30)));
    }

    [Fact]
    public void The_grid_starts_on_Monday_at_midnight_and_ends_on_Sunday_at_23()
    {
        string[] hours = [.. Enumerable.Repeat("Home", ModeSchedule.HoursPerWeek)];
        hours[0] = "First";
        hours[^1] = "Last";
        var schedule = new ModeSchedule(hours);

        Assert.Equal("First", Modes.Active(schedule, null, At(0, 0, 59)).Mode);
        Assert.Equal("Home", Modes.Active(schedule, null, At(0, 1)).Mode);
        Assert.Equal("Last", Modes.Active(schedule, null, At(6, 23)).Mode);
        Assert.Equal("First", Modes.Active(schedule, null, At(7, 0)).Mode);
    }

    [Theory]
    [InlineData(14, 0)]
    [InlineData(14, 1)]
    [InlineData(16, 30)]
    [InlineData(17, 59)]
    public void A_switch_at_14_holds_until_the_next_scheduled_change_at_18(int hour, int minute)
    {
        var manual = new ManualModeSelection("Night", At(0, 14));

        ActiveMode active = Modes.Active(Daily, manual, At(0, hour, minute));

        Assert.Equal(new ActiveMode("Night", ActiveModeReason.ManualUntil, At(0, 18)), active);
    }

    [Theory]
    [InlineData(18, 0, "Away")]
    [InlineData(19, 30, "Away")]
    [InlineData(22, 0, "Night")]
    public void From_the_next_scheduled_change_on_the_schedule_decides_again(int hour, int minute, string mode)
    {
        var manual = new ManualModeSelection("Party", At(0, 14));

        Assert.Equal(new ActiveMode(mode, ActiveModeReason.Schedule), Modes.Active(Daily, manual, At(0, hour, minute)));
    }

    [Fact]
    public void A_switch_in_the_middle_of_an_hour_still_ends_on_the_hour_of_the_change()
    {
        var manual = new ManualModeSelection("Night", At(0, 14, 37));

        Assert.Equal(new ActiveMode("Night", ActiveModeReason.ManualUntil, At(0, 18)), Modes.Active(Daily, manual, At(0, 14, 37)));
        Assert.Equal(ActiveModeReason.Schedule, Modes.Active(Daily, manual, At(0, 18)).Reason);
    }

    [Fact]
    public void A_switch_made_exactly_on_a_scheduled_change_holds_until_the_change_after_it()
    {
        var manual = new ManualModeSelection("Home", At(0, 18));

        Assert.Equal(new ActiveMode("Home", ActiveModeReason.ManualUntil, At(0, 22)), Modes.Active(Daily, manual, At(0, 18)));
        Assert.Equal(new ActiveMode("Home", ActiveModeReason.ManualUntil, At(0, 22)), Modes.Active(Daily, manual, At(0, 21, 59)));
        Assert.Equal(new ActiveMode("Night", ActiveModeReason.Schedule), Modes.Active(Daily, manual, At(0, 22)));
    }

    [Fact]
    public void An_indefinite_hold_lasts_across_any_number_of_scheduled_changes()
    {
        var manual = new ManualModeSelection("Away", At(0, 14), ManualHold.Indefinite);

        foreach (DateTime now in new[] { At(0, 14), At(0, 18), At(0, 22), At(1, 7), At(5, 3), At(30, 12) })
        {
            Assert.Equal(new ActiveMode("Away", ActiveModeReason.ManualHeld), Modes.Active(Daily, manual, now));
        }
    }

    [Fact]
    public void When_the_schedule_changes_to_the_mode_switched_to_by_hand_the_schedule_is_the_reason_from_then_on()
    {
        // Away by hand at 14:00; the schedule itself turns to Away at 18:00 and to Night at 22:00.
        var manual = new ManualModeSelection("Away", At(0, 14));

        Assert.Equal(new ActiveMode("Away", ActiveModeReason.ManualUntil, At(0, 18)), Modes.Active(Daily, manual, At(0, 17)));
        Assert.Equal(new ActiveMode("Away", ActiveModeReason.Schedule), Modes.Active(Daily, manual, At(0, 18)));
        Assert.Equal(new ActiveMode("Night", ActiveModeReason.Schedule), Modes.Active(Daily, manual, At(0, 22)));
    }

    [Fact]
    public void A_switch_to_the_mode_the_schedule_already_has_is_still_a_manual_switch_until_the_next_change()
    {
        var manual = new ManualModeSelection("Home", At(0, 14));

        Assert.Equal(new ActiveMode("Home", ActiveModeReason.ManualUntil, At(0, 18)), Modes.Active(Daily, manual, At(0, 15)));
    }

    [Fact]
    public void The_next_change_may_be_on_another_day_or_in_the_next_week()
    {
        ModeSchedule weekdays = Schedule((day, hour) => day < 5 && hour is >= 9 and < 17 ? "Away" : "Home");
        var friday = new ManualModeSelection("Party", At(4, 20));
        var sunday = new ManualModeSelection("Party", At(6, 23, 30));

        Assert.Equal(new ActiveMode("Party", ActiveModeReason.ManualUntil, At(7, 9)), Modes.Active(weekdays, friday, At(6, 12)));
        Assert.Equal(new ActiveMode("Party", ActiveModeReason.ManualUntil, At(7, 9)), Modes.Active(weekdays, sunday, At(7, 8, 59)));
        Assert.Equal(new ActiveMode("Away", ActiveModeReason.Schedule), Modes.Active(weekdays, sunday, At(7, 9)));
    }

    [Theory]
    [InlineData(ManualHold.UntilNextScheduledChange)]
    [InlineData(ManualHold.Indefinite)]
    public void With_no_schedule_a_switch_simply_holds(ManualHold hold)
    {
        var manual = new ManualModeSelection("Away", At(0, 14), hold);

        Assert.Equal(new ActiveMode("Away", ActiveModeReason.ManualHeld), Modes.Active(null, manual, At(0, 14)));
        Assert.Equal(new ActiveMode("Away", ActiveModeReason.ManualHeld), Modes.Active(null, manual, At(400, 3)));
    }

    [Fact]
    public void With_a_schedule_that_never_changes_a_switch_simply_holds()
    {
        var manual = new ManualModeSelection("Away", At(0, 14));

        ActiveMode active = Modes.Active(ModeSchedule.Filled("Home"), manual, At(20, 3));

        Assert.Equal(new ActiveMode("Away", ActiveModeReason.ManualHeld), active);
    }

    [Fact]
    public void A_switch_dated_after_now_is_not_in_effect_yet()
    {
        var manual = new ManualModeSelection("Away", At(0, 14));

        Assert.Equal(new ActiveMode("Home", ActiveModeReason.Schedule), Modes.Active(Daily, manual, At(0, 13, 59)));
    }

    [Fact]
    public void Empty_cells_stand_for_the_default_mode()
    {
        ModeSchedule schedule = Schedule((_, hour) => hour < 12 ? string.Empty : "Away");
        var manual = new ManualModeSelection("Party", At(0, 3));

        Assert.Equal(new ActiveMode("Default", ActiveModeReason.Schedule), Modes.Active(schedule, null, At(0, 3)));
        Assert.Equal(new ActiveMode("Party", ActiveModeReason.ManualUntil, At(0, 12)), Modes.Active(schedule, manual, At(0, 3)));
    }

    [Fact]
    public void Broken_input_never_throws_and_falls_back_to_what_is_left()
    {
        var shortSchedule = new ModeSchedule(["Home", "Away"]);
        var noCells = new ModeSchedule(null!);
        var blank = new ManualModeSelection(" ", At(0, 14));
        var noName = new ManualModeSelection(null!, At(0, 14));
        var oddHold = new ManualModeSelection("Away", At(0, 14), (ManualHold)9);

        Assert.Equal(new ActiveMode("Default", ActiveModeReason.Schedule), Modes.Active(shortSchedule, null, At(0, 14)));
        Assert.Equal(new ActiveMode("Default", ActiveModeReason.Schedule), Modes.Active(noCells, null, At(0, 14)));
        Assert.Equal(new ActiveMode("Home", ActiveModeReason.Schedule), Modes.Active(Daily, blank, At(0, 15)));
        Assert.Equal(new ActiveMode("Home", ActiveModeReason.Schedule), Modes.Active(Daily, noName, At(0, 15)));
        Assert.Equal(new ActiveMode("Home", ActiveModeReason.Schedule), Modes.Active(Daily, oddHold, At(0, 15)));
        Assert.Equal(new ActiveMode("Away", ActiveModeReason.ManualHeld), Modes.Active(noCells, new ManualModeSelection("Away", At(0, 14)), DateTime.MaxValue));
        Assert.Null(Record.Exception(() => Modes.Active(Daily, new ManualModeSelection("Away", DateTime.MaxValue), DateTime.MaxValue)));
        Assert.Null(Record.Exception(() => Modes.Active(Daily, new ManualModeSelection("Away", DateTime.MinValue), DateTime.MaxValue)));
    }

    [Fact]
    public void Two_schedules_with_the_same_cells_are_equal()
    {
        Assert.Equal(ModeSchedule.Filled("Home"), ModeSchedule.Filled("Home"));
        Assert.Equal(ModeSchedule.Filled("Home").GetHashCode(), ModeSchedule.Filled("Home").GetHashCode());
        Assert.NotEqual(ModeSchedule.Filled("Home"), ModeSchedule.Filled("Away"));
    }

    [Fact]
    public void No_schedule_and_a_full_week_of_named_modes_are_valid()
    {
        Assert.Empty(SettingsValidator.Validate((ModeSchedule?)null));
        Assert.Empty(SettingsValidator.Validate(Daily));
        Assert.Empty(SettingsValidator.Validate(Daily, ["Home", "Away", "Night"]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(24)]
    [InlineData(167)]
    [InlineData(169)]
    public void A_schedule_that_is_not_a_full_week_is_a_problem(int cells)
    {
        var schedule = new ModeSchedule([.. Enumerable.Repeat("Home", cells)]);

        SettingProblem problem = Assert.Single(SettingsValidator.Validate(schedule));

        Assert.Equal(SettingPaths.ModeSchedule, problem.Path);
    }

    [Fact]
    public void A_schedule_without_cells_with_an_empty_cell_or_with_a_mode_that_does_not_exist_is_a_problem()
    {
        string[] hours = [.. Enumerable.Repeat("Home", ModeSchedule.HoursPerWeek)];
        hours[30] = " ";
        hours[31] = null!;
        hours[40] = "Holiday";

        Assert.Equal(SettingPaths.ModeSchedule, Assert.Single(SettingsValidator.Validate(new ModeSchedule(null!))).Path);
        Assert.Equal(
            [$"{SettingPaths.ModeSchedule}[30]", $"{SettingPaths.ModeSchedule}[31]"],
            SettingsValidator.Validate(new ModeSchedule(hours)).Select(problem => problem.Path));
        Assert.Equal(
            [$"{SettingPaths.ModeSchedule}[30]", $"{SettingPaths.ModeSchedule}[31]", $"{SettingPaths.ModeSchedule}[40]"],
            SettingsValidator.Validate(new ModeSchedule(hours), ["Home"]).Select(problem => problem.Path));
    }

    private static DateTime At(int day, int hour, int minute = 0) => Monday.AddDays(day).AddHours(hour).AddMinutes(minute);

    private static ModeSchedule Schedule(Func<int, int, string> modeAt)
    {
        string[] hours = new string[ModeSchedule.HoursPerWeek];
        for (int day = 0; day < 7; day++)
        {
            for (int hour = 0; hour < ModeSchedule.HoursPerDay; hour++)
            {
                hours[(day * ModeSchedule.HoursPerDay) + hour] = modeAt(day, hour);
            }
        }

        return new ModeSchedule(hours);
    }
}
