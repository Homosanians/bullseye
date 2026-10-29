using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Control;

/// <summary>PTZ round 2: the move modes of click to move, the pulse and the absolute step, and the holder of a lease being the person and the tab.</summary>
public class PtzMoveModeTests
{
    private static readonly PtzStepSpaces Everything = new(Fov: true, Relative: true, Continuous: true, Absolute: true);

    [Theory]
    [InlineData(PtzMoveMode.Auto, PtzStepKind.Fov)]
    [InlineData(PtzMoveMode.Generic, PtzStepKind.Pulse)]
    [InlineData(PtzMoveMode.Fov, PtzStepKind.Fov)]
    [InlineData(PtzMoveMode.Absolute, PtzStepKind.Absolute)]
    public void A_camera_that_has_every_space_moves_in_the_mode_asked(PtzMoveMode mode, PtzStepKind expected) =>
        Assert.Equal(expected, PtzStepChoice.Choose(mode, Everything));

    [Fact]
    public void Auto_falls_back_from_the_fov_space_to_a_relative_move_to_a_pulse_to_an_absolute_move()
    {
        Assert.Equal(PtzStepKind.Relative, PtzStepChoice.Choose(PtzMoveMode.Auto, Everything with { Fov = false }));
        Assert.Equal(PtzStepKind.Pulse, PtzStepChoice.Choose(PtzMoveMode.Auto, Everything with { Fov = false, Relative = false }));
        Assert.Equal(PtzStepKind.Absolute, PtzStepChoice.Choose(PtzMoveMode.Auto, new PtzStepSpaces(false, false, false, true)));
        Assert.Equal(PtzStepKind.Unsupported, PtzStepChoice.Choose(PtzMoveMode.Auto, default));
    }

    [Fact]
    public void Auto_takes_the_absolute_move_first_on_a_calibrated_camera_that_has_one()
    {
        Assert.Equal(PtzStepKind.Absolute, PtzStepChoice.Choose(PtzMoveMode.Auto, Everything with { Calibrated = true }));
        Assert.Equal(PtzStepKind.Absolute, PtzStepChoice.Choose(PtzMoveMode.Auto, Everything with { Fov = false, Calibrated = true }));
    }

    [Fact]
    public void Auto_keeps_the_old_order_on_a_camera_that_is_not_calibrated_or_has_no_absolute_move()
    {
        // Half calibrated (one share measured) is not calibrated: the service sets the flag only for both.
        Assert.Equal(PtzStepKind.Fov, PtzStepChoice.Choose(PtzMoveMode.Auto, Everything));
        Assert.Equal(PtzStepKind.Relative, PtzStepChoice.Choose(PtzMoveMode.Auto, Everything with { Fov = false }));
        Assert.Equal(PtzStepKind.Fov, PtzStepChoice.Choose(PtzMoveMode.Auto, Everything with { Absolute = false, Calibrated = true }));
        Assert.Equal(PtzStepKind.Relative, PtzStepChoice.Choose(PtzMoveMode.Auto, Everything with { Fov = false, Absolute = false, Calibrated = true }));
    }

    [Theory]
    [InlineData(PtzMoveMode.Generic, PtzStepKind.Pulse)]
    [InlineData(PtzMoveMode.Fov, PtzStepKind.Fov)]
    [InlineData(PtzMoveMode.Absolute, PtzStepKind.Absolute)]
    public void A_calibrated_camera_still_moves_in_the_mode_chosen_for_it_and_offers_the_same_modes(PtzMoveMode mode, PtzStepKind expected)
    {
        Assert.Equal(expected, PtzStepChoice.Choose(mode, Everything with { Calibrated = true }));
        Assert.Equal(Everything.Modes, (Everything with { Calibrated = true }).Modes);
    }

    [Fact]
    public void A_mode_the_camera_does_not_have_is_unsupported_and_not_another_mode()
    {
        Assert.Equal(PtzStepKind.Unsupported, PtzStepChoice.Choose(PtzMoveMode.Fov, Everything with { Fov = false }));
        Assert.Equal(PtzStepKind.Unsupported, PtzStepChoice.Choose(PtzMoveMode.Absolute, Everything with { Absolute = false }));
        Assert.Equal(PtzStepKind.Unsupported, PtzStepChoice.Choose(PtzMoveMode.Generic, Everything with { Continuous = false }));
    }

    [Fact]
    public void The_supported_modes_are_named_as_the_setting_names_them()
    {
        Assert.Equal(["generic", "fov", "absolute"], Everything.Modes);
        Assert.Equal(["generic"], new PtzStepSpaces(false, true, true, false).Modes);
    }

    [Fact]
    public void A_click_in_the_fov_space_is_a_share_of_the_range_whatever_its_size()
    {
        var hundred = new PtzRelativeSpaces { FovPan = new PtzSpan(-100, 100), FovTilt = new PtzSpan(-100, 100) };
        var one = new PtzRelativeSpaces { FovPan = new PtzSpan(-1, 1), FovTilt = new PtzSpan(-1, 1) };

        PtzCenterPlan wide = PtzGeometry.Center(1, 0, null, hundred, null)!;
        PtzCenterPlan small = PtzGeometry.Center(1, 0, null, one, null)!;

        Assert.Equal((50, 50), (wide.Pan, wide.Tilt));
        Assert.Equal((0.5, 0.5), (small.Pan, small.Tilt));
    }

    [Fact]
    public void A_pulse_points_at_the_click_and_lasts_longer_the_further_it_is()
    {
        PtzPulse near = PtzGeometry.Pulse(0.6, 0.5)!.Value;
        PtzPulse far = PtzGeometry.Pulse(0, 0)!.Value;

        Assert.Equal(PtzGeometry.PulseSpeed, near.Pan, 6);
        Assert.Equal(0, near.Tilt, 6);
        Assert.True(far.Pan < 0 && far.Tilt > 0);
        Assert.True(far.Length > near.Length);
        Assert.Equal(TimeSpan.FromMilliseconds(PtzGeometry.PulseLongestMilliseconds), far.Length);
        Assert.True(near.Length >= TimeSpan.FromMilliseconds(PtzNudge.TimedMilliseconds));
        Assert.Null(PtzGeometry.Pulse(0.5, 0.5));
        Assert.Null(PtzGeometry.Pulse(2, 0.5));
    }

    [Fact]
    public void An_absolute_step_adds_the_calibrated_offset_to_where_the_camera_points_and_stays_in_range()
    {
        var range = new PtzSpan(-1, 1);

        PtzPoint right = PtzGeometry.Absolute(1, 0.5, new PtzPoint(0, 0, 0), range, range, 0)!.Value;
        PtzPoint edge = PtzGeometry.Absolute(1, 0.5, new PtzPoint(0.95, 0, 0), range, range, 0)!.Value;

        Assert.Equal(0.25, right.Pan!.Value, 6);
        Assert.Equal(0, right.Tilt!.Value, 6);
        Assert.Equal(1, edge.Pan!.Value, 6);
        Assert.Null(PtzGeometry.Absolute(1, 0.5, new PtzPoint(null, null, 0), range, range, 0));
    }

    [Fact]
    public void Two_tabs_of_one_person_are_two_holders_of_one_owner_and_a_sign_out_finds_both()
    {
        var leases = new PtzLeases(TimeProvider.System);
        PtzHolder first = PtzHolder.Session("ann", "tab-a");
        PtzHolder second = PtzHolder.Session("ann", "tab-b");
        leases.TryAcquire("gate", first, PtzLeases.ManualPriority, PtzLeases.ManualTimeToLive);
        leases.TryAcquire("yard", second, PtzLeases.ManualPriority, PtzLeases.ManualTimeToLive);

        Assert.NotEqual(first, second);
        Assert.True(first.SameOwner(second));
        Assert.False(first.SameOwner(PtzHolder.Session("bob", "tab-a")));
        Assert.Equal(["gate", "yard"], leases.HeldByOwner(PtzHolderKind.Session, "ann").Select(item => item.Camera).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void A_manual_lease_is_short_but_outlasts_the_longest_script()
    {
        Assert.True(PtzLeases.ManualTimeToLive <= TimeSpan.FromSeconds(15));
        Assert.True(PtzLeases.ManualTimeToLive > new Bullseye.Control.Host.Ptz.PtzOptions().ScriptLimit);
    }
}
