using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Autotrack;

/// <summary>
/// The follow that stopped early: a Dahua PT camera in continuous mode, a box near the right edge, pan 1 planned at 0.30 of the picture a
/// second. The camera really turned about 0.04 a second, so the box kept moving out (0.845, 0.859, 0.877 over 1.4 s) while the aim, carried by the planned
/// turn, read it near the middle: the controller stopped at about 2 s with the box at the edge and the target was lost.
/// </summary>
public class AutotrackSlowTurnTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 21, 10, 0, 0, TimeSpan.Zero);

    /// <summary>The camera's measured speeds as the controller has them: pan 1 turns the picture 0.30 of its width a second.</summary>
    private static readonly IReadOnlyList<SpeedStep> Measured = [new(0.25, 0.075), new(0.5, 0.15), new(0.75, 0.225), new(1.0, 0.30)];

    /// <summary>The replay's camera: a second from a command to the first motion, and sightings 0.4 s old when they reach the controller.</summary>
    private static readonly TimeSpan Latency = TimeSpan.FromMilliseconds(400);

    private static AutotrackTuning Tuning => new() { Mode = AutotrackMoveKind.Continuous, PanSpeeds = Measured, TiltSpeeds = Measured, CommandDelay = TimeSpan.FromSeconds(1) };

    /// <summary>The camera's real turn for pan 1: 0.04 of the picture a second.</summary>
    private const double Slow = 0.04 / 0.30;

    /// <summary>The person's own pace: faster than the camera really turns, so the box creeps out about 0.02 a second (logged: about 0.023).</summary>
    private const double Pace = 0.06;

    private static TargetSighting Person(double x, double vx, DateTimeOffset at) =>
        new(7, DetectorLabels.Person, new PictureBox(x - 0.04, 0.5 - (0.3 * AutotrackFigures.PersonAim), 0.08, 0.3), vx, 0, at);

    /// <summary>
    /// A closed loop on a camera that turns <paramref name="turnShare"/> of what its speeds say: the target walks right at <paramref name="pace"/> from
    /// <paramref name="startX"/>; the tracker's velocity reads the pace with the camera still, then rises by <paramref name="creep"/> over 1.4 s as the turn
    /// the camera did not make creeps into it (logged 0.07 to 0.10). Returns each sighting's seen x and the command sent on it.
    /// </summary>
    private static List<(double Seconds, double SeenX, AutotrackCommand? Command)> Replay(
        AutotrackController controller, double turnShare, double pace, double startX, double seconds, double creep = 0.05, int missEvery = 0)
    {
        var log = new List<(double, double, AutotrackCommand?)>();
        TimeSpan frame = TimeSpan.FromMilliseconds(200);
        double cameraShift = 0;
        double cameraSpeed = 0;
        DateTimeOffset runsOut = DateTimeOffset.MinValue;
        var pending = new List<(DateTimeOffset At, double Speed, DateTimeOffset Until)>();
        TimeSpan step = TimeSpan.FromMilliseconds(10);
        DateTimeOffset now = T0;
        DateTimeOffset nextFrame = T0 + Latency;
        var shifts = new List<(DateTimeOffset At, double Shift)>();
        DateTimeOffset? firstMotion = null;
        while (now <= T0 + TimeSpan.FromSeconds(seconds))
        {
            // The real camera: a command takes the command delay to reach it, and a continuous move runs until its timeout.
            foreach (var command in pending.Where(command => command.At <= now).ToList())
            {
                cameraSpeed = command.Speed;
                runsOut = command.Until;
                pending.Remove(command);
            }

            if (now >= runsOut)
            {
                cameraSpeed = 0;
            }

            shifts.Add((now, cameraShift));
            if (now >= nextFrame)
            {
                // The frame was taken the latency ago: the box where the target and the camera were then.
                DateTimeOffset taken = now - Latency;
                double t = (taken - T0).TotalSeconds;
                double seenX = startX + (pace * t) - shifts.Last(entry => entry.At <= taken).Shift;
                firstMotion ??= cameraSpeed != 0 ? taken : null;
                double vx = pace + (firstMotion is { } moved ? creep * Math.Min(1, (taken - moved).TotalSeconds / 1.4) : 0);
                // Every missEvery-th frame the detector missed the box: the tracker coasts it (unmatched, not lost).
                bool missed = missEvery > 0 && log.Count % missEvery == missEvery - 1;
                AutotrackCommand? sent = controller.Next(Person(seenX, vx, taken) with { Matched = !missed }, now);
                DateTimeOffset reaches = now + controller.Tuning.CommandDelay;
                switch (sent)
                {
                    case AutotrackVelocity velocity:
                        double planned = Measured.MinBy(s => Math.Abs(s.Velocity - Math.Abs(velocity.Pan))).ImageSpeed;
                        pending.Add((reaches, Math.Sign(velocity.Pan) * planned * turnShare, reaches + velocity.Timeout));
                        break;
                    case AutotrackStop:
                        pending.Add((reaches, 0, reaches));
                        break;
                }

                log.Add((t, seenX, sent));
                nextFrame += frame;
            }

            cameraShift += cameraSpeed * step.TotalSeconds;
            now += step;
        }

        return log;
    }

    [Fact]
    public void A_camera_far_slower_than_its_speeds_does_not_stop_with_the_box_moving_out_at_the_edge()
    {
        var controller = new AutotrackController(Tuning);

        // On main: stopped at 1.4 s with the box at 0.929 moving out, the aim carried near the middle by a turn that never happened.
        var log = Replay(controller, Slow, Pace, 0.845, 4);

        Assert.True(log[^1].SeenX > 0.85, $"the replay should keep the box at the edge, it ended at {log[^1].SeenX:F3}");
        for (int i = 1; i < log.Count; i++)
        {
            bool outAndOutward = log[i].SeenX - 0.5 > AutotrackFigures.DeadZone && log[i].SeenX > log[i - 1].SeenX;
            Assert.False(outAndOutward && log[i].Command is AutotrackStop, $"stopped at {log[i].Seconds:F1} s with the box at {log[i].SeenX:F3} moving out");
        }

        Assert.DoesNotContain(log, entry => entry.Command is AutotrackStop);
    }

    [Fact]
    public void Once_the_frames_show_the_short_turn_the_box_is_chased_faster_than_a_creep()
    {
        // A camera whose speeds say up to 0.6 of the picture a second, and a dead zone of 0.3.
        IReadOnlyList<SpeedStep> fast = [new(0.25, 0.15), new(0.5, 0.3), new(0.75, 0.45), new(1.0, 0.6)];
        var controller = new AutotrackController(Guarded with { PanSpeeds = fast, TiltSpeeds = fast, DeadZone = 0.3 });

        // Out to the right at 0.80: a pan right is planned. The camera turns short and the box runs on to 0.94. A frame from during the pan sends nothing
        // (2026-11-23: before, PR 374's guard chased it); once the pan is over, the still frames show the box at 0.94 and the pan goes toward it faster
        // than the slowest speed: a creep there loses the target.
        AutotrackVelocity first = Assert.IsType<AutotrackVelocity>(controller.Next(At(0.80, 0.5, T(0)), T(0)));
        Assert.True(first.Pan > 0);
        Assert.Null(controller.Next(At(0.94, 0.5, T(0.7)), T(0.7)));
        AutotrackCommand? next = AfterTheMove(controller, first, at => At(0.94, 0.5, at));

        AutotrackVelocity velocity = Assert.IsType<AutotrackVelocity>(next);
        Assert.True(velocity.Pan > Measured[0].Velocity, $"pan {velocity.Pan}, aim {controller.LastPlan?.AimX:F3}");
    }

    /// <summary>
    /// Frames every 0.2 s from the end of <paramref name="move"/> (sent at 0 s), each handled as it is taken, until one is sent a command; that command, or
    /// null for none in 4 s.
    /// </summary>
    private static AutotrackCommand? AfterTheMove(AutotrackController controller, AutotrackVelocity move, Func<DateTimeOffset, TargetSighting> sighting)
    {
        DateTimeOffset end = T0 + controller.Tuning.CommandDelay + move.Timeout;
        for (int i = 1; i <= 20; i++)
        {
            DateTimeOffset at = end + TimeSpan.FromMilliseconds(200 * i);
            if (controller.Next(sighting(at), at) is { } command)
            {
                return command;
            }
        }

        return null;
    }

    [Fact]
    public void A_box_at_the_edge_moving_in_still_lets_the_camera_rest()
    {
        var controller = new AutotrackController(Tuning);

        // A person standing at the edge, a camera that turns what its speeds say (so nothing creeps into the velocity): the box comes in and the camera rests
        // there; the guard holds only a box moving out. (2026-11-23: a move ends by its own length, so resting is no more moves rather than a stop.)
        var log = Replay(controller, 1, 0, 0.845, 8, creep: 0);

        Assert.Contains(log, entry => entry.Command is AutotrackVelocity);
        Assert.True(Math.Abs(log[^1].SeenX - 0.5) <= AutotrackFigures.DeadZone, $"the box ended at {log[^1].SeenX:F3}");
        Assert.DoesNotContain(log.Where(entry => entry.Seconds > 6), entry => entry.Command is not null);
    }

    [Fact]
    public void A_walker_who_speeds_up_on_a_camera_that_turns_as_planned_is_not_hunted()
    {
        // Against learning the camera's turn from the boxes: through the AI host's tracker, a walker who speeds up looks exactly like a camera turning
        // short (its velocity less the box's shift is the planned turn either way). Learning that was tried hunted here (9 to 17 pan reversals, 51 to 88% in
        // the middle third); the guard alone leaves this as on main.
        var walker = new Walker(1, DetectorLabels.Person, 0.46, 0.35, 0.08, 0.3, [new WalkLeg(3, 0.03, 0), new WalkLeg(10, 0.15, 0), new WalkLeg(5, 0, 0)]);

        RigRun run = new VirtualPtzRig(new RigCamera { PlannedTracker = true }).Run(walker, 18, new AutotrackTuning { Mode = AutotrackMoveKind.Continuous });

        Assert.True(run.PanSignChanges <= 2, $"{run.PanSignChanges} pan reversals");
        Assert.True(run.MiddleThirdShare >= 0.9, $"middle third {run.MiddleThirdShare:P1}");
        Assert.Equal(FollowState.Following, run.Session.State);
    }

    /// <summary>A person whose aim point (0.35 of the box from its top) is at <paramref name="x"/>, <paramref name="y"/>, <paramref name="height"/> tall.</summary>
    private static TargetSighting At(double x, double y, DateTimeOffset at, double height = 0.3) =>
        new(7, DetectorLabels.Person, new PictureBox(x - 0.04, y - (height * AutotrackFigures.PersonAim), 0.08, height), 0, 0, at);

    private static TargetSighting Box(double left, double top, double width, double height, DateTimeOffset at) =>
        new(7, DetectorLabels.Person, new PictureBox(left, top, width, height), 0, 0, at);

    private static AutotrackTuning Guarded => new() { Mode = AutotrackMoveKind.Continuous, PanSpeeds = Measured, TiltSpeeds = Measured };

    private static DateTimeOffset T(double seconds) => T0 + TimeSpan.FromSeconds(seconds);

    [Fact]
    public void A_box_moving_out_below_keeps_the_tilt_going()
    {
        var controller = new AutotrackController(Guarded);

        // Down by 0.2: a tilt down is planned. The camera turns short and the box goes further down: a frame from during the tilt sends nothing, and once it
        // is over the still frames send the tilt on down.
        AutotrackVelocity first = Assert.IsType<AutotrackVelocity>(controller.Next(At(0.5, 0.70, T(0)), T(0)));
        Assert.True(first.Tilt < 0);
        Assert.Null(controller.Next(At(0.5, 0.72, T(0.7)), T(0.7)));
        AutotrackCommand? next = AfterTheMove(controller, first, at => At(0.5, 0.72, at));

        AutotrackVelocity velocity = Assert.IsType<AutotrackVelocity>(next);
        Assert.True(velocity.Tilt < 0, $"tilt {velocity.Tilt}");
        Assert.Equal(0, velocity.Pan);
    }

    [Fact]
    public void The_detectors_jitter_does_not_flip_the_guard()
    {
        // A box out at 0.78 that does not move, a pan right planned on it, and two frames while the pan runs. Read with and without ±0.008 of jitter, the
        // same commands: with no least change, the frame the jitter put further out sent a move instead of the stop. (2026-11-23: frames during a move send
        // nothing at all, where the plain read sent a stop.)
        List<string?> Run(double jitter)
        {
            var controller = new AutotrackController(Guarded);
            var commands = new List<string?> { controller.Next(At(0.78, 0.5, T(0)), T(0))?.GetType().Name };
            commands.Add(controller.Next(At(0.78 + jitter, 0.5, T(0.6)), T(0.6))?.GetType().Name);
            commands.Add(controller.Next(At(0.78 - jitter, 0.5, T(0.7)), T(0.7))?.GetType().Name);
            return commands;
        }

        Assert.Equal(["AutotrackVelocity", null, null], Run(0));
        Assert.Equal(Run(0), Run(0.008));
        Assert.Equal(Run(0), Run(-0.008));
    }
    [Fact]
    public void After_the_target_was_lost_the_box_is_not_compared_with_before()
    {
        var controller = new AutotrackController(Guarded);

        controller.Next(At(0.70, 0.5, T(0)), T(0));
        Assert.IsType<AutotrackStop>(controller.Hold(T(0.65)));
        AutotrackCommand? next = controller.Next(At(0.72, 0.5, T(0.7)), T(0.7));

        // Found again further out than when it was lost: no reading of moving out from one sighting, so the aim (inside, by the turn planned before the stop)
        // decides.
        Assert.IsNotType<AutotrackVelocity>(next);
    }

    [Theory]
    [InlineData(AutotrackMoveKind.Steps)]
    [InlineData(AutotrackMoveKind.Pulses)]
    public void Steps_and_pulses_turn_only_the_axis_out(AutotrackMoveKind mode)
    {
        var controller = new AutotrackController(new AutotrackTuning { Mode = mode });

        Assert.Null(controller.Next(At(0.52, 0.60, T(0)), T(0)));
        AutotrackCommand? next = controller.Next(At(0.52, 0.72, T(0.7)), T(0.7));

        // Down and out on tilt, inside on pan: tilt only, to the box as seen.
        if (mode == AutotrackMoveKind.Steps)
        {
            Assert.Equal(new AutotrackStep(0.5, 0.72), next);
        }
        else
        {
            PtzPulsePlan plan = Assert.IsType<AutotrackPulse>(next).Plan;
            Assert.Equal(0, plan.Pan);
            Assert.True(plan.Tilt < 0, $"tilt {plan.Tilt}");
        }
    }

    [Fact]
    public void A_blocked_axis_is_not_turned_and_the_guard_holds_the_zoom()
    {
        var controller = new AutotrackController(Guarded with { Zoom = true }) { ZoomLevel = 0.3 };

        // A small person out to the right: a pan right is planned and runs out. A late sighting (taken at 1.0 s, acted on at 1.7 s) shows the box further out,
        // and the camera now at the end of its range that way: the aim, carried by the planned pan, reads it inside, where a zoom in would follow.
        controller.Next(At(0.70, 0.5, T(0), height: 0.15), T(0));
        controller.Blocked = new AxisBlocks(Right: true, Left: false, Up: false, Down: false);
        AutotrackCommand? next = controller.Next(At(0.73, 0.5, T(1.0), height: 0.15), T(1.7));

        Assert.Null(next);
    }

    [Fact]
    public void A_one_axis_camera_keeps_the_pan_going()
    {
        var controller = new AutotrackController(Guarded with { CanMoveDiagonally = false });

        AutotrackVelocity first = Assert.IsType<AutotrackVelocity>(controller.Next(At(0.70, 0.62, T(0)), T(0)));
        Assert.Null(controller.Next(At(0.72, 0.62, T(0.7)), T(0.7)));
        AutotrackCommand? next = AfterTheMove(controller, first, at => At(0.72, 0.62, at));

        AutotrackVelocity velocity = Assert.IsType<AutotrackVelocity>(next);
        Assert.True(velocity.Pan > 0, $"pan {velocity.Pan}");
        Assert.Equal(0, velocity.Tilt);
    }

    [Fact]
    public void Framing_by_the_edges_does_not_move_for_a_box_inside_the_safe_area()
    {
        var controller = new AutotrackController(Guarded with { Aim = AutotrackAim.Edges });

        // The head and body point goes from 0.64 to 0.66, past the dead zone and moving out, but the box's edges stay inside the safe area.
        Assert.Null(controller.Next(Box(0.60, 0.35, 0.08, 0.3, T(0)), T(0)));
        Assert.Null(controller.Next(Box(0.62, 0.35, 0.08, 0.3, T(0.7)), T(0.7)));
    }

    [Fact]
    public void Framing_by_the_edges_zooms_out_of_a_person_walking_closer()
    {
        var controller = new AutotrackController(Guarded with { Aim = AutotrackAim.Edges, Zoom = true });

        // Growing as it comes closer, its head rising past the dead zone, but its edges inside the safe area: the zoom out goes ahead, no tilt.
        Assert.Null(controller.Next(Box(0.46, 0.14, 0.08, 0.66, T(0)), T(0)));
        controller.ZoomLevel = 0.5;
        AutotrackCommand? next = controller.Next(Box(0.46, 0.10, 0.08, 0.70, T(0.7)), T(0.7));

        Assert.True(Assert.IsType<AutotrackZoom>(next).Velocity < 0);
    }

    [Fact]
    public void Framing_by_the_edges_keeps_turning_while_an_edge_moves_out_of_the_safe_area()
    {
        var controller = new AutotrackController(Guarded with { Aim = AutotrackAim.Edges });

        // The right edge out of the safe area (past 0.925): a pan right is planned. The edge goes further out: nothing on a frame from during the pan, then
        // the pan goes on once the still frames show it.
        AutotrackVelocity first = Assert.IsType<AutotrackVelocity>(controller.Next(Box(0.86, 0.35, 0.08, 0.3, T(0)), T(0)));
        Assert.True(first.Pan > 0);
        Assert.Null(controller.Next(Box(0.88, 0.35, 0.08, 0.3, T(0.7)), T(0.7)));
        AutotrackCommand? next = AfterTheMove(controller, first, at => Box(0.88, 0.35, 0.08, 0.3, at));

        Assert.True(Assert.IsType<AutotrackVelocity>(next).Pan > 0);
    }

    [Fact]
    public void A_coasted_frame_does_not_drop_the_guard()
    {
        var controller = new AutotrackController(Tuning);

        // The replay at 5 frames a second with every fifth frame missed (a fifth of them coasted by the tracker): still no stop while the box creeps out.
        var log = Replay(controller, Slow, Pace, 0.845, 4, missEvery: 5);

        Assert.True(log[^1].SeenX > 0.85, $"the box ended at {log[^1].SeenX:F3}");
        Assert.DoesNotContain(log, entry => entry.Command is AutotrackStop);
    }

    [Fact]
    public void At_the_smallest_dead_zone_jitter_alone_does_not_arm_the_guard()
    {
        var controller = new AutotrackController(Guarded with { DeadZone = 0.05 });

        // A box out at 0.62 that does not move: a pan right is planned. 0.6 s on the jitter has put it 0.008 further out (about 0.013 a second): that is
        // noise, and the pan under way is left to end by itself (2026-11-23: before, the camera was stopped as the carried aim said).
        AutotrackVelocity first = Assert.IsType<AutotrackVelocity>(controller.Next(At(0.62, 0.5, T(0)), T(0)));
        Assert.True(first.Timeout < AutotrackFigures.ContinuousTimeout, $"a {first.Timeout.TotalSeconds:F2} s move for 0.12");

        Assert.Null(controller.Next(At(0.628, 0.5, T(0.6)), T(0.6)));
    }

    [Fact]
    public void At_the_largest_dead_zone_the_logged_creep_arms_the_guard()
    {
        var controller = new AutotrackController(Guarded with { DeadZone = 0.4 });

        // Out at 0.92, past a dead zone of 0.4: pan 1 is planned. The box creeps out 0.023 a second, as logged: once the pan is over, the still frames
        // show it still out and the camera keeps turning.
        AutotrackVelocity first = Assert.IsType<AutotrackVelocity>(controller.Next(At(0.92, 0.5, T(0)), T(0)));
        AutotrackCommand? next = AfterTheMove(controller, first, at => At(0.92 + (0.023 * (at - T0).TotalSeconds), 0.5, at));

        Assert.True(Assert.IsType<AutotrackVelocity>(next).Pan > 0);
    }
}
