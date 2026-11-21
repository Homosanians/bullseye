using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Autotrack;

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

    /// <summary>The person's own pace: a little faster than the camera really turns, so the box creeps out.</summary>
    private const double Pace = 0.05;

    private static TargetSighting Person(double x, double vx, DateTimeOffset at) =>
        new(7, DetectorLabels.Person, new PictureBox(x - 0.04, 0.5 - (0.3 * AutotrackFigures.PersonAim), 0.08, 0.3), vx, 0, at);

    /// <summary>
    /// A closed loop on a camera that turns <paramref name="turnShare"/> of what its speeds say: the target walks right at <paramref name="pace"/> from
    /// <paramref name="startX"/>; the tracker's velocity reads the pace with the camera still, then rises by <paramref name="creep"/> over 1.4 s as the turn
    /// the camera did not make creeps into it (logged 0.07 to 0.10). Returns each sighting's seen x and the command sent on it.
    /// </summary>
    private static List<(double Seconds, double SeenX, AutotrackCommand? Command)> Replay(
        AutotrackController controller, double turnShare, double pace, double startX, double seconds, double creep = 0.05)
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
                AutotrackCommand? sent = controller.Next(Person(seenX, vx, taken), now);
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

        // On main: stopped at 1.2 s with the box at 0.905 moving out, the aim carried near the middle by a turn that never happened.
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
    public void A_box_at_the_edge_moving_in_still_lets_the_camera_stop()
    {
        var controller = new AutotrackController(Tuning);

        // A person standing at the edge, a camera that turns what its speeds say (so nothing creeps into the velocity): the box comes in, moving inward,
        // and the camera stops; the guard holds only a box moving out.
        var log = Replay(controller, 1, 0, 0.845, 6, creep: 0);

        Assert.Contains(log, entry => entry.Command is AutotrackStop);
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
    }}
