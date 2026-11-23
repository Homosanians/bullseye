using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Autotrack;

/// <summary>
/// Which point of the followed box the camera aims at (<c>autotrack.aim</c>): head and body (the default, as before), the box's middle,
/// or framing by the box's edges.
/// </summary>
public class AutotrackAimTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 15, 10, 0, 0, TimeSpan.Zero);

    private const double DeadZone = 0.15;

    private static double Margin => DeadZone * AutotrackFigures.EdgeMarginShare;

    private static double Inner => Margin + (DeadZone * AutotrackFigures.EdgeReleaseShare);

    private static AutotrackTuning Tuning(AutotrackMoveKind mode, AutotrackAim aim) => new() { Mode = mode, DeadZone = DeadZone, Aim = aim };

    private static TargetSighting Seen(string label, double left, double top, double right, double bottom, DateTimeOffset at) =>
        new(1, label, new PictureBox(left, top, right - left, bottom - top), 0, 0, at);

    [Fact]
    public void Each_aim_has_its_own_point()
    {
        TargetSighting person = Seen(DetectorLabels.Person, 0.4, 0.2, 0.6, 0.6, T0);
        TargetSighting car = Seen(DetectorLabels.Vehicle, 0.4, 0.2, 0.6, 0.6, T0);

        Assert.Equal((0.5, 0.2 + (0.4 * AutotrackFigures.PersonAim)), MotionPredictor.Aim(person, AutotrackAim.HeadBody));
        Assert.Equal(MotionPredictor.Aim(person), MotionPredictor.Aim(person, AutotrackAim.HeadBody));
        Assert.Equal((0.5, 0.4), MotionPredictor.Aim(person, AutotrackAim.Centre));
        Assert.Equal((0.5, 0.4), MotionPredictor.Aim(car, AutotrackAim.HeadBody));
        Assert.Equal((0.5, 0.4), MotionPredictor.Aim(car, AutotrackAim.Centre));
    }

    [Theory]
    [InlineData(AutotrackMoveKind.Steps)]
    [InlineData(AutotrackMoveKind.Pulses)]
    [InlineData(AutotrackMoveKind.Continuous)]
    public void Head_and_body_moves_where_the_box_centre_does_not(AutotrackMoveKind mode)
    {
        // A tall person: the head and body point (0.1 + 0.6 × 0.35 = 0.31) is 0.19 above the middle, the box's middle (0.4) only 0.1.
        TargetSighting tall = Seen(DetectorLabels.Person, 0.45, 0.1, 0.55, 0.7, T0);

        AutotrackCommand? headBody = new AutotrackController(Tuning(mode, AutotrackAim.HeadBody)).Next(tall, T0);
        AutotrackCommand? centre = new AutotrackController(Tuning(mode, AutotrackAim.Centre)).Next(tall, T0);

        Assert.NotNull(headBody);
        Assert.Null(centre);
    }

    [Fact]
    public void Centre_steps_to_the_middle_of_the_box()
    {
        AutotrackStep step = Assert.IsType<AutotrackStep>(
            new AutotrackController(Tuning(AutotrackMoveKind.Steps, AutotrackAim.Centre)).Next(Seen(DetectorLabels.Person, 0.7, 0.1, 0.9, 0.9, T0), T0));

        Assert.Equal(0.8, step.X, 6);
        Assert.Equal(0.5, step.Y);
    }

    [Theory]
    [InlineData(AutotrackMoveKind.Steps)]
    [InlineData(AutotrackMoveKind.Pulses)]
    [InlineData(AutotrackMoveKind.Continuous)]
    public void Edges_a_standing_person_inside_the_safe_area_gets_no_move(AutotrackMoveKind mode)
    {
        // Far from the middle (head and body would turn to it), but every edge is inside the safe area.
        var controller = new AutotrackController(Tuning(mode, AutotrackAim.Edges));
        TargetSighting standing = Seen(DetectorLabels.Person, 0.7, 0.15, 0.8, 0.75, T0);

        Assert.NotNull(new AutotrackController(Tuning(mode, AutotrackAim.HeadBody)).Next(standing, T0));
        for (int i = 0; i < 10; i++)
        {
            DateTimeOffset at = T0 + TimeSpan.FromSeconds(i * 0.2);
            Assert.Null(controller.Next(standing with { At = at }, at));
        }
    }

    [Fact]
    public void Edges_a_box_whose_bottom_leaves_the_safe_area_moves_down_just_enough()
    {
        var controller = new AutotrackController(Tuning(AutotrackMoveKind.Steps, AutotrackAim.Edges));

        AutotrackStep step = Assert.IsType<AutotrackStep>(controller.Next(Seen(DetectorLabels.Person, 0.45, 0.5, 0.55, 0.95, T0), T0));

        // The bottom comes back to the safe area's inner band and no further; the other axis is left alone.
        Assert.Equal(0.5, step.X);
        Assert.Equal(0.5 + (0.95 - (1 - Inner)), step.Y, 6);
    }

    [Theory]
    [InlineData(AutotrackMoveKind.Steps)]
    [InlineData(AutotrackMoveKind.Pulses)]
    public void Edges_a_big_car_clipped_at_the_right_edge_is_brought_in_and_left_there(AutotrackMoveKind mode)
    {
        // The car really spans 0.6 to 1.2 of the picture: its right end is cut off by the edge of the picture, so the box ends at 1.
        var controller = new AutotrackController(Tuning(mode, AutotrackAim.Edges));
        double camera = 0;
        var rights = new List<double>();
        DateTimeOffset now = T0;
        for (int i = 0; i < 20; i++)
        {
            double left = 0.6 - camera;
            double right = Math.Min(1.2 - camera, 1);
            AutotrackCommand? command = controller.Next(Seen(DetectorLabels.Vehicle, left, 0.4, right, 0.7, now), now);
            double moved = command switch
            {
                AutotrackStep step => step.X - 0.5,
                AutotrackPulse pulse => pulse.Plan.PanImageSpeed * pulse.Plan.Length.TotalSeconds,
                _ => 0,
            };
            if (command is not null)
            {
                rights.Add(moved);
            }

            camera += moved;
            now += TimeSpan.FromSeconds(3);
        }

        // It kept turning right until the car's end was in the picture, never back, and then it stopped.
        Assert.NotEmpty(rights);
        Assert.All(rights, moved => Assert.True(moved > 0));
        Assert.True(rights.Count <= 4, $"{rights.Count} moves");
        double finalRight = 1.2 - camera;
        Assert.True(finalRight < 1 - AutotrackFigures.EdgeTouch, $"right end at {finalRight}");
        Assert.True(0.6 - camera > Margin, $"left end at {0.6 - camera}");
        Assert.Null(controller.Next(Seen(DetectorLabels.Vehicle, 0.6 - camera, 0.4, finalRight, 0.7, now), now));
    }

    [Fact]
    public void Edges_a_box_too_wide_to_fit_with_one_end_cut_off_does_not_wander()
    {
        // Wider than the safe area: once the known end reaches the margin the box's middle is kept, and the camera rests.
        var controller = new AutotrackController(Tuning(AutotrackMoveKind.Steps, AutotrackAim.Edges));
        double camera = 0;
        var moves = new List<double>();
        DateTimeOffset now = T0;
        for (int i = 0; i < 20; i++)
        {
            double left = Math.Max(0.32 - camera, 0);
            double right = Math.Min(1.4 - camera, 1);
            if (controller.Next(Seen(DetectorLabels.Vehicle, left, 0.4, right, 0.7, now), now) is AutotrackStep step)
            {
                moves.Add(step.X - 0.5);
                camera += step.X - 0.5;
            }

            now += TimeSpan.FromSeconds(2);
        }

        Assert.All(moves, moved => Assert.True(moved > 0));
        Assert.True(moves.Count <= 3, $"{moves.Count} moves");
    }

    [Fact]
    public void Edges_a_jittering_edge_near_the_safe_area_does_not_make_the_camera_hunt()
    {
        // A person standing still with the box's bottom shaking by 0.01 about the safe area's edge: one step brings it in, then nothing.
        var controller = new AutotrackController(Tuning(AutotrackMoveKind.Steps, AutotrackAim.Edges));
        double camera = 0;
        int steps = 0;
        DateTimeOffset now = T0;
        for (int i = 0; i < 30; i++)
        {
            double jitter = i % 2 == 0 ? 0.01 : -0.01;
            double bottom = 1 - Margin + jitter - camera;
            if (controller.Next(Seen(DetectorLabels.Person, 0.45, bottom - 0.45, 0.55, bottom, now), now) is AutotrackStep step)
            {
                steps++;
                camera += step.Y - 0.5;
            }

            now += TimeSpan.FromSeconds(1);
        }

        Assert.Equal(1, steps);
    }

    [Fact]
    public void Edges_continuous_turns_once_and_a_still_camera_does_not_start_for_an_edge_between_the_bands()
    {
        var chasing = new AutotrackController(Tuning(AutotrackMoveKind.Continuous, AutotrackAim.Edges));
        DateTimeOffset later = T0 + TimeSpan.FromMilliseconds(600);

        // The bottom is out: the camera turns down.
        AutotrackVelocity start = Assert.IsType<AutotrackVelocity>(chasing.Next(Seen(DetectorLabels.Person, 0.45, 0.5, 0.55, 0.95, T0), T0));

        // Back inside the safe area but not yet the smaller band. While the turn runs nothing is sent (2026-11-23: before, a camera already turning kept
        // on); once it is over the camera is still, and a still one does not start for it.
        TargetSighting between = Seen(DetectorLabels.Person, 0.45, 0.47, 0.55, 0.92, later);
        Assert.Null(chasing.Next(between, later));
        DateTimeOffset settled = T0 + AutotrackFigures.CommandDelay + start.Timeout;
        for (int i = 1; i <= 10; i++)
        {
            DateTimeOffset at = settled + TimeSpan.FromMilliseconds(200 * i);
            Assert.Null(chasing.Next(between with { At = at }, at));
        }

        Assert.True(start.Tilt < 0);
        Assert.Null(new AutotrackController(Tuning(AutotrackMoveKind.Continuous, AutotrackAim.Edges)).Next(between, later));
    }

    [Fact]
    public void Edges_zooms_in_only_as_far_as_keeps_the_box_inside_the_safe_area()
    {
        AutotrackTuning zooming = Tuning(AutotrackMoveKind.Steps, AutotrackAim.Edges) with { Zoom = true };

        // Inside the safe area but near its left edge: a zoom about the middle would throw it out of the picture.
        var nearEdge = new AutotrackController(zooming) { ZoomLevel = 0 };
        AutotrackCommand? edge = nearEdge.Next(Seen(DetectorLabels.Person, 0.08, 0.45, 0.13, 0.55, T0), T0);
        Assert.False(edge is AutotrackZoom { Velocity: > 0 }, "zoomed in on a box at the edge of the safe area");

        // Part way out: the zoom in is cut short so the box's edge stays inside the safe area.
        var partWay = new AutotrackController(zooming) { ZoomLevel = 0 };
        AutotrackZoom some = Assert.IsType<AutotrackZoom>(partWay.Next(Seen(DetectorLabels.Person, 0.2, 0.45, 0.25, 0.55, T0), T0));
        Assert.True(some.Velocity > 0);
        double factor = PtzGeometry.Narrowing(partWay.ZoomLevel) / PtzGeometry.Narrowing(0);
        Assert.True(0.5 + (factor * (0.2 - 0.5)) >= Margin - 1e-9, $"left edge at {0.5 + (factor * (0.2 - 0.5))}");

        // A centred box still zooms in as before.
        var centred = new AutotrackController(zooming) { ZoomLevel = 0 };
        Assert.True(Assert.IsType<AutotrackZoom>(centred.Next(Seen(DetectorLabels.Person, 0.48, 0.45, 0.52, 0.55, T0), T0)).Velocity > 0);
    }

    [Theory]
    [InlineData(1.0, 0.006)]
    [InlineData(0.7, 0.003)]
    [InlineData(0.5, 0.006)]
    public void Edges_continuous_a_box_just_narrower_than_the_inner_band_does_not_hunt(double speedScale, double shake)
    {
        // About 0.77 wide, 0.005 narrower than the inner band; the right end starts out of the safe area. The box shakes, and the camera turns at other
        // speeds than its tuning says, so a move may overshoot: the far end must not turn it back.
        double width = 1 - (2 * Inner) - 0.005;
        List<(double At, AutotrackCommand Command)> sent = RunContinuous(0.95 - width, 0.95, 30, frame => shake * Math.Sin(frame * 1.7), out _, speedScale);

        Assert.Contains(sent, command => command.Command is AutotrackVelocity { Pan: > 0 });
        Assert.True(PanReversals(sent) <= 1, $"{PanReversals(sent)} reversals");
    }

    [Fact]
    public void Edges_continuous_a_cut_off_box_that_settled_stays_still_through_jitter()
    {
        // A car too wide to fit, cut off at the right: the camera turns right until its left end reaches the inner band, then rests (2026-11-23: by sending
        // nothing more, where it sent a stop before).
        List<(double At, AutotrackCommand Command)> sent = RunContinuous(0.32, 1.4, 30, frame => frame % 2 == 0 ? 0.01 : -0.01, out double camera);

        Assert.Contains(sent, command => command.Command is AutotrackVelocity { Pan: > 0 });
        Assert.True(PanReversals(sent) == 0, $"{PanReversals(sent)} reversals");
        Assert.DoesNotContain(sent, command => command.At > 20);
        Assert.True(0.32 - camera > Margin, $"left end at {0.32 - camera}");
    }

    [Theory]
    [InlineData(0.3)]
    [InlineData(0.6)]
    public void Edges_continuous_zoomed_in_with_zoom_off_does_not_hunt(double zoom)
    {
        // A camera parked on a preset zoomed in, autotrack.zoom off: its speeds turn the picture faster by the narrowing there (about 3 times at 0.3). Its zoom
        // read is trusted (its measurement saw the read move), so the controller plans by the zoomed speeds: the box just narrower than the inner band, shaking,
        // is brought in without the camera overshooting back and forth (planned at the widest zoom's speeds, it reversed some 20 times).
        double width = 1 - (2 * Inner) - 0.005;
        List<(double At, AutotrackCommand Command)> sent = RunContinuous(
            0.95 - width, 0.95, 30, frame => 0.006 * Math.Sin(frame * 1.7), out _, PtzGeometry.Narrowing(zoom), zoomRead: zoom, zoomReadTrusted: true);

        Assert.Contains(sent, command => command.Command is AutotrackVelocity { Pan: > 0 });
        Assert.True(PanReversals(sent) <= 1, $"{PanReversals(sent)} reversals");
    }

    /// <summary>How many times the pan sent changed sign (stops left out).</summary>
    private static int PanReversals(List<(double At, AutotrackCommand Command)> sent)
    {
        int[] signs = [.. sent.Select(command => command.Command).OfType<AutotrackVelocity>().Select(velocity => Math.Sign(velocity.Pan)).Where(sign => sign != 0)];
        return signs.Zip(signs.Skip(1)).Count(pair => pair.First != pair.Second);
    }

    /// <summary>
    /// A vehicle standing still that really spans <paramref name="left"/> to <paramref name="right"/> of the home picture (cut off at the picture's edges), followed
    /// by continuous moves for <paramref name="seconds"/>: a frame every 100 ms, each move taking effect after the command delay at its speed's image speed, and
    /// running out after the timeout, the camera <paramref name="speedScale"/> times as fast as its tuning says. <paramref name="jitter"/> shakes the box by frame. <paramref name="zoomRead"/>: the camera's zoom read, given once before the first frame. <paramref name="camera"/>: how far the view turned right in the end.
    /// </summary>
    private static List<(double At, AutotrackCommand Command)> RunContinuous(
        double left, double right, double seconds, Func<int, double> jitter, out double camera, double speedScale = 1, double? zoomRead = null, bool zoomReadTrusted = false)
    {
        AutotrackTuning tuning = Tuning(AutotrackMoveKind.Continuous, AutotrackAim.Edges) with { ZoomReadTrusted = zoomReadTrusted, Narrowing = AutotrackZoomTests.RigCurve };

        var controller = new AutotrackController(tuning);
        controller.ReadZoom(zoomRead, settled: false);
        var sent = new List<(double At, AutotrackCommand Command)>();
        const double tick = 0.01;
        camera = 0;
        int frame = 0;
        for (double t = 0; t < seconds; t += tick)
        {
            if (Math.Abs((t * 10) - Math.Round(t * 10)) < tick * 5)
            {
                if (frame == (int)Math.Round(t * 10))
                {
                    DateTimeOffset now = T0 + TimeSpan.FromSeconds(t);
                    double shake = jitter(frame);
                    double seenLeft = Math.Clamp(left - camera + shake, 0, 1);
                    double seenRight = Math.Clamp(right - camera + shake, 0, 1);
                    if (controller.Next(Seen(DetectorLabels.Vehicle, seenLeft, 0.4, seenRight, 0.7, now), now) is { } command)
                    {
                        sent.Add((t, command));
                    }

                    frame++;
                }
            }

            camera += Speed(sent, t, tuning) * speedScale * tick;
        }

        return sent;
    }

    /// <summary>The image speed the view turns right at, at <paramref name="t"/>: the last command that has reached the camera, while it has not run out.</summary>
    private static double Speed(List<(double At, AutotrackCommand Command)> sent, double t, AutotrackTuning tuning)
    {
        double delay = tuning.CommandDelay.TotalSeconds;
        foreach ((double at, AutotrackCommand command) in Enumerable.Reverse(sent))
        {
            if (at + delay > t)
            {
                continue;
            }

            return command is AutotrackVelocity velocity && t < at + delay + velocity.Timeout.TotalSeconds && velocity.Pan != 0
                ? Math.Sign(velocity.Pan) * tuning.PanSpeeds.MinBy(step => Math.Abs(step.Velocity - Math.Abs(velocity.Pan))).ImageSpeed
                : 0;
        }

        return 0;
    }
}
