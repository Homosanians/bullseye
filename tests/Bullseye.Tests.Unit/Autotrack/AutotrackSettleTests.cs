using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Autotrack;

/// <summary>
/// Settle before the next move (2026-11-23, Dune): in continuous mode the controller sends one move, then nothing until that move is over and the camera
/// is still (its command delay and the move's timeout, then the settle), and it aims only on boxes from frames taken after that. The server's log showed 45
/// of 223 velocity commands reversing the one before, each sent 0.65 to 1.2 s after it, on boxes about 1.8 s old shifted by the turn the controller planned
/// rather than the one the camera made.
/// </summary>
public class AutotrackSettleTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 23, 6, 25, 0, TimeSpan.Zero);

    private static DateTimeOffset T(double seconds) => T0 + TimeSpan.FromSeconds(seconds);

    /// <summary>The Dune's speeds as its log planned them: a velocity and the share of the picture it turns a second.</summary>
    private static readonly IReadOnlyList<SpeedStep> PanSpeeds = [new(0.2, 0.067), new(0.4, 0.134), new(0.6, 0.196), new(0.8, 0.261), new(1.0, 0.307)];

    /// <inheritdoc cref="PanSpeeds"/>
    private static readonly IReadOnlyList<SpeedStep> TiltSpeeds = [new(0.2, 0.11), new(0.4, 0.22), new(0.6, 0.327), new(0.8, 0.43), new(1.0, 0.5)];

    private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(877);

    /// <summary>The Dune as the server ran it: continuous, centre aim, dead zone 0.15, a command delay of 0.877 s.</summary>
    private static AutotrackTuning Dune => new()
    {
        Mode = AutotrackMoveKind.Continuous,
        Aim = AutotrackAim.Centre,
        DeadZone = 0.15,
        CommandDelay = Delay,
        PanSpeeds = PanSpeeds,
        TiltSpeeds = TiltSpeeds,
    };

    /// <summary>The end of <paramref name="move"/> sent at <paramref name="sent"/>: its command delay and its length.</summary>
    private static double MoveEnd(double sent, AutotrackVelocity move) => sent + Delay.TotalSeconds + move.Timeout.TotalSeconds;

    private static TargetSighting Car(DateTimeOffset at, double vx = 0, double vy = 0) =>
        new(14, DetectorLabels.Vehicle, new PictureBox(0.264 - (0.243 / 2), 0.277 - (0.195 / 2), 0.243, 0.195), vx, vy, at);

    private static TargetSighting Person(double x, double y, DateTimeOffset at, double vx = 0, double vy = 0) =>
        new(35, DetectorLabels.Person, new PictureBox(x - 0.03, y - 0.15, 0.06, 0.30), vx, vy, at);

    /// <summary>How many times the nonzero commands on one axis changed way.</summary>
    private static int Reversals(IEnumerable<double> axis)
    {
        List<int> ways = [.. axis.Where(v => v != 0).Select(Math.Sign)];
        return ways.Zip(ways.Skip(1)).Count(pair => pair.First != pair.Second);
    }

    [Fact]
    public void The_parked_car_replayed_gives_no_reversal()
    {
        // 06:25:44 to 06:25:50: a parked car's box stayed at (0.264, 0.277) for the whole follow (the camera did not turn) while the tracker's velocity
        // followed the turns planned (the AI host shifts its boxes by them, so a box that stays reads as moving with the plan: -0.317 right with pan -1).
        // Frames every 0.2 s reached the controller 1.8 s after they were taken. On main the aim, the box shifted by the turns planned, went to
        // (0.938, 0.944) at 06:25:48.8 and the controller sent pan +1 and tilt -0.8 after pan -1 and tilt +1.
        var controller = new AutotrackController(Dune);
        var sent = new List<AutotrackCommand>();
        var planned = new List<(double From, double To, double Right, double Up)>();
        var phantom = new List<(double At, double Right, double Up)>();
        (double right, double up) = (0, 0);
        double nextFrame = 1.8;
        const double Step = 0.01;
        for (int i = 0; i * Step <= 10; i++)
        {
            double t = i * Step;
            (double Right, double Up) wanted = planned.LastOrDefault(p => p.From <= t + 1e-9 && t < p.To - 1e-9) is { To: > 0 } on ? (on.Right, on.Up) : (0, 0);
            right += (wanted.Right - right) * Step / 0.5;
            up += (wanted.Up - up) * Step / 0.5;
            phantom.Add((t, right, up));
            if (t < nextFrame - 1e-9)
            {
                continue;
            }

            nextFrame += 0.2;
            var then = phantom.Last(entry => entry.At <= t - 1.8 + 1e-9);
            AutotrackCommand? command = controller.Next(Car(T(t - 1.8), then.Right, -then.Up), T(t));
            if (command is null)
            {
                continue;
            }

            sent.Add(command);
            double from = t + Delay.TotalSeconds;
            for (int k = 0; k < planned.Count; k++)
            {
                planned[k] = planned[k] with { To = Math.Min(planned[k].To, from) };
            }

            if (command is AutotrackVelocity && controller.LastPlan is { } plan)
            {
                planned.Add((from, from + 1, plan.PlannedRight, plan.PlannedUp));
            }
        }

        List<AutotrackVelocity> moves = [.. sent.OfType<AutotrackVelocity>()];
        Assert.NotEmpty(moves);
        Assert.True(moves[0].Pan < 0 && moves[0].Tilt > 0, $"the first move goes to the car: pan {moves[0].Pan} tilt {moves[0].Tilt}");
        Assert.Equal(0, Reversals(moves.Select(v => v.Pan)));
        Assert.Equal(0, Reversals(moves.Select(v => v.Tilt)));
    }

    [Fact]
    public void The_person_at_12_03_59_replayed_gives_no_reversal()
    {
        // 12:03:56 to 12:04:00: a person low in the picture walking down, boxes 1.8 s old (the logged boxes, 0.7 s apart). On main tilt -1, then -0.6 0.7 s
        // later, then +0.4 on a box at y 0.766 whose aim the turns planned had shifted to 0.261. Then the camera, having turned less than planned, shows the
        // person at 0.72 in every frame. Now only a frame taken after the last move is over and settled moves the camera, and it goes the same way.
        var controller = new AutotrackController(Dune);
        var sent = new List<(double Taken, double Now, AutotrackVelocity Velocity)>();
        var frames = new List<(double Y, double Vy, double Taken)> { (0.560, 0.193, 0.0), (0.712, 0.116, 0.7), (0.766, 0.023, 1.4), (0.815, 0.086, 2.1) };
        for (double taken = 2.3; taken <= 8; taken += 0.2)
        {
            frames.Add((0.72, 0.0, taken));
        }

        foreach ((double y, double vy, double taken) in frames)
        {
            if (controller.Next(Person(0.5, y, T(taken), vy: vy), T(taken + 1.8)) is AutotrackVelocity velocity)
            {
                sent.Add((taken, taken + 1.8, velocity));
            }
        }

        Assert.True(sent.Count >= 2, $"{sent.Count} moves");
        Assert.All(sent, s => Assert.True(s.Velocity.Tilt < 0, $"tilt {s.Velocity.Tilt} at {s.Now:F1} s"));
        Assert.All(sent.Zip(sent.Skip(1)), pair => Assert.True(pair.Second.Taken >= MoveEnd(pair.First.Now, pair.First.Velocity), $"a frame from {pair.Second.Taken:F1} s"));
    }

    [Fact]
    public void No_command_is_sent_before_the_previous_move_is_over()
    {
        // Fresh frames every 0.1 s of a person far off to the right: the first is sent a move, and every later one waits until it is over and the camera is
        // still (the requests between are dropped, not kept for later).
        var controller = new AutotrackController(Dune);
        var sentAt = new List<(double At, AutotrackVelocity Move)>();
        for (int i = 0; i <= 80; i++)
        {
            double now = 0.1 * i;
            if (controller.Next(Person(0.85, 0.5, T(now)), T(now)) is AutotrackVelocity move)
            {
                sentAt.Add((now, move));
            }
        }

        Assert.True(sentAt.Count >= 2, $"{sentAt.Count} moves");
        Assert.All(
            sentAt.Zip(sentAt.Skip(1)),
            pair => Assert.True(pair.Second.At >= MoveEnd(pair.First.At, pair.First.Move) - 1e-9, $"{pair.Second.At:F1} s after {pair.First.At:F1} s"));
    }

    [Fact]
    public void A_box_from_a_frame_taken_mid_move_is_not_aimed_on()
    {
        var controller = new AutotrackController(Dune);
        AutotrackVelocity move = Assert.IsType<AutotrackVelocity>(controller.Next(Person(0.85, 0.5, T(0)), T(0.1)));
        double end = 0.1 + Delay.TotalSeconds + move.Timeout.TotalSeconds;

        // Taken during the move, handled long after it: nothing.
        Assert.Null(controller.Next(Person(0.15, 0.5, T(end - 0.3)), T(end + 2)));

        // Taken before the move even began, handled after it: nothing either, it is older than the end of the move.
        Assert.Null(controller.Next(Person(0.15, 0.5, T(0.05)), T(end + 2.1)));

        // Taken once the camera is still again: once the still frames span most of a second, aimed on as seen, with no shift for a turn.
        AutotrackCommand? sent = null;
        for (double taken = end + 0.5; sent is null && taken < end + 3; taken += 0.2)
        {
            sent = controller.Next(Person(0.15, 0.5, T(taken)), T(taken + 1.8));
        }

        Assert.IsType<AutotrackVelocity>(sent);
        AutotrackPlan plan = Assert.IsType<AutotrackPlan>(controller.LastPlan);
        Assert.Equal(0.15, plan.AimX, 9);
        Assert.Equal(0.5, plan.AimY, 9);
    }

    [Fact]
    public void A_move_answered_late_is_waited_for_from_its_answer()
    {
        // The move decided at 0.1 s reached the camera only at 1.5 s: it runs its delay and length from then, and a frame from after its planned end but
        // before its late one shows the camera still turning.
        var controller = new AutotrackController(Dune);
        AutotrackVelocity move = Assert.IsType<AutotrackVelocity>(controller.Next(Person(0.85, 0.5, T(0)), T(0.1)));
        controller.AnsweredLate(T(1.5));
        double planned = 0.1 + Delay.TotalSeconds + move.Timeout.TotalSeconds;
        double late = 1.5 + Delay.TotalSeconds + move.Timeout.TotalSeconds;

        for (double taken = planned + 0.4; taken < late; taken += 0.2)
        {
            Assert.Null(controller.Next(Person(0.15, 0.5, T(taken)), T(taken + 1.8)));
        }

        AutotrackCommand? sent = null;
        for (double taken = late + 0.5; sent is null && taken < late + 3; taken += 0.2)
        {
            sent = controller.Next(Person(0.15, 0.5, T(taken)), T(taken + 1.8));
        }

        Assert.True(Assert.IsType<AutotrackVelocity>(sent).Pan < 0);
    }

    [Fact]
    public void A_box_cut_off_at_an_end_of_the_picture_waits_for_still_frames_before_the_first_move()
    {
        // Its middle moves with what of it shows, so the tracker's velocity is no pace: the first move waits until the still frames show the edge that does.
        var controller = new AutotrackController(Dune);
        var cut = new TargetSighting(35, DetectorLabels.Person, new PictureBox(0.46, 0, 0.08, 0.25), 0, -0.2, T(0));

        Assert.Null(controller.Next(cut, T(1.8)));
        AutotrackCommand? sent = null;
        for (double taken = 0.2; sent is null && taken < 2; taken += 0.2)
        {
            sent = controller.Next(cut with { At = T(taken) }, T(taken + 1.8));
        }

        Assert.True(Assert.IsType<AutotrackVelocity>(sent).Tilt > 0);
        Assert.Equal(0, Assert.IsType<AutotrackPlan>(controller.LastPlan).PaceUp, 9);
    }

    [Fact]
    public void A_walker_seen_before_the_first_move_is_led_by_the_trackers_velocity()
    {
        // The camera has stood still for all the tracker's frames: its velocity is clean, and the first move leads by it rather than waiting.
        var controller = new AutotrackController(Dune);

        Assert.IsType<AutotrackVelocity>(controller.Next(Person(0.80, 0.5, T(0), vx: 0.08), T(1.8)));
        Assert.Equal(0.08, Assert.IsType<AutotrackPlan>(controller.LastPlan).PaceRight, 9);
    }

    [Theory]
    [InlineData(0.307)]
    [InlineData(0.5)]
    public void A_spurious_fast_tracker_velocity_on_a_parked_target_sends_a_short_move_and_no_reversal(double vx)
    {
        // A parked car at 0.8 whose tracker reads it moving right at the fastest pan speed or faster before the follow's first move. The camera turns as
        // planned, each move showing in the frames taken after it ends. The first move is short and not led by the velocity, and no move turns back.
        var controller = new AutotrackController(Dune);
        var sent = new List<AutotrackVelocity>();
        var turns = new List<(double End, double Turn)>();
        AutotrackPlan? plan = null;
        for (double taken = 0; taken < 12; taken += 0.2)
        {
            double x = 0.8 - turns.Where(turn => turn.End <= taken).Sum(turn => turn.Turn);
            double now = taken + 1.8;
            if (controller.Next(Car(T(taken)) with { Box = new PictureBox(x - 0.12, 0.4, 0.24, 0.2), Vx = vx }, T(now)) is AutotrackVelocity move)
            {
                plan ??= controller.LastPlan;
                turns.Add((now + Delay.TotalSeconds + move.Timeout.TotalSeconds, controller.LastPlan!.PlannedRight));
                sent.Add(move);
            }
        }

        Assert.NotEmpty(sent);
        Assert.InRange(sent[0].Timeout, TimeSpan.Zero, AutotrackFigures.SteadyWindow);
        Assert.Equal(0, Assert.IsType<AutotrackPlan>(plan).PaceRight, 9);
        Assert.Equal(0, Reversals(sent.Select(move => move.Pan)));
        Assert.True(sent.Count <= 2, $"{sent.Count} moves");
        Assert.InRange(0.8 - turns.Sum(turn => turn.Turn), 0.5 - 0.15, 0.5 + 0.15);
    }

    [Fact]
    public void A_tracker_velocity_the_still_frames_do_not_show_leads_nothing()
    {
        // After a move: the tracker still reads 0.3 a second right (read across the turn), but the box stood still in every frame since: nothing is led by.
        var controller = new AutotrackController(Dune);
        AutotrackVelocity move = Assert.IsType<AutotrackVelocity>(controller.Next(Person(0.85, 0.5, T(0)), T(0.1)));
        double end = 0.1 + Delay.TotalSeconds + move.Timeout.TotalSeconds;
        AutotrackCommand? sent = null;
        for (double taken = end + 0.5; sent is null && taken < end + 3; taken += 0.2)
        {
            sent = controller.Next(Person(0.80, 0.5, T(taken), vx: 0.3), T(taken + 1.8));
        }

        Assert.IsType<AutotrackVelocity>(sent);
        AutotrackPlan plan = Assert.IsType<AutotrackPlan>(controller.LastPlan);
        Assert.Equal(0, plan.PaceRight, 9);
        Assert.Equal(0.80, plan.AimX, 9);
    }

    [Fact]
    public void A_walker_seen_walking_in_still_frames_is_led()
    {
        // After a move: the still frames show the person walking right 0.06 a second, as the tracker says: the aim leads by it.
        var controller = new AutotrackController(Dune);
        AutotrackVelocity move = Assert.IsType<AutotrackVelocity>(controller.Next(Person(0.85, 0.5, T(0)), T(0.1)));
        double end = 0.1 + Delay.TotalSeconds + move.Timeout.TotalSeconds;
        AutotrackCommand? sent = null;
        for (double taken = end + 0.5; sent is null && taken < end + 3; taken += 0.2)
        {
            sent = controller.Next(Person(0.75 + (0.06 * (taken - end)), 0.5, T(taken), vx: 0.06), T(taken + 1.8));
        }

        Assert.IsType<AutotrackVelocity>(sent);
        AutotrackPlan plan = Assert.IsType<AutotrackPlan>(controller.LastPlan);
        Assert.Equal(0.06, plan.PaceRight, 3);
    }

    /// <summary>
    /// A closed loop on one axis on the Dune's figures: the camera takes a command its delay after it is sent, runs it for the timeout, and turns
    /// <paramref name="turnShare"/> of what its speeds say. Frames every 0.2 s reach the controller <paramref name="latency"/> later; the tracker's velocity
    /// holds the turn beyond the plan, as the AI host's does. The target starts at <paramref name="start"/> and moves <paramref name="pace"/> a second.
    /// </summary>
    private static (List<(double At, AutotrackVelocity Velocity)> Commands, List<double> Seen) Walk(
        bool tilt, double latency, double turnShare, double start, double pace, double seconds)
    {
        var controller = new AutotrackController(Dune);
        IReadOnlyList<SpeedStep> speeds = tilt ? TiltSpeeds : PanSpeeds;
        var commands = new List<(double, AutotrackVelocity)>();
        var seen = new List<double>();
        var shifts = new List<(double At, double Shift, double Phantom)>();
        var pending = new List<(double At, double Speed, double Until)>();
        double shift = 0;
        double phantom = 0;
        double speed = 0;
        double until = double.MinValue;
        double nextFrame = latency;
        const double Step = 0.01;
        for (int i = 0; i * Step <= seconds; i++)
        {
            double t = i * Step;
            foreach (var command in pending.Where(command => command.At <= t + 1e-9).ToList())
            {
                speed = command.Speed;
                until = command.Until;
                pending.Remove(command);
            }

            if (t >= until - 1e-9)
            {
                speed = 0;
            }

            shifts.Add((t, shift, phantom));
            if (t >= nextFrame - 1e-9)
            {
                double taken = t - latency;
                var then = shifts.Last(entry => entry.At <= taken + 1e-9);
                double at = start + (pace * taken) + ((tilt ? 1 : -1) * then.Shift);
                double reported = pace + ((tilt ? 1 : -1) * then.Phantom);
                seen.Add(at);
                TargetSighting sighting = tilt ? Person(0.5, at, T(taken), vy: reported) : Person(at, 0.5, T(taken), vx: reported);
                if (controller.Next(sighting, T(t)) is AutotrackVelocity velocity)
                {
                    double v = tilt ? velocity.Tilt : velocity.Pan;
                    double planned = v == 0 ? 0 : speeds.MinBy(s => Math.Abs(s.Velocity - Math.Abs(v))).ImageSpeed;
                    double reaches = t + Delay.TotalSeconds;
                    pending.Add((reaches, Math.Sign(v) * planned * turnShare, reaches + velocity.Timeout.TotalSeconds));
                    commands.Add((t, velocity));
                }

                nextFrame += 0.2;
            }

            shift += speed * Step;
            phantom += ((speed * (1 - (1 / turnShare))) - phantom) * Step / 0.5;
        }

        return (commands, seen);
    }

    [Theory]
    [InlineData(0.7, false)]
    [InlineData(1.0, false)]
    [InlineData(1.25, false)]
    [InlineData(0.7, true)]
    [InlineData(1.0, true)]
    [InlineData(1.25, true)]
    public void A_person_walking_steadily_is_followed_without_a_reversal(double turnShare, bool tilt)
    {
        // Walking out of the picture at 0.04 a second (right, or down), boxes 1.8 s old, on a camera that turns 0.7, 1 or 1.25 of what its speeds say.
        var run = Walk(tilt, latency: 1.8, turnShare: turnShare, start: 0.75, pace: 0.04, seconds: 30);

        List<double> axis = [.. run.Commands.Select(c => tilt ? c.Velocity.Tilt : c.Velocity.Pan)];
        Assert.True(axis.Count >= 2, $"{axis.Count} moves");
        Assert.Equal(0, Reversals(axis));
        Assert.All(run.Seen, at => Assert.InRange(at, 0, 1));
        Assert.All(run.Commands.Zip(run.Commands.Skip(1)), pair => Assert.True(pair.Second.At >= MoveEnd(pair.First.At, pair.First.Velocity) - 1e-9));
    }

    [Theory]
    [InlineData(0.7)]
    [InlineData(1.0)]
    [InlineData(1.25)]
    public void A_person_walking_at_full_pace_is_never_swung_back(double turnShare)
    {
        // Walking at 0.12 a second with boxes 1.8 s old: one move every few seconds cannot keep up on the Dune, and the person may be lost; the camera
        // still never turns back on them.
        var run = Walk(tilt: false, latency: 1.8, turnShare: turnShare, start: 0.75, pace: Walker.WalkingSpeed, seconds: 30);

        Assert.NotEmpty(run.Commands);
        Assert.Equal(0, Reversals(run.Commands.Select(c => c.Velocity.Pan)));
    }
}
