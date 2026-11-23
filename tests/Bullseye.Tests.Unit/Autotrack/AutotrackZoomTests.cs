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

    private static AutotrackTuning Zooming(AutotrackMoveKind mode = AutotrackMoveKind.Steps) => new() { Mode = mode, Zoom = true, Narrowing = RigCurve };

    /// <summary>
    /// The rig camera's zoom curve (<see cref="PtzGeometry.Narrowing"/>) as its response measurement would find it: the speeds at zoom are scaled only by a
    /// measured curve, never by the guess (2026-11-16).
    /// </summary>
    internal static readonly NarrowingCurve RigCurve = NarrowingCurve.Of([new(0, 1), new(1, 1 + PtzGeometry.ZoomGain)])!;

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

    [Theory]
    [InlineData(2.0)]
    [InlineData(0.5)]
    public void A_camera_that_zooms_at_another_speed_than_assumed_settles_without_swinging(double times)
    {
        // The zoom speed assumed is 0.25 of the range a second; this camera zooms at twice or half that. Its read-backs correct the speed, and no zoom goes
        // back the other way within the hold: the size settles in the band, at most one turn of direction.
        var camera = new RigCamera { ZoomRate = AutotrackFigures.ZoomRate * times };

        // A person 0.2 of the picture tall, just under the band: the zoom that is meant to bring it to the band's middle overshoots it at twice the speed.
        var near = new Walker(1, DetectorLabels.Person, 0.48, 0.43, 0.04, 0.2, [new WalkLeg(60, 0, 0)]);

        RigRun run = new VirtualPtzRig(camera).Run(near, 40, Zooming());

        int[] directions = [.. run.Commands.Select(sent => sent.Command).OfType<AutotrackZoom>().Select(zoom => Math.Sign(zoom.Velocity))];
        int turns = directions.Zip(directions.Skip(1)).Count(pair => pair.First != pair.Second);
        Assert.InRange(run.Height, AutotrackFigures.PersonHeightLow, AutotrackFigures.PersonHeightHigh);
        Assert.True(turns <= 1, $"directions {string.Join(" ", directions)}");
        Assert.Empty(run.Commands.Where(sent => sent.At > T(run, 25)).Select(sent => sent.Command).OfType<AutotrackZoom>());
    }

    [Fact]
    public void The_zoom_speed_is_corrected_from_what_the_read_back_showed()
    {
        var controller = new AutotrackController(Zooming());
        controller.ReadZoom(0, settled: false);
        AutotrackZoom zoom = Assert.IsType<AutotrackZoom>(controller.Next(new TargetSighting(1, DetectorLabels.Person, new PictureBox(0.48, 0.465, 0.04, 0.1), 0, 0, T0), T0));

        // The camera went twice as far as expected in the zoom's time.
        double expected = AutotrackFigures.ZoomRate * zoom.Length.TotalSeconds;
        controller.ReadZoom(2 * expected, settled: true);

        Assert.Equal(2 * AutotrackFigures.ZoomRate, controller.ZoomRate, 6);
        Assert.Equal(2 * expected, controller.ZoomLevel!.Value, 6);

        // A read that says nothing of the zoom keeps what is known.
        controller.ReadZoom(null, settled: true);
        Assert.Equal(2 * expected, controller.ZoomLevel!.Value, 6);
    }

    [Fact]
    public void A_zoom_read_that_does_not_follow_the_zoom_stops_the_zooming_and_scales_no_speed()
    {
        var sighting = new TargetSighting(1, DetectorLabels.Person, new PictureBox(0.48, 0.465, 0.04, 0.1), 0, 0, T0);
        var controller = new AutotrackController(Zooming());
        controller.ReadZoom(0.3, settled: false);
        AutotrackZoom zoom = Assert.IsType<AutotrackZoom>(controller.Next(sighting, T0));

        // After the zoom the read still says 0.3: it does not follow the zoom, so it is not counted on.
        DateTimeOffset later = T0 + AutotrackFigures.CommandDelay + zoom.Length + TimeSpan.FromSeconds(5);
        controller.ReadZoom(0.3, settled: true);

        Assert.Null(controller.Next(sighting with { At = later }, later));

        // A lost target is zoomed out of over the whole range, with no growth planned for the AI host, since the read was never seen to change.
        AutotrackZoom outward = Assert.IsType<AutotrackZoom>(controller.Hold(later + TimeSpan.FromSeconds(1)));
        Assert.True(outward.Velocity < 0);
        Assert.Equal(AutotrackFigures.ZoomOutLongest, outward.Length);
        Assert.DoesNotContain(controller.OwnMotion, stretch => stretch.From > later && stretch.Scale != 0);
    }

    [Fact]
    public void No_zoom_before_the_move_under_way_is_over()
    {
        // Continuous mode: one move toward the target, which then stands in the middle. No zoom goes while the move runs, none on a sighting taken before it
        // was over, and the first once the still frames show where the target is (2026-11-23: before, a stop and the command delay).
        var tuning = Zooming(AutotrackMoveKind.Continuous);
        var controller = new AutotrackController(tuning);
        controller.ReadZoom(0, settled: false);
        var walking = new TargetSighting(1, DetectorLabels.Person, new PictureBox(0.78, 0.465, 0.04, 0.1), 0.1, 0, T0);
        AutotrackVelocity move = Assert.IsType<AutotrackVelocity>(controller.Next(walking, T0));
        DateTimeOffset end = T0 + tuning.CommandDelay + move.Timeout;
        var standing = walking with { Box = new PictureBox(0.48, 0.465, 0.04, 0.1), Vx = 0 };

        Assert.Null(controller.Next(standing with { At = T0 + TimeSpan.FromMilliseconds(400) }, T0 + TimeSpan.FromMilliseconds(400)));
        Assert.Null(controller.Next(standing with { At = end - TimeSpan.FromMilliseconds(100) }, end + TimeSpan.FromMilliseconds(100)));
        AutotrackCommand? first = null;
        for (int i = 1; first is null && i < 20; i++)
        {
            DateTimeOffset at = end + TimeSpan.FromMilliseconds(200 * i);
            first = controller.Next(standing with { At = at }, at);
        }

        Assert.IsType<AutotrackZoom>(first);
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

    /// <summary>A person right of the dead zone, for the speeds a continuous move plans.</summary>
    private static readonly TargetSighting Right = new(1, DetectorLabels.Person, new PictureBox(0.78, 0.45, 0.04, 0.1), 0, 0, T0);

    /// <summary>The pan speed a follow with zoom off sends for <see cref="Right"/> after the given zoom reads (a pulse: how long it turns).</summary>
    private static double PanAfter(bool trusted, AutotrackMoveKind mode = AutotrackMoveKind.Continuous, params double?[] reads)
    {
        var controller = new AutotrackController(new AutotrackTuning { Mode = mode, ZoomReadTrusted = trusted, Narrowing = RigCurve });
        foreach (double? read in reads)
        {
            controller.ReadZoom(read, settled: false);
        }

        return controller.Next(Right, T0) switch
        {
            AutotrackVelocity velocity => velocity.Pan,
            AutotrackPulse pulse => pulse.Plan.Length.TotalSeconds,
            var other => throw new InvalidOperationException($"no move: {other}"),
        };
    }

    [Theory]
    [InlineData(AutotrackMoveKind.Continuous)]
    [InlineData(AutotrackMoveKind.Pulses)]
    public void Zoom_off_a_trusted_read_scales_the_speeds_planned(AutotrackMoveKind mode)
    {
        // Parked at 0.3 of its zoom, the camera turns the picture about 3 times faster: a slower speed (or a shorter pulse) is sent for the same offset.
        double wide = PanAfter(trusted: false, mode);
        double zoomed = PanAfter(trusted: true, mode, 0.3);

        Assert.True(zoomed > 0 && zoomed < wide, $"zoomed {zoomed}, wide {wide}");
    }

    [Fact]
    public void Zoom_off_an_untrusted_read_that_never_moves_leaves_the_speeds_as_they_were()
    {
        // No measured zoom and a read that stays at the same figure: maybe a camera that reports a fixed figure, so the speeds stay the widest's.
        Assert.Equal(PanAfter(trusted: false), PanAfter(trusted: false, AutotrackMoveKind.Continuous, 0.3, 0.3, 0.3));
    }

    [Fact]
    public void Zoom_off_a_read_seen_to_move_during_the_follow_is_trusted()
    {
        Assert.True(PanAfter(trusted: false, AutotrackMoveKind.Continuous, 0.1, 0.3) < PanAfter(trusted: false));
    }

    [Fact]
    public void A_trusted_camera_at_its_widest_or_without_a_zoom_read_moves_as_before()
    {
        double before = PanAfter(trusted: false);

        Assert.Equal(before, PanAfter(trusted: true, AutotrackMoveKind.Continuous, 0.0));
        Assert.Equal(before, PanAfter(trusted: true, AutotrackMoveKind.Continuous, [null]));
    }

    [Fact]
    public void The_zoom_read_is_trusted_only_on_a_camera_with_a_zoom_whose_measurement_saw_it_move()
    {
        var measured = new PtzCapabilities { CanMove = true, CanReportPosition = true, TestedAt = T0, Node = new PtzNodeFacts { ContinuousPanTilt = true, ContinuousZoom = true, Absolute = true, AbsoluteZoomWidth = 1 }, Response = new PtzResponse { ZoomRate = 0.4 } };
        var unmeasured = measured with { Response = new PtzResponse() };
        var noZoom = measured with { Node = measured.Node! with { ContinuousZoom = false, AbsoluteZoomWidth = null } };

        // Whatever autotrack.zoom is: the speeds follow the zoom with it off too.
        Assert.True(AutotrackFollow.TuningFor(BuiltInDefaults.Settings, measured).ZoomReadTrusted);
        Assert.True(AutotrackFollow.PulseTuning(BuiltInDefaults.Settings, measured).ZoomReadTrusted);
        Assert.False(AutotrackFollow.TuningFor(BuiltInDefaults.Settings, unmeasured).ZoomReadTrusted);
        Assert.False(AutotrackFollow.TuningFor(BuiltInDefaults.Settings, noZoom).ZoomReadTrusted);
        Assert.False(AutotrackFollow.TuningFor(BuiltInDefaults.Settings, null).ZoomReadTrusted);
    }

    /// <summary>A 3× optical camera's curve and a 30× one's, as their response measurement would find them.</summary>
    private static readonly NarrowingCurve ThreeTimes = NarrowingCurve.Of([new(0, 1), new(0.5, 2), new(1, 3)])!;

    private static readonly NarrowingCurve ThirtyTimes = NarrowingCurve.Of([new(0, 1), new(0.5, 15.5), new(1, 30)])!;

    /// <summary>What a follow with zoom off and a trusted read of <paramref name="read"/> sends for <see cref="Right"/> by <paramref name="curve"/>, as <see cref="PanAfter"/> says it.</summary>
    private static double PanAt(AutotrackMoveKind mode, double read, NarrowingCurve curve)
    {
        var controller = new AutotrackController(new AutotrackTuning { Mode = mode, ZoomReadTrusted = true, Narrowing = curve });
        controller.ReadZoom(read, settled: false);
        return controller.Next(Right, T0) switch
        {
            AutotrackVelocity velocity => velocity.Pan,
            AutotrackPulse pulse => pulse.Plan.Length.TotalSeconds,
            var other => throw new InvalidOperationException($"no move: {other}"),
        };
    }

    [Theory]
    [InlineData(AutotrackMoveKind.Continuous)]
    [InlineData(AutotrackMoveKind.Pulses)]
    public void The_speeds_at_zoom_follow_the_measured_curve_and_are_not_scaled_without_one(AutotrackMoveKind mode)
    {
        // At 0.5 of its zoom a 3× camera's picture is 2 times narrower: the speeds planned are those of a 1 + 7 x level curve where it says 2 (at 1/7). At 0.1
        // a 30× camera's is 3.9 times narrower, as that curve's at 2.9/7. With no measured curve the guess scales nothing: the widest zoom's speeds.
        Assert.Equal(PanAfter(trusted: true, mode, 1.0 / 7), PanAt(mode, 0.5, ThreeTimes), 9);
        Assert.Equal(PanAfter(trusted: true, mode, 2.9 / 7), PanAt(mode, 0.1, ThirtyTimes), 9);
        Assert.Equal(PanAfter(trusted: false, mode), PanAt(mode, 0.5, NarrowingCurve.Guess), 9);
    }

    [Fact]
    public void A_zoom_is_sized_by_the_measured_curve()
    {
        // A small person in the middle: the zoom in that doubles their height is far shorter on a 30× camera than the guess, far longer on a 3× one.
        var middle = new TargetSighting(1, DetectorLabels.Person, new PictureBox(0.48, 0.45, 0.04, 0.1), 0, 0, T0);
        TimeSpan Zoom(NarrowingCurve curve) =>
            Assert.IsType<AutotrackZoom>(new AutotrackController(new AutotrackTuning { Zoom = true, Narrowing = curve }) { ZoomLevel = 0 }.Next(middle, T0)).Length;

        TimeSpan guessed = Zoom(NarrowingCurve.Guess);

        Assert.True(Zoom(ThirtyTimes) < guessed, $"30x {Zoom(ThirtyTimes)}, guess {guessed}");
        Assert.True(Zoom(ThreeTimes) > guessed, $"3x {Zoom(ThreeTimes)}, guess {guessed}");
    }

    [Theory]
    [InlineData(0.8)]
    [InlineData(0.6)]
    [InlineData(1.0)]
    public void A_curve_measured_part_of_the_way_never_zooms_out_to_make_a_small_target_bigger(double level)
    {
        // Measured only to half the zoom; the camera is past it, and the person is too small: zoom in, or nothing, never out.
        NarrowingCurve partial = NarrowingCurve.Of([new(0, 1), new(0.25, 1.5), new(0.5, 2)])!;
        var middle = new TargetSighting(1, DetectorLabels.Person, new PictureBox(0.48, 0.45, 0.04, 0.1), 0, 0, T0);
        var controller = new AutotrackController(new AutotrackTuning { Zoom = true, Narrowing = partial }) { ZoomLevel = level };

        AutotrackCommand? command = controller.Next(middle, T0);

        Assert.False(command is AutotrackZoom { Velocity: < 0 }, $"zoomed out from {level}");
        Assert.True(controller.ZoomLevel >= level, $"zoom planned to {controller.ZoomLevel} from {level}");
    }

    [Fact]
    public void A_large_target_on_a_curve_measured_part_of_the_way_never_zooms_in()
    {
        NarrowingCurve partial = NarrowingCurve.Of([new(0, 1), new(0.25, 1.5), new(0.5, 2)])!;
        var close = new TargetSighting(1, DetectorLabels.Person, new PictureBox(0.46, 0.15, 0.08, 0.8), 0, 0, T0);
        var controller = new AutotrackController(new AutotrackTuning { Zoom = true, Narrowing = partial }) { ZoomLevel = 0.8 };

        Assert.False(controller.Next(close, T0) is AutotrackZoom { Velocity: > 0 });
    }

    [Fact]
    public void A_follow_takes_the_cameras_measured_curve_and_the_guess_without_one()
    {
        var measured = new PtzCapabilities { CanMove = true, CanReportPosition = true, TestedAt = T0, Node = new PtzNodeFacts { ContinuousPanTilt = true, ContinuousZoom = true, Absolute = true, AbsoluteZoomWidth = 1 }, Response = new PtzResponse { ZoomRate = 0.4, ZoomNarrowing = [new(0, 1), new(1, 3)] } };
        var older = measured with { Response = new PtzResponse { ZoomRate = 0.4 } };

        Assert.Equal(3, AutotrackFollow.TuningFor(BuiltInDefaults.Settings, measured).Narrowing.Most);
        Assert.Equal(3, AutotrackFollow.PulseTuning(BuiltInDefaults.Settings, measured).Narrowing.Most);
        Assert.Same(NarrowingCurve.Guess, AutotrackFollow.TuningFor(BuiltInDefaults.Settings, older).Narrowing);
        Assert.Same(NarrowingCurve.Guess, AutotrackFollow.TuningFor(BuiltInDefaults.Settings, null).Narrowing);
    }

    /// <summary><paramref name="seconds"/> into the run: the follow starts on the first box, one latency after the run's start.</summary>
    private static DateTimeOffset T(RigRun run, double seconds) => run.Session.StartedAt + TimeSpan.FromSeconds(seconds);
}
