using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Autotrack;

namespace Bullseye.Tests.Unit.Autotrack;

/// <summary>
/// 1k Task 12: zoom to keep the target's size (<c>autotrack.zoom</c>, off by default). In the rig, with a camera that zooms: only in the dead zone, into the
/// height band, out fully when the target is lost, and the AI host is told the zoom so its track survives it.
/// </summary>
public class AutotrackZoomTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 15, 10, 0, 0, TimeSpan.Zero);

    /// <summary>A person far away in the middle of the home picture: 0.1 of its height, strolling at a sixth of a walk.</summary>
    private static Walker Small(double vx = 0.02) => new(1, DetectorLabels.Person, 0.48, 0.465, 0.04, 0.1, [new WalkLeg(60, vx, 0)]);

    private static AutotrackTuning Zooming(AutotrackMoveKind mode = AutotrackMoveKind.Steps) => new() { Mode = mode, Zoom = true };

    [Theory]
    [InlineData(AutotrackMoveKind.Steps)]
    [InlineData(AutotrackMoveKind.Continuous)]
    [InlineData(AutotrackMoveKind.Pulses)]
    public void A_small_walker_is_zoomed_into_the_band(AutotrackMoveKind mode)
    {
        RigRun run = new VirtualPtzRig(new RigCamera()).Run(Small(), 20, Zooming(mode));

        Assert.InRange(run.Height, AutotrackFigures.PersonHeightLow, AutotrackFigures.PersonHeightHigh);
        Assert.True(run.Zoom > 0.1, $"zoom {run.Zoom}");
        Assert.True(run.InPictureShare >= 0.95, $"in the picture {run.InPictureShare:P0}");
        Assert.Equal(FollowState.Following, run.Session.State);
    }

    [Fact]
    public void A_large_target_is_zoomed_out_of_into_the_band()
    {
        // Close by, a person 0.7 of the picture tall; the camera starts zoomed in a little, as a person left it.
        var controller = new AutotrackController(Zooming()) { ZoomLevel = 0.3 };
        var sighting = new TargetSighting(1, DetectorLabels.Person, new PictureBox(0.46, 0.3, 0.08, 0.7), 0, 0, T0);

        AutotrackZoom zoom = Assert.IsType<AutotrackZoom>(controller.Next(sighting, T0));

        Assert.True(zoom.Velocity < 0);
        Assert.True(controller.ZoomLevel < 0.3);
    }

    [Theory]
    [InlineData(AutotrackMoveKind.Steps)]
    [InlineData(AutotrackMoveKind.Continuous)]
    public void No_zoom_while_the_target_is_off_centre(AutotrackMoveKind mode)
    {
        // A small person right of the dead zone: the camera turns to it first, and only zooms once it is in the middle.
        var off = new TargetSighting(1, DetectorLabels.Person, new PictureBox(0.78, 0.45, 0.04, 0.1), 0, 0, T0);
        var middle = off with { Box = new PictureBox(0.48, 0.465, 0.04, 0.1) };

        AutotrackCommand? turned = new AutotrackController(Zooming(mode)) { ZoomLevel = 0 }.Next(off, T0);
        AutotrackCommand? zoomed = new AutotrackController(Zooming(mode)) { ZoomLevel = 0 }.Next(middle, T0);

        Assert.NotNull(turned);
        Assert.IsNotType<AutotrackZoom>(turned);
        Assert.True(Assert.IsType<AutotrackZoom>(zoomed).Velocity > 0);

        // At the end of its range the camera cannot bring it into the middle: still no zoom while it is off it.
        var blocked = new AutotrackController(Zooming(mode)) { ZoomLevel = 0, Blocked = new AxisBlocks(Right: true, Left: false, Up: false, Down: false) };
        Assert.Null(blocked.Next(off, T0));
    }

    [Fact]
    public void Lost_zooms_out_before_returning()
    {
        // Zoomed into a small person, who then walks behind something for good: the follow is lost after 5 s and goes back.
        var limits = new FollowLimits(TimeSpan.FromSeconds(5), TimeSpan.Zero);

        RigRun run = new VirtualPtzRig(new RigCamera()).Run(Small(), 25, Zooming(), hidden: (12, 60), limits: limits);

        Assert.Equal(FollowEnd.Lost, run.Session.End);
        Assert.True(run.MostZoom > 0.1, $"most zoom {run.MostZoom}");
        Assert.Contains(run.Commands, sent => sent.Command is AutotrackZoom { Velocity: < 0 } && sent.At > T(run, 12));
        Assert.NotNull(run.ZoomAtEnd);
        Assert.True(run.ZoomAtEnd < 0.02, $"zoom when it ended {run.ZoomAtEnd}");
    }

    [Fact]
    public void The_track_survives_a_zoom_in()
    {
        // Through the service's core: the zoom it sends the AI host adds up to the camera's real growth, so the tracker's shift (1k D4) keeps the track,
        // and the follow never lost its target meanwhile.
        var motions = new List<(AutotrackCommand Command, PtzMotion Motion)>();

        RigRun run = new VirtualPtzRig(new RigCamera()).RunThroughFollow(Small(), 15, Zooming(), motions);

        Assert.Equal(FollowState.Following, run.Session.State);
        Assert.Equal(0, run.Session.Retakes);
        double told = motions.SelectMany(sent => sent.Motion.Segments).Sum(segment => segment.ScalePerS * (segment.ToUnixMs - segment.FromUnixMs) / 1000.0);
        double real = Math.Log(PtzGeometry.Narrowing(run.Zoom));
        Assert.True(real > 0.5, $"real growth {real}");
        Assert.InRange(told, real - 0.15, real + 0.15);
        Assert.Contains(motions, sent => sent.Command is AutotrackZoom && sent.Motion.Segments.Any(segment => segment.ScalePerS > 0 && segment.DxPerS == 0 && segment.DyPerS == 0));
    }

    [Fact]
    public void Zoom_off_sends_no_zoom()
    {
        RigRun run = new VirtualPtzRig(new RigCamera()).Run(Small(), 20, new AutotrackTuning { Mode = AutotrackMoveKind.Steps });

        Assert.DoesNotContain(run.Commands, sent => sent.Command is AutotrackZoom);
        Assert.Equal(0, run.MostZoom);

        // Unknown zoom: the camera does not say how far it is zoomed, so nothing is sent either.
        var unknown = new AutotrackController(Zooming());
        Assert.Null(unknown.Next(new TargetSighting(1, DetectorLabels.Person, new PictureBox(0.48, 0.465, 0.04, 0.1), 0, 0, T0), T0));
        Assert.Null(unknown.Hold(T0 + TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void The_switch_turns_zoom_on_only_on_a_camera_that_zooms_and_says_how_far()
    {
        var zooms = new PtzCapabilities { CanMove = true, CanReportPosition = true, TestedAt = T0, Node = new PtzNodeFacts { ContinuousPanTilt = true, ContinuousZoom = true, Absolute = true, AbsoluteZoomWidth = 1 }, Response = new PtzResponse { ZoomRate = 0.4 } };
        var noZoom = zooms with { Node = zooms.Node! with { ContinuousZoom = false } };
        var silent = zooms with { CanReportPosition = false };
        EffectiveSettings on = BuiltInDefaults.Settings with { AutotrackZoom = true };

        Assert.False(BuiltInDefaults.Settings.AutotrackZoom);
        Assert.False(AutotrackFollow.TuningFor(BuiltInDefaults.Settings, zooms).Zoom);
        AutotrackTuning tuned = AutotrackFollow.TuningFor(on, zooms);
        Assert.True(tuned.Zoom);
        Assert.Equal(0.4, tuned.ZoomRate);
        Assert.False(AutotrackFollow.TuningFor(on, noZoom).Zoom);
        Assert.False(AutotrackFollow.TuningFor(on, silent).Zoom);

        // Short timed turns (pulses) zoom the same way, by continuous zoom; a camera nothing turns does not follow at all.
        Assert.True(AutotrackFollow.TuningFor(on, zooms, PtzStepRoute.Pulses).Zoom);
        Assert.True(AutotrackFollow.PulseTuning(on, zooms).Zoom);
        Assert.False(AutotrackFollow.CanZoom(zooms, PtzStepRoute.None));
    }

    /// <summary><paramref name="seconds"/> into the run: the follow starts on the first box, one latency after the run's start.</summary>
    private static DateTimeOffset T(RigRun run, double seconds) => run.Session.StartedAt + TimeSpan.FromSeconds(seconds);
}
