using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Control;

public class ModesTests
{
    // 12 October 2026 is a Monday. Times are local, in Berlin: +02:00 in summer, +01:00 in winter.
    private static readonly TimeSpan Summer = TimeSpan.FromHours(2);
    private static readonly TimeSpan Winter = TimeSpan.FromHours(1);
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
    public void Without_a_schedule_or_a_switch_the_one_mode_is_Home()
    {
        Assert.Equal(new ActiveMode(Modes.Default, ActiveModeReason.Schedule), Modes.Active(null, null, At(0, 14)));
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

        foreach (DateTimeOffset now in new[] { At(0, 14), At(0, 18), At(0, 22), At(1, 7), At(5, 3), At(30, 12) })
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
    [InlineData(ManualHold.UntilNextScheduledChange, ActiveModeReason.ManualNoScheduledChange)]
    [InlineData(ManualHold.Indefinite, ActiveModeReason.ManualHeld)]
    public void With_no_schedule_a_switch_holds_and_the_reason_says_which_kind(ManualHold hold, ActiveModeReason reason)
    {
        var manual = new ManualModeSelection("Away", At(0, 14), hold);

        Assert.Equal(new ActiveMode("Away", reason), Modes.Active(null, manual, At(0, 14)));
        Assert.Equal(new ActiveMode("Away", reason), Modes.Active(null, manual, At(400, 3)));
    }

    [Fact]
    public void With_a_schedule_that_never_changes_an_until_next_change_switch_holds_and_says_nothing_will_end_it()
    {
        var manual = new ManualModeSelection("Away", At(0, 14));

        ActiveMode active = Modes.Active(ModeSchedule.Filled("Home"), manual, At(20, 3));

        Assert.Equal(new ActiveMode("Away", ActiveModeReason.ManualNoScheduledChange), active);
    }

    [Fact]
    public void Saving_a_schedule_re_evaluates_an_earlier_switch_from_the_time_it_was_made()
    {
        var manual = new ManualModeSelection("Party", At(0, 14));
        Assert.Equal(ActiveModeReason.ManualNoScheduledChange, Modes.Active(null, manual, At(1, 12)).Reason);

        // A schedule saved a day later: its 18:00 change on the day of the switch already ended the hold.
        Assert.Equal(new ActiveMode("Home", ActiveModeReason.Schedule), Modes.Active(Daily, manual, At(1, 12)));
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

        Assert.Equal(new ActiveMode(Modes.Default, ActiveModeReason.Schedule), Modes.Active(schedule, null, At(0, 3)));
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

        Assert.Equal(new ActiveMode(Modes.Default, ActiveModeReason.Schedule), Modes.Active(shortSchedule, null, At(0, 14)));
        Assert.Equal(new ActiveMode(Modes.Default, ActiveModeReason.Schedule), Modes.Active(noCells, null, At(0, 14)));
        Assert.Equal(new ActiveMode("Home", ActiveModeReason.Schedule), Modes.Active(Daily, blank, At(0, 15)));
        Assert.Equal(new ActiveMode("Home", ActiveModeReason.Schedule), Modes.Active(Daily, noName, At(0, 15)));
        Assert.Equal(new ActiveMode("Home", ActiveModeReason.Schedule), Modes.Active(Daily, oddHold, At(0, 15)));
        Assert.Equal(new ActiveMode("Away", ActiveModeReason.ManualNoScheduledChange), Modes.Active(noCells, new ManualModeSelection("Away", At(0, 14)), DateTimeOffset.MaxValue));
        Assert.Null(Record.Exception(() => Modes.Active(Daily, new ManualModeSelection("Away", DateTimeOffset.MaxValue), DateTimeOffset.MaxValue)));
        Assert.Null(Record.Exception(() => Modes.Active(Daily, new ManualModeSelection("Away", DateTimeOffset.MinValue), DateTimeOffset.MaxValue)));
    }

    // Berlin, 25 October 2026: at 03:00 summer time the clock goes back to 02:00 winter time.
    private static DateTimeOffset FallBack(int hour, int minute, TimeSpan offset) => new(2026, 10, 25, hour, minute, 0, offset);

    // Berlin, 29 March 2026: at 02:00 winter time the clock goes forward to 03:00 summer time.
    private static DateTimeOffset SpringForward(int hour, int minute, TimeSpan offset) => new(2026, 3, 29, hour, minute, 0, offset);

    [Fact]
    public void A_switch_made_in_the_first_pass_of_the_repeated_hour_is_still_in_effect_in_the_second_pass()
    {
        var manual = new ManualModeSelection("Party", FallBack(2, 50, Summer));

        Assert.Equal(
            new ActiveMode("Party", ActiveModeReason.ManualUntil, FallBack(7, 0, Winter)),
            Modes.Active(Daily, manual, FallBack(2, 10, Winter)));
        Assert.Equal("Party", Modes.Active(Daily, manual, FallBack(2, 55, Summer)).Mode);
    }

    [Fact]
    public void A_switch_made_in_the_second_pass_is_not_in_effect_in_the_first_pass_whatever_the_wall_clock_says()
    {
        var manual = new ManualModeSelection("Party", FallBack(2, 10, Winter));

        // 02:50 summer time reads later on the wall clock, but it is twenty minutes earlier.
        Assert.Equal(new ActiveMode("Night", ActiveModeReason.Schedule), Modes.Active(Daily, manual, FallBack(2, 50, Summer)));
        Assert.Equal("Party", Modes.Active(Daily, manual, FallBack(2, 10, Winter)).Mode);
    }

    [Fact]
    public void The_repeated_hour_neither_ends_a_hold_nor_brings_one_back()
    {
        // Hour 02 has a mode of its own, so the schedule changes at 02:00 and at 03:00.
        ModeSchedule schedule = Schedule((_, hour) => hour == 2 ? "Two" : "Night");
        var manual = new ManualModeSelection("Party", FallBack(2, 50, Summer));

        // The clock going back to 02:00 is not a scheduled change: the hour is still "Two".
        Assert.Equal(
            new ActiveMode("Party", ActiveModeReason.ManualUntil, FallBack(3, 0, Winter)),
            Modes.Active(schedule, manual, FallBack(2, 10, Winter)));
        Assert.Equal(
            new ActiveMode("Party", ActiveModeReason.ManualUntil, FallBack(3, 0, Winter)),
            Modes.Active(schedule, manual, FallBack(2, 59, Winter)));

        // Once ended it stays ended.
        Assert.Equal(new ActiveMode("Night", ActiveModeReason.Schedule), Modes.Active(schedule, manual, FallBack(3, 0, Winter)));
        Assert.Equal(new ActiveMode("Night", ActiveModeReason.Schedule), Modes.Active(schedule, manual, FallBack(3, 30, Winter)));

        // Without a switch both passes of the hour read the same cell.
        Assert.Equal("Two", Modes.Active(schedule, null, FallBack(2, 30, Summer)).Mode);
        Assert.Equal("Two", Modes.Active(schedule, null, FallBack(2, 30, Winter)).Mode);
    }

    [Fact]
    public void After_the_clock_went_back_a_hold_ends_at_the_change_on_the_new_clock_not_an_hour_early()
    {
        var manual = new ManualModeSelection("Party", FallBack(1, 0, Summer));

        // 06:59 winter time is 07:59 on the old clock; the change is at 07:00 as the clock now reads.
        Assert.Equal(
            new ActiveMode("Party", ActiveModeReason.ManualUntil, FallBack(7, 0, Winter)),
            Modes.Active(Daily, manual, FallBack(6, 59, Winter)));
        Assert.Equal(new ActiveMode("Home", ActiveModeReason.Schedule), Modes.Active(Daily, manual, FallBack(7, 0, Winter)));
    }

    [Fact]
    public void A_scheduled_change_inside_the_skipped_hour_takes_effect_when_the_clock_jumps()
    {
        ModeSchedule schedule = Schedule((_, hour) => hour < 2 ? "Night" : "Home");
        var manual = new ManualModeSelection("Party", SpringForward(1, 30, Winter));

        // 02:00 winter time never shows on the clock; it is the instant the clock reads 03:00 summer time.
        Assert.Equal(
            new ActiveMode("Party", ActiveModeReason.ManualUntil, SpringForward(3, 0, Summer)),
            Modes.Active(schedule, manual, SpringForward(1, 59, Winter)));
        Assert.Equal(new ActiveMode("Home", ActiveModeReason.Schedule), Modes.Active(schedule, manual, SpringForward(3, 0, Summer)));
    }

    [Fact]
    public void A_mode_scheduled_only_for_the_skipped_hour_never_happens_and_ends_nothing()
    {
        ModeSchedule schedule = Schedule((_, hour) => hour == 2 ? "Skipped" : hour < 7 ? "Night" : "Home");
        var manual = new ManualModeSelection("Party", SpringForward(1, 30, Winter));

        Assert.Equal(
            new ActiveMode("Party", ActiveModeReason.ManualUntil, SpringForward(7, 0, Summer)),
            Modes.Active(schedule, manual, SpringForward(3, 0, Summer)));
        Assert.Equal("Party", Modes.Active(schedule, manual, SpringForward(1, 45, Winter)).Mode);
        Assert.Equal(new ActiveMode("Home", ActiveModeReason.Schedule), Modes.Active(schedule, manual, SpringForward(7, 0, Summer)));
    }

    [Fact]
    public void An_indefinite_hold_lasts_across_both_clock_changes()
    {
        var autumn = new ManualModeSelection("Away", FallBack(2, 50, Summer), ManualHold.Indefinite);
        var spring = new ManualModeSelection("Away", SpringForward(1, 30, Winter), ManualHold.Indefinite);
        var held = new ActiveMode("Away", ActiveModeReason.ManualHeld);

        Assert.Equal(held, Modes.Active(Daily, autumn, FallBack(2, 55, Summer)));
        Assert.Equal(held, Modes.Active(Daily, autumn, FallBack(2, 10, Winter)));
        Assert.Equal(held, Modes.Active(Daily, autumn, FallBack(12, 0, Winter)));
        Assert.Equal(held, Modes.Active(Daily, spring, SpringForward(1, 59, Winter)));
        Assert.Equal(held, Modes.Active(Daily, spring, SpringForward(3, 0, Summer)));
        Assert.Equal(held, Modes.Active(Daily, spring, SpringForward(12, 0, Summer)));
    }

    [Fact]
    public void A_time_kept_in_utc_gives_the_same_answer_once_it_is_converted_to_the_local_offset()
    {
        var manual = new ManualModeSelection("Party", At(0, 14));
        var manualKeptInUtc = new ManualModeSelection("Party", At(0, 14).ToUniversalTime().ToOffset(Summer));

        foreach (DateTimeOffset local in new[] { At(0, 13), At(0, 14), At(0, 17, 59), At(0, 18), At(0, 18, 30), At(3, 2) })
        {
            DateTimeOffset converted = local.ToUniversalTime().ToOffset(Summer);

            Assert.Equal(Modes.Active(Daily, manual, local), Modes.Active(Daily, manual, converted));
            Assert.Equal(Modes.Active(Daily, manual, local), Modes.Active(Daily, manualKeptInUtc, converted));
        }
    }

    [Fact]
    public void Times_are_compared_as_instants_but_the_grid_is_read_on_the_offset_the_caller_passes()
    {
        var manual = new ManualModeSelection("Party", At(0, 14).ToUniversalTime());

        // The switch was stored in UTC: it is still found to be in effect, because instants are compared.
        Assert.Equal("Party", Modes.Active(Daily, manual, At(0, 14, 30)).Mode);

        // But a "now" left in UTC reads the wrong hour of the grid: 18:30 local is 16:30 UTC.
        Assert.Equal("Away", Modes.Active(Daily, null, At(0, 18, 30)).Mode);
        Assert.Equal("Home", Modes.Active(Daily, null, At(0, 18, 30).ToUniversalTime()).Mode);
    }

    [Fact]
    public void No_manual_switch_and_a_switch_to_a_mode_that_exists_are_valid()
    {
        Assert.Empty(SettingsValidator.Validate((ManualModeSelection?)null));
        Assert.Empty(SettingsValidator.Validate(new ManualModeSelection("Away", At(0, 14))));
        Assert.Empty(SettingsValidator.Validate(new ManualModeSelection("Away", At(0, 14), ManualHold.Indefinite), ["Home", "Away"]));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(" Away")]
    [InlineData("Away ")]
    [InlineData(null)]
    public void A_manual_switch_to_a_name_that_is_not_canonical_is_a_problem(string? mode)
    {
        SettingProblem problem = Assert.Single(SettingsValidator.Validate(new ManualModeSelection(mode!, At(0, 14)), ["Home", "Away"]));

        Assert.Equal($"{SettingPaths.ManualMode}.mode", problem.Path);
    }

    [Theory]
    [InlineData("Holiday")]
    [InlineData("away")]
    public void A_manual_switch_to_a_mode_that_does_not_exist_is_a_problem(string mode)
    {
        SettingProblem problem = Assert.Single(SettingsValidator.Validate(new ManualModeSelection(mode, At(0, 14)), ["Home", "Away"]));

        Assert.Equal($"{SettingPaths.ManualMode}.mode", problem.Path);
        Assert.Empty(SettingsValidator.Validate(new ManualModeSelection(mode, At(0, 14))));
    }

    [Fact]
    public void A_manual_switch_with_an_unknown_hold_is_a_problem()
    {
        SettingProblem problem = Assert.Single(SettingsValidator.Validate(new ManualModeSelection("Away", At(0, 14), (ManualHold)9)));

        Assert.Equal($"{SettingPaths.ManualMode}.hold", problem.Path);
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

    private static DateTimeOffset At(int day, int hour, int minute = 0) =>
        new(Monday.AddDays(day).AddHours(hour).AddMinutes(minute), Summer);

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
