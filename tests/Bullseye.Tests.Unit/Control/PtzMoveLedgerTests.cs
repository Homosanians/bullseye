using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Control;

public class PtzMoveLedgerTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 22, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Relative_moves_in_one_space_go_back_as_one_summed_inverse()
    {
        var ledger = new PtzMoveLedger();
        ledger.Relative(Start, 0.1, 0.05, null, fov: false);
        ledger.Relative(Start.AddSeconds(1), 0.2, -0.02, null, fov: false);
        ledger.Relative(Start.AddSeconds(2), -0.05, 0.01, null, fov: false);

        PtzUndoMove back = Assert.Single(ledger.Undo(Start.AddSeconds(3))!);

        Assert.Equal(PtzUndoKind.Relative, back.Kind);
        Assert.Equal(-0.25, back.Pan, 9);
        Assert.Equal(-0.04, back.Tilt, 9);
        Assert.Null(back.Zoom);
        Assert.False(ledger.AtHome);
    }

    [Fact]
    public void Field_of_view_moves_across_a_zoom_change_go_back_one_by_one_in_reverse()
    {
        var ledger = new PtzMoveLedger();
        ledger.Relative(Start, 0.3, 0, null, fov: true);
        ledger.Relative(Start.AddSeconds(1), 0, 0, 0.2, fov: true);
        ledger.Relative(Start.AddSeconds(2), -0.1, 0.1, null, fov: true);

        IReadOnlyList<PtzUndoMove> back = ledger.Undo(Start.AddSeconds(3))!;

        Assert.Equal(3, back.Count);
        Assert.Equal((0.1, -0.1), (back[0].Pan, back[0].Tilt));
        Assert.Equal(-0.2, back[1].Zoom);
        Assert.Equal(-0.3, back[2].Pan);
        Assert.All(back, move => Assert.True(move.Fov));
    }

    [Fact]
    public void A_sum_beyond_one_step_goes_as_equal_steps()
    {
        var ledger = new PtzMoveLedger();
        for (int i = 0; i < 6; i++)
        {
            ledger.Relative(Start.AddSeconds(i), 0.3, 0, null, fov: false);
        }

        IReadOnlyList<PtzUndoMove> back = ledger.Undo(Start.AddSeconds(10))!;

        Assert.Equal(2, back.Count);
        Assert.All(back, move => Assert.Equal(-0.9, move.Pan, 9));
    }

    [Fact]
    public void Continuous_moves_are_summed_by_speed_times_time()
    {
        var ledger = new PtzMoveLedger();
        TimeSpan holds = TimeSpan.FromSeconds(5);

        // A held joystick refreshed every two seconds is one move; then a slower one, ended by a stop.
        ledger.Continuous(Start, 0.5, 0, 0, holds);
        ledger.Continuous(Start.AddSeconds(2), 0.5, 0, 0, holds);
        ledger.Continuous(Start.AddSeconds(4), 0.25, 0.25, 0, holds);
        ledger.Stopped(Start.AddSeconds(6));

        PtzUndoMove back = Assert.Single(ledger.Undo(Start.AddSeconds(7))!);

        // Pan: 0.5 × 4 s + 0.25 × 2 s = 2.5; tilt: 0.25 × 2 s = 0.5. Back at the fastest speed, 0.5: 5 s.
        Assert.Equal(PtzUndoKind.Continuous, back.Kind);
        Assert.Equal(5, back.Length.TotalSeconds, 9);
        Assert.Equal(-0.5, back.Pan, 9);
        Assert.Equal(-0.1, back.Tilt, 9);
        Assert.Equal(-2.5, back.Pan * back.Length.TotalSeconds, 9);
    }

    [Fact]
    public void A_continuous_move_with_no_stop_ends_at_the_cameras_own_timeout()
    {
        var ledger = new PtzMoveLedger();
        ledger.Continuous(Start, 0.4, 0, 0, TimeSpan.FromSeconds(1));

        Assert.True(ledger.Moving(Start.AddSeconds(0.5)));
        Assert.False(ledger.Moving(Start.AddSeconds(2)));
        PtzUndoMove back = Assert.Single(ledger.Undo(Start.AddSeconds(30))!);

        Assert.Equal(1, back.Length.TotalSeconds, 9);
        Assert.Equal(-0.4, back.Pan, 9);
    }

    [Fact]
    public void Kinds_go_back_last_first()
    {
        var ledger = new PtzMoveLedger();
        ledger.Relative(Start, 0.2, 0, null, fov: false);
        ledger.Continuous(Start.AddSeconds(1), 0, 0.5, 0, TimeSpan.FromSeconds(5));
        ledger.Stopped(Start.AddSeconds(2));

        IReadOnlyList<PtzUndoMove> back = ledger.Undo(Start.AddSeconds(3))!;

        Assert.Equal([PtzUndoKind.Continuous, PtzUndoKind.Relative], back.Select(move => move.Kind));
        Assert.Equal(-0.5, back[0].Tilt, 9);
        Assert.Equal(-0.2, back[1].Pan, 9);
    }

    [Fact]
    public void A_move_that_cannot_be_undone_leaves_the_position_unknown_until_reset()
    {
        var ledger = new PtzMoveLedger();
        ledger.Relative(Start, 0.2, 0, null, fov: false);
        ledger.Break("a preset");
        ledger.Relative(Start.AddSeconds(1), 0.1, 0, null, fov: false);

        Assert.True(ledger.Broken);
        Assert.Null(ledger.Undo(Start.AddSeconds(2)));

        ledger.Reset();

        Assert.True(ledger.AtHome);
        Assert.Empty(ledger.Undo(Start.AddSeconds(3))!);
    }

    [Fact]
    public void A_camera_that_moves_one_axis_at_a_time_gets_one_step_per_axis()
    {
        var step = new PtzUndoMove(PtzUndoKind.Relative, -0.2, 0.1, null, false, TimeSpan.Zero);

        IReadOnlyList<PtzUndoMove> split = step.PerAxis();

        Assert.Equal([(-0.2, 0.0), (0.0, 0.1)], split.Select(move => (move.Pan, move.Tilt)));
    }

    [Fact]
    public void Only_a_tested_camera_with_no_position_and_no_working_home_undoes_moves()
    {
        var tested = new PtzCapabilities { CanMove = true, TestedAt = Start };

        Assert.True(tested.UndoesMoves);
        Assert.False((tested with { HomeWorks = true }).UndoesMoves);
        Assert.False((tested with { CanReportPosition = true }).UndoesMoves);
        Assert.False(PtzCapabilities.Untested.UndoesMoves);
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, true, true)]
    public void Autotracks_default_follows_the_global_switch_only_where_the_camera_can_find_its_way_home(bool globalOn, bool reportsPosition, bool homeWorks, bool on)
    {
        var caps = new PtzCapabilities { CanMove = true, TestedAt = Start, CanReportPosition = reportsPosition, HomeWorks = homeWorks };
        ResolvedSettings resolved = SettingsResolver.Resolve(BuiltInDefaults.Settings, new SettingsLayer { AutotrackEnabled = globalOn });

        Assert.Equal(on, AutotrackDefault.Enabled(resolved, caps));
    }

    [Fact]
    public void Experimental_autotrack_is_off_with_the_global_switch_on_and_on_when_the_camera_switches_it_on()
    {
        var steps = new PtzCapabilities { CanMove = true, TestedAt = Start };
        var global = new SettingsLayer { AutotrackEnabled = true };

        Assert.True(steps.AutotrackExperimental);
        Assert.False(AutotrackDefault.Enabled(SettingsResolver.Resolve(BuiltInDefaults.Settings, global), steps));
        Assert.True(AutotrackDefault.Enabled(SettingsResolver.Resolve(BuiltInDefaults.Settings, global, new SettingsLayer { AutotrackEnabled = true }), steps));
        Assert.False(AutotrackDefault.Enabled(SettingsResolver.Resolve(BuiltInDefaults.Settings, global, new SettingsLayer { AutotrackEnabled = false }), steps));
    }

    [Fact]
    public void Continuous_moves_go_back_at_the_speeds_the_camera_was_measured_to_make_not_in_proportion_to_velocity()
    {
        // Measured: a quarter of the range makes 1 unit a second, half makes 4, all of it 8.
        var pan = new PtzAxisSpeeds([new(0.25, 1), new(0.5, 4), new(1, 8)], -1, 1);
        var ledger = new PtzMoveLedger();
        ledger.Continuous(Start, 0.5, 0, 0, TimeSpan.FromSeconds(10));
        ledger.Continuous(Start.AddSeconds(2), 0.25, 0, 0, TimeSpan.FromSeconds(10));
        ledger.Stopped(Start.AddSeconds(6));

        PtzUndoMove measured = Assert.Single(ledger.Undo(Start.AddSeconds(7), speeds: new PtzUndoSpeeds(pan, null, null))!);

        // 4 x 2 s + 1 x 4 s = 12 units; back at the fastest velocity sent, half the range, 4 units a second: 3 s.
        Assert.Equal(3, measured.Length.TotalSeconds, 9);
        Assert.Equal(-0.5, measured.Pan, 9);
        Assert.Equal(-12, PtzAxisSpeeds.RateOf(pan, measured.Pan) * measured.Length.TotalSeconds, 9);
    }

    [Fact]
    public void A_speed_between_the_measured_ones_is_read_along_the_line_and_back()
    {
        var pan = new PtzAxisSpeeds([new(0.25, 1), new(0.5, 4)], -2, 2);

        Assert.Equal(2.5, PtzAxisSpeeds.RateOf(pan, 0.75), 9);
        Assert.Equal(-0.75, PtzAxisSpeeds.VelocityOf(pan, -2.5), 9);
        Assert.Equal(0.3, PtzAxisSpeeds.RateOf(null, 0.3));
    }
}
