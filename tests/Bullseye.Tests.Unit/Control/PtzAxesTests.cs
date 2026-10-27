using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Ptz;

namespace Bullseye.Tests.Unit.Control;

/// <summary>The person's axis corrections and the pad's nudge (Task 89).</summary>
public class PtzAxesTests
{
    [Theory]
    [InlineData(false, false, false, 1, 0, 1, 0)]
    [InlineData(false, false, false, 0.25, -0.5, 0.25, -0.5)]
    [InlineData(true, false, false, 1, 0, 0, 1)]
    [InlineData(true, false, false, 0, 1, 1, 0)]
    [InlineData(false, true, false, 1, 0.5, -1, 0.5)]
    [InlineData(false, false, true, 1, 0.5, 1, -0.5)]
    [InlineData(false, true, true, 1, 0.5, -1, -0.5)]
    [InlineData(true, true, false, 1, 0, 0, -1)]
    [InlineData(true, false, true, 1, 0, 0, 1)]
    [InlineData(true, true, true, 0.25, 0.75, -0.75, -0.25)]
    public void Pan_and_tilt_are_swapped_and_inverted_as_the_person_set(bool swap, bool invertPan, bool invertTilt, double pan, double tilt, double sentPan, double sentTilt)
    {
        var axes = new PtzAxes(swap, invertPan, invertTilt);

        (double outPan, double outTilt) = axes.Apply(pan, tilt);

        Assert.Equal(sentPan, outPan);
        Assert.Equal(sentTilt, outTilt);
        Assert.Equal(!swap && !invertPan && !invertTilt, axes.IsNone);
    }

    [Fact]
    public void Inverting_up_and_down_flips_the_up_button_whatever_the_swap()
    {
        // The person's "up goes down" is the Up button, so with the swap it is the pan channel that carries it, the other way.
        (double pan, double tilt) = new PtzAxes(true, false, true).Apply(0, 1);

        Assert.Equal(-1, pan);
        Assert.Equal(0, tilt);
    }

    [Fact]
    public void A_stop_stays_a_stop_whatever_is_set()
    {
        (double pan, double tilt) = new PtzAxes(true, true, true).Apply(0, 0);

        Assert.Equal(0, pan);
        Assert.Equal(0, tilt);
    }

    [Theory]
    [InlineData(true, false, false, false, 1, 0, 0, PtzNudgeKind.Relative)]
    [InlineData(true, true, false, false, 0, 1, 1, PtzNudgeKind.Relative)]
    [InlineData(true, true, true, true, 0, 1, 1, PtzNudgeKind.Timed)]
    [InlineData(true, true, true, true, 1, 0, 0, PtzNudgeKind.Timed)]
    [InlineData(true, true, false, true, 1, 0, 1, PtzNudgeKind.Relative)]
    [InlineData(true, false, true, true, 0, 0, 1, PtzNudgeKind.Timed)]
    [InlineData(false, false, true, true, 1, 0, 0, PtzNudgeKind.Timed)]
    [InlineData(false, true, true, false, 1, 0, 0, PtzNudgeKind.Timed)]
    [InlineData(false, true, false, true, 0, 0, 1, PtzNudgeKind.Timed)]
    [InlineData(false, false, false, true, 1, 0, 0, PtzNudgeKind.Unsupported)]
    [InlineData(false, false, true, false, 0, 0, 1, PtzNudgeKind.Unsupported)]
    [InlineData(true, true, true, true, 0, 0, 0, PtzNudgeKind.Unsupported)]
    public void A_nudge_is_a_timed_continuous_move_where_the_camera_has_one_and_a_relative_step_only_otherwise(bool relativePanTilt, bool relativeZoom, bool continuousPanTilt, bool continuousZoom, double pan, double tilt, double zoom, PtzNudgeKind expected)
    {
        PtzNudgeKind kind = PtzNudge.Choose(relativePanTilt, relativeZoom, continuousPanTilt, continuousZoom, pan, tilt, zoom);

        Assert.Equal(expected, kind);
    }

    [Fact]
    public void A_relative_step_is_a_tenth_of_the_picture_in_the_cameras_field_of_view_space_when_it_has_one()
    {
        var spaces = new PtzRelativeSpaces { FovPan = new PtzSpan(-100, 100), FovTilt = new PtzSpan(-100, 100) };

        PtzCenterPlan plan = PtzGeometry.Nudge(1, -1, 0, spaces, zoomLevel: null)!;

        Assert.True(plan.Fov);
        Assert.Equal(10, plan.Pan, 6);
        Assert.Equal(-10, plan.Tilt, 6);
        Assert.Null(plan.Zoom);
    }

    [Fact]
    public void A_relative_step_is_a_small_share_of_the_range_without_a_field_of_view_space()
    {
        var spaces = new PtzRelativeSpaces { Pan = new PtzSpan(-1, 1), Tilt = new PtzSpan(-1, 1), Zoom = new PtzSpan(-1, 1) };

        PtzCenterPlan plan = PtzGeometry.Nudge(0, 1, 1, spaces, zoomLevel: null)!;

        Assert.False(plan.Fov);
        Assert.Equal(0, plan.Pan, 6);
        Assert.InRange(plan.Tilt, 0.01, 0.1);
        Assert.Equal(0.1, plan.Zoom!.Value, 6);
    }

    [Fact]
    public void A_camera_with_no_relative_move_has_no_step()
    {
        Assert.Null(PtzGeometry.Nudge(1, 0, 0, new PtzRelativeSpaces(), zoomLevel: null));
    }

    [Fact]
    public void The_timing_header_says_where_the_time_went_in_milliseconds()
    {
        var timing = new PtzTiming(TimeSpan.FromMilliseconds(1.25), TimeSpan.FromMilliseconds(0), TimeSpan.FromMilliseconds(212.5));

        string header = PtzApi.ServerTiming(timing);

        Assert.Equal("prepare;dur=1.3, queue;dur=0.0, send;dur=212.5", header);
    }
}
