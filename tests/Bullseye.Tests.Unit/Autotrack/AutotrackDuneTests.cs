using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Autotrack;

/// <summary>
/// The Dune follow (2026-11-22): a Dahua PTZ in continuous mode, aim centre. A full speed tilt up of 0.6, planned to move the picture by 0.327, moved it
/// about 0.41, a tilt down built on a sighting 1.7 s old swung it back, and a tilt 1 went out on a box the tracker had not matched; then the follow of track
/// 33, unseen, kept a new person out. This holds the swing's fix on a simulated camera, the unmatched-box defence and the lost follow's takeover.
/// </summary>
public class AutotrackDuneTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 22, 1, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset T(double seconds) => T0 + TimeSpan.FromSeconds(seconds);

    /// <summary>The camera's speeds as the controller has them: tilt 0.6 turns the picture 0.327 of its height a second.</summary>
    private static readonly IReadOnlyList<SpeedStep> Measured = [new(0.2, 0.06), new(0.6, 0.327), new(1.0, 0.6)];

    private static AutotrackTuning Tuning => new()
    {
        Mode = AutotrackMoveKind.Continuous,
        Aim = AutotrackAim.Centre,
        PanSpeeds = Measured,
        TiltSpeeds = Measured,
        CommandDelay = TimeSpan.FromMilliseconds(600),
    };

    /// <summary>A person whose box's middle is at <paramref name="x"/>, <paramref name="y"/>, moving <paramref name="vy"/> down a second.</summary>
    private static TargetSighting Person(double x, double y, DateTimeOffset at, double vy = 0, long track = 33) =>
        new(track, DetectorLabels.Person, new PictureBox(x - 0.04, y - 0.15, 0.08, 0.3), 0, vy, at);

    [Theory]
    [InlineData(AutotrackMoveKind.Continuous)]
    [InlineData(AutotrackMoveKind.Steps)]
    [InlineData(AutotrackMoveKind.Pulses)]
    public void A_box_the_tracker_did_not_match_moves_nothing(AutotrackMoveKind mode)
    {
        var controller = new AutotrackController(Tuning with { Mode = mode });

        // Far below the middle, but predicted, not matched: on main the controller alone sent tilt 1 on it (the follow passes it only matched boxes).
        Assert.Null(controller.Next(Person(0.5, 0.95, T(0)) with { Matched = false }, T(0.1)));
    }

    /// <summary>
    /// A closed loop on one axis: the camera reaches a command the command delay after it is sent, runs a continuous move for its timeout and turns
    /// <paramref name="turnShare"/> of what its speeds say; frames go out every 0.2 s and reach the controller <paramref name="latency"/> later. The target
    /// starts at <paramref name="start"/> on the axis (the middle on the other) and moves <paramref name="pace"/> a second in the scene (right or down).
    /// The tracker's velocity is the AI host's: the pace plus the turn the camera made beyond the one planned (the host shifts its boxes by the plan), as
    /// its filter catches up with it, about 0.5 s behind; the Dune's tilt down came with such a velocity, about 0.13 down.
    /// Returns each command with the time it was sent, the target's place as seen on each sighting, and how long the camera stood still after its first move
    /// because a move ran out (not because a stop was sent).
    /// </summary>
    private static (List<(double At, AutotrackCommand Command)> Commands, List<double> Seen, double Still) Loop(
        bool tilt, double latency, double turnShare, double start, double pace, double seconds)
    {
        var controller = new AutotrackController(Tuning);
        var commands = new List<(double, AutotrackCommand)>();
        var seen = new List<double>();
        var shifts = new List<(double At, double Shift, double Phantom)>();
        double phantom = 0;
        var pending = new List<(double At, double Speed, double Until)>();
        double shift = 0;
        double speed = 0;
        double until = double.MinValue;
        double still = 0;
        bool moved = false;
        bool stopped = false;
        double nextFrame = latency;
        const double Step = 0.01;
        for (int i = 0; i * Step <= seconds; i++)
        {
            double t = i * Step;
            foreach (var command in pending.Where(command => command.At <= t + 1e-9).ToList())
            {
                speed = command.Speed;
                until = command.Until;
                stopped = command.Speed == 0;
                pending.Remove(command);
            }

            if (t >= until - 1e-9)
            {
                speed = 0;
            }

            moved |= speed != 0;
            still += moved && speed == 0 && !stopped ? Step : 0;
            shifts.Add((t, shift, phantom));
            if (t >= nextFrame - 1e-9)
            {
                // The frame was taken the latency ago: what stands still in the scene moved against the camera's turn up to then (down for a tilt up, left
                // for a pan right).
                double taken = t - latency;
                var then = shifts.Last(entry => entry.At <= taken + 1e-9);
                double at = start + (pace * taken) + ((tilt ? 1 : -1) * then.Shift);
                double reported = pace + ((tilt ? 1 : -1) * then.Phantom);
                seen.Add(at);
                TargetSighting sighting = tilt ? Person(0.5, at, T(taken), vy: reported) : Person(at, 0.5, T(taken)) with { Vx = reported };
                AutotrackCommand? sent = controller.Next(sighting, T(t));
                double reaches = t + Tuning.CommandDelay.TotalSeconds;
                switch (sent)
                {
                    case AutotrackVelocity velocity:
                        double v = tilt ? velocity.Tilt : velocity.Pan;
                        double planned = v == 0 ? 0 : Measured.MinBy(s => Math.Abs(s.Velocity - Math.Abs(v))).ImageSpeed;
                        pending.Add((reaches, Math.Sign(v) * planned * turnShare, reaches + velocity.Timeout.TotalSeconds));
                        commands.Add((t, sent));
                        break;
                    case AutotrackStop:
                        pending.Add((reaches, 0, reaches));
                        commands.Add((t, sent));
                        break;
                }

                nextFrame += 0.2;
            }

            shift += speed * Step;

            // The turn beyond the plan, as the tracker's filter follows it.
            phantom += ((speed * (1 - (1 / turnShare))) - phantom) * Step / 0.5;
        }

        return (commands, seen, still);
    }

    /// <summary>
    /// The swing (bug 1, 2026-11-22) on the simulated Dune camera (0.6 s from a command to the camera, 1.7 s from a frame to the controller), turning
    /// <paramref name="turnShare"/> of what its speeds say, for a person near the top walking up and one near the right walking out sideways, each at
    /// <paramref name="speed"/> of the picture a second. Main (a1a6be6) at 1.25: 0, 3, 3, 0, 0 and 0 fast reversals, the person ending at 0.93 at 0.02 and
    /// 0.05; at 1.0: 0, 1, 2, 0, 0, 0; at 0.8: 0, 1, 2, 0, 0, 0. The guard chased the box as seen in frames older than the turn, past the aim that had
    /// already taken the turn away.
    /// </summary>
    /// <remarks>
    /// Settle before the next move (2026-11-23, sized moves from the review of PR 413): in every row no move turns back on the one before (of any speed),
    /// and from the end of the first move on the person is never out of the picture; the worst is 0.98 (sideways at 0.1 a second on a camera turning 0.8 of
    /// its figures), then 0.106 and 0.92 (up at 0.1). Before the first move lands nothing can hold a walker who starts at the edge walking out: its first
    /// frame reaches the controller 1.7 s late and the move takes 0.6 s more (a box cut off at the top waits for still frames to read its pace from as
    /// well), so up at 0.05 and faster, and sideways at 0.1, the person is out of the picture for a moment then. The person ends inside the dead zone
    /// (<paramref name="inDeadZone"/>) in every row but the sideways ones on the camera turning 0.8 of its figures, which it under-turns every move.
    /// </remarks>
    [Theory]
    [InlineData(1.25, true, 0.00, 0.60, true)]
    [InlineData(1.25, true, 0.02, 0.41, true)]
    [InlineData(1.25, true, 0.05, 0.44, true)]
    [InlineData(1.25, true, 0.08, 0.55, true)]
    [InlineData(1.25, true, 0.10, 0.55, true)]
    [InlineData(1.25, false, 0.06, 0.53, true)]
    [InlineData(1.25, false, 0.08, 0.55, true)]
    [InlineData(1.25, false, 0.10, 0.51, true)]
    [InlineData(1.0, true, 0.00, 0.50, true)]
    [InlineData(1.0, true, 0.02, 0.51, true)]
    [InlineData(1.0, true, 0.05, 0.56, true)]
    [InlineData(1.0, true, 0.08, 0.49, true)]
    [InlineData(1.0, true, 0.10, 0.54, true)]
    [InlineData(1.0, false, 0.06, 0.60, true)]
    [InlineData(1.0, false, 0.08, 0.61, true)]
    [InlineData(1.0, false, 0.10, 0.58, true)]
    [InlineData(0.8, true, 0.00, 0.43, true)]
    [InlineData(0.8, true, 0.02, 0.36, true)]
    [InlineData(0.8, true, 0.05, 0.41, true)]
    [InlineData(0.8, true, 0.08, 0.41, true)]
    [InlineData(0.8, true, 0.10, 0.45, true)]
    [InlineData(0.8, false, 0.06, 0.67, false)]
    [InlineData(0.8, false, 0.08, 0.71, false)]
    [InlineData(0.8, false, 0.10, 0.71, false)]
    public void The_simulated_dune_camera_does_not_swing(double turnShare, bool upward, double speed, double end, bool inDeadZone)
    {
        var run = upward
            ? Loop(tilt: true, latency: 1.7, turnShare: turnShare, start: 0.12, pace: -speed, seconds: 12)
            : Loop(tilt: false, latency: 1.7, turnShare: turnShare, start: 0.8, pace: speed, seconds: 12);

        List<int> ways = [.. run.Commands.Select(c => c.Command).OfType<AutotrackVelocity>().Select(v => upward ? v.Tilt : v.Pan).Where(v => v != 0).Select(Math.Sign)];
        Assert.Equal(0, ways.Zip(ways.Skip(1)).Count(pair => pair.First != pair.Second));

        // From the end of the first move (frames are taken every 0.2 s), the person stays in the picture.
        (double sent, AutotrackCommand command) = run.Commands[0];
        double landed = sent + Tuning.CommandDelay.TotalSeconds + Assert.IsType<AutotrackVelocity>(command).Timeout.TotalSeconds;
        Assert.All(run.Seen.Where((_, i) => 0.2 * i >= landed), at => Assert.InRange(at, 0, 1));
        Assert.Equal(end, run.Seen[^1], 2);
        Assert.Equal(inDeadZone, Math.Abs(run.Seen[^1] - 0.5) <= AutotrackFigures.DeadZone);
    }

    [Fact]
    public void The_logged_tilt_replayed_step_by_step_does_not_swing()
    {
        // Dune 01:30, step by step: the person near the top and still walking up a little, 1.7 s from a frame to the controller, and a camera that turns
        // a quarter more than its speeds say, its overshoot in the tracker's velocity. On main the tilt up overshot, a tilt down built on a sighting from
        // before it swung the camera back, and it went on swinging, the person ending at 0.80. Settled before each move (2026-11-23), no tilt turns back,
        // and the person ends in the dead zone.
        var run = Loop(tilt: true, latency: 1.7, turnShare: 1.25, start: 0.12, pace: -0.03, seconds: 12);

        List<int> ways = [.. run.Commands.Select(c => c.Command).OfType<AutotrackVelocity>().Where(v => v.Tilt != 0).Select(v => Math.Sign(v.Tilt))];
        int reversals = ways.Zip(ways.Skip(1)).Count(pair => pair.First != pair.Second);
        Assert.True(ways.Count > 0 && ways[0] > 0, "the first tilt should go up to the person");
        Assert.True(reversals == 0, $"{reversals} reversals: {string.Join(" ", ways)}");
        Assert.All(run.Seen, at => Assert.InRange(at, 0, 1));
        Assert.True(Math.Abs(run.Seen[^1] - 0.5) <= AutotrackFigures.DeadZone, $"the person ended at {run.Seen[^1]:F3}");
    }

    [Fact]
    public void A_box_seen_moving_out_in_frames_older_than_the_turn_moves_nothing()
    {
        var controller = new AutotrackController(Tuning);

        // Frames every 0.2 s, 1.7 s late, of a person near the top (its box clear of the edge) walking up 0.02 a second: none shows the tilt up sent at 1.7 s. On main the guard sent tilt
        // 0.6 at 2.9 s on a box as seen still out and moving out, the camera ran on past the person, and a tilt down swung it back; PR 379 made it a creep.
        // Settled before the next move (2026-11-23), nothing is sent on any of them: each was taken before the tilt was over.
        AutotrackVelocity first = Assert.IsType<AutotrackVelocity>(controller.Next(Person(0.5, 0.2, T(0), vy: -0.02), T(1.7)));
        Assert.True(first.Tilt > 0, $"tilt {first.Tilt}");
        double end = 1.7 + Tuning.CommandDelay.TotalSeconds + first.Timeout.TotalSeconds;
        for (int i = 1; i <= 6; i++)
        {
            double now = 1.7 + (0.2 * i);
            double taken = now - 1.7;
            Assert.True(taken < end);
            Assert.Null(controller.Next(Person(0.5, 0.2 - (0.02 * taken), T(taken), vy: -0.02), T(now)));
        }
    }

    [Theory]
    [InlineData(1.0, true)]
    [InlineData(0.8, false)]
    public void A_camera_that_reports_no_position_is_kept_turning_while_its_frames_lag(double turnShare, bool inDeadZone)
    {
        // A Fence-like camera: no position read, so no room, no ends and no zoom level for the controller. A person walking out sideways, frames 1.7 s late:
        // the camera is sent a move after each settle, always toward the person, and the person stays in the picture. It ends in the dead zone on a camera
        // that turns as its figures say; one that turns 0.8 of them falls a little short each move (nothing tells the controller), and the person ends just
        // outside it, inside the safe area (2026-11-23; both ended in the dead zone before, when the camera never stood still).
        var run = Loop(tilt: false, latency: 1.7, turnShare: turnShare, start: 0.8, pace: 0.06, seconds: 12);

        List<AutotrackVelocity> moves = [.. run.Commands.Select(c => c.Command).OfType<AutotrackVelocity>()];
        Assert.True(moves.Count >= 2, $"{moves.Count} moves");
        Assert.All(moves, move => Assert.True(move.Pan > 0, $"pan {move.Pan}"));
        Assert.All(run.Seen, at => Assert.InRange(at, 0, 1));
        double off = Math.Abs(run.Seen[^1] - 0.5);
        Assert.True(inDeadZone ? off <= AutotrackFigures.DeadZone : off <= 0.5 - EdgeFraming.Margin(AutotrackFigures.DeadZone), $"the person ended at {run.Seen[^1]:F3}");
    }

    [Fact]
    public void A_lost_target_gives_its_follow_to_a_new_confirmed_person_at_once()
    {
        // Track 33 unseen from 0 s; track 34, a new confirmed person, at about 8 s, 0.27 from the lost path: on main it was skipped for track 33 until
        // lost_after (10 s) ran out, and by then it had left.
        Assert.True(AutotrackTargets.MayTakeOverLost(DetectorLabels.Person, T(0), T(0), DetectorLabels.Person, T(7.5), 2, T(8)));
    }

    [Fact]
    public void A_new_person_takes_a_lost_follow_only_once_seen_as_often_as_a_switch_asks()
    {
        Assert.False(AutotrackTargets.MayTakeOverLost(DetectorLabels.Person, T(0), T(0), DetectorLabels.Person, T(7.5), 1, T(8)));
    }

    [Fact]
    public void New_is_against_the_targets_last_frame_not_the_hosts_clock()
    {
        // The last matched frame was taken at 0.5 s and handled at 2 s; a track begun in a frame at 1 s is new, though it began before the handling.
        Assert.True(AutotrackTargets.MayTakeOverLost(DetectorLabels.Person, T(2), T(0.5), DetectorLabels.Person, T(1), 2, T(8)));
        Assert.False(AutotrackTargets.MayTakeOverLost(DetectorLabels.Person, T(2), T(1.5), DetectorLabels.Person, T(1), 2, T(8)));
    }

    [Fact]
    public void A_target_not_yet_lost_keeps_its_follow()
    {
        Assert.False(AutotrackTargets.MayTakeOverLost(DetectorLabels.Person, T(7.5), T(7.5), DetectorLabels.Person, T(7.6), 2, T(8)));
    }

    [Fact]
    public void A_vehicle_never_takes_a_lost_persons_follow_but_a_person_takes_a_lost_vehicles()
    {
        Assert.False(AutotrackTargets.MayTakeOverLost(DetectorLabels.Person, T(0), T(0), DetectorLabels.Vehicle, T(7.5), 2, T(8)));
        Assert.True(AutotrackTargets.MayTakeOverLost(DetectorLabels.Vehicle, T(0), T(0), DetectorLabels.Person, T(7.5), 2, T(8)));
    }

    [Fact]
    public void A_track_that_was_there_before_the_loss_does_not_take_the_follow()
    {
        // The known retake bug (a standing person near the lost path holding the follow) is not widened: a takeover needs a track new since the loss.
        Assert.False(AutotrackTargets.MayTakeOverLost(DetectorLabels.Person, T(2), T(2), DetectorLabels.Person, T(0), 2, T(8)));
        Assert.False(AutotrackTargets.MayTakeOverLost(DetectorLabels.Person, T(2), T(2), DetectorLabels.Person, null, 2, T(8)));
    }

    /// <summary>A box <paramref name="width"/> wide from <paramref name="top"/> to <paramref name="bottom"/>, centred at <paramref name="x"/>, labelled car.</summary>
    private static TargetSighting Car(double top, double bottom, DateTimeOffset at, double vy, double x = 0.5, double width = 0.28) =>
        new(7, DetectorLabels.Vehicle, new PictureBox(x - (width / 2), top, width, bottom - top), 0, vy, at);

    [Fact]
    public void A_shrinking_box_with_its_middle_still_sends_no_tilt()
    {
        // Dune 13:03 (2026-11-22): a box labelled car shrank from 0.80 to 0.66 tall about a middle that stayed at 0.50, and the tracker read 0.146 a second
        // up out of it. Led by it over the 1.7 s from a frame to the controller and the 0.6 s command delay, the aim went to 0.125 and the camera tilted up
        // past an object that had not moved. The velocity stays in the tracker's report a while after the box stops shrinking (its filter decays).
        var controller = new AutotrackController(Tuning);
        double[] heights = [0.80, 0.80, 0.80, 0.80, 0.75, 0.70, 0.66, 0.66, 0.66, 0.66, 0.66, 0.66];
        double[] vy = [0, 0, 0, 0, -0.06, -0.12, -0.146, -0.13, -0.11, -0.09, -0.07, -0.05];
        var sent = new List<AutotrackCommand>();
        for (int i = 0; i < heights.Length; i++)
        {
            double taken = 0.2 * i;
            if (controller.Next(Car(0.5 - (heights[i] / 2), 0.5 + (heights[i] / 2), T(taken), vy[i]), T(taken + 1.7)) is { } command)
            {
                sent.Add(command);
            }
        }

        Assert.DoesNotContain(sent, command => command is AutotrackVelocity { Tilt: not 0 });
    }

    [Fact]
    public void A_box_cut_off_at_the_top_reads_no_velocity_from_its_cut_edge()
    {
        // An object standing at the top of the picture, its box cut off there: the detector's top edge sits on the picture's end and the box's middle moves
        // with what of it shows, which the tracker reads as velocity. Its bottom edge stays put: no pace is used.
        var controller = new AutotrackController(Tuning);
        AutotrackPlan? plan = null;
        for (int i = 0; i < 8; i++)
        {
            double taken = 0.2 * i;
            controller.Next(Car(0, 0.40, T(taken), vy: -0.05), T(taken + 1.7));
            plan = controller.LastPlan;

            // As if each move never reached the camera: every sighting is then sent its own move, its plan showing the pace used.
            controller.Revert();
        }

        Assert.NotNull(plan);
        Assert.Equal(0, plan.PaceUp, 6);
    }

    [Fact]
    public void A_box_cut_off_at_the_top_is_held_to_the_velocity_of_the_edge_that_shows()
    {
        // Walking up out of the top at 0.05 a second, its bottom edge with it: a tracker reading 0.10 is held to what that edge shows.
        var controller = new AutotrackController(Tuning);
        AutotrackPlan? plan = null;
        for (int i = 0; i < 8; i++)
        {
            double taken = 0.2 * i;
            controller.Next(Car(0, 0.40 - (0.05 * taken), T(taken), vy: -0.10), T(taken + 1.7));
            plan = controller.LastPlan;
            controller.Revert();
        }

        Assert.NotNull(plan);
        Assert.Equal(0.05, plan.PaceUp, 3);
    }

    /// <summary>
    /// Feeds a walker at 5 fps for 1.4 s, its box from <paramref name="box"/> at each frame and the tracker's velocity <paramref name="vx"/>, <paramref name="vy"/>;
    /// each move is taken back (as if it never reached the camera), so every frame is sent its own move and the camera's motion never shifts the picture.
    /// Returns the last plan and the last box. The aim leads by 2.3 s: 1.7 s from the frame and the 0.6 s command delay (the move's own length and the rest
    /// of its cycle are led by in its length, not its aim).
    /// </summary>
    private static (AutotrackPlan Plan, PictureBox Box) Walk(Func<int, PictureBox> box, double vx, double vy)
    {
        var controller = new AutotrackController(Tuning);
        AutotrackPlan? plan = null;
        PictureBox last = default;
        for (int i = 0; i < 8; i++)
        {
            double taken = 0.2 * i;
            last = box(i);
            controller.Next(new TargetSighting(1, DetectorLabels.Person, last, vx, vy, T(taken)), T(taken + 1.7));
            plan = controller.LastPlan;
            controller.Revert();
        }

        return (Assert.IsType<AutotrackPlan>(plan), last);
    }

    [Fact]
    public void A_walker_coming_nearer_keeps_its_pace_and_lead()
    {
        // At 5 fps a person 5 m off walking nearer grows 0.034 a frame (its feet coming down, its head where it was) while it walks right. On the first fix
        // the size between two frames tripped the rule and zeroed both axes.
        (AutotrackPlan plan, PictureBox box) = Walk(i => new PictureBox(0.55 + (0.012 * i), 0.10, 0.20 + (0.011 * i), 0.40 + (0.034 * i)), 0.0875, 0.085);

        Assert.Equal(0.0875, plan.PaceRight, 1e-6);
        Assert.Equal(-0.085, plan.PaceUp, 3);
        Assert.Equal(box.CenterX + (0.0875 * 2.3), plan.AimX, 2);
    }

    [Fact]
    public void A_walkers_width_swinging_with_its_stride_keeps_its_pace_and_lead()
    {
        // The box's width swings between 0.08 and 0.14 with each stride while its middle walks right 0.06 a second.
        (AutotrackPlan plan, PictureBox box) = Walk(
            i =>
            {
                double width = i % 2 == 0 ? 0.08 : 0.14;
                return new PictureBox(0.72 + (0.012 * i) - (width / 2), 0.35, width, 0.30);
            },
            0.06,
            0);

        Assert.Equal(0.06, plan.PaceRight, 3);
        Assert.Equal(box.CenterX + (0.06 * 2.3), plan.AimX, 2);
    }

    [Fact]
    public void A_walker_going_away_keeps_its_pace_and_lead()
    {
        // Walking away up the picture: the box shrinks 0.03 a frame from its bottom, its middle going up 0.075 a second.
        (AutotrackPlan plan, PictureBox box) = Walk(i => new PictureBox(0.46, 0.10, 0.08, 0.60 - (0.03 * i)), 0, -0.075);

        Assert.Equal(0.075, plan.PaceUp, 3);
        Assert.Equal(box.CenterY - (0.075 * 2.3), plan.AimY, 2);
    }

    [Fact]
    public void Framing_by_the_edges_leads_the_box_no_further_than_the_box()
    {
        // A fast velocity over the long lead: unbounded the box would be led 1.15 right, off the picture. Held, its middle stays within the box as sighted
        // (the box the controller passes when it was not seen to move), so its edges are led no more than half a box.
        var box = new PictureBox(0.60, 0.40, 0.1, 0.2);
        var target = new TargetSighting(1, DetectorLabels.Vehicle, box, 0.5, -0.5, T(0));

        (double left, double top, double right, double bottom) = MotionPredictor.PredictBox(target, T(2.3), within: box);

        Assert.Equal(0.65, left, 9);
        Assert.Equal(0.75, right, 9);
        Assert.Equal(0.30, top, 9);
        Assert.Equal(0.50, bottom, 9);
    }

    [Theory]
    [InlineData(AutotrackAim.Centre)]
    [InlineData(AutotrackAim.HeadBody)]
    public void The_lead_never_takes_the_aim_out_of_the_box(AutotrackAim aim)
    {
        // A fast velocity over a long lead (1.7 s from the frame and the 0.6 s delay): unbounded it would aim 1.15 above the box's middle, off the picture.
        var controller = new AutotrackController(Tuning with { Aim = aim });
        var box = new PictureBox(0.70, 0.65, 0.1, 0.2);

        controller.Next(new TargetSighting(1, DetectorLabels.Person, box, -0.5, -0.5, T(0)), T(1.7));

        AutotrackPlan plan = Assert.IsType<AutotrackPlan>(controller.LastPlan);
        Assert.InRange(plan.AimX, box.Left - 1e-9, box.Left + box.Width + 1e-9);
        Assert.InRange(plan.AimY, box.Top - 1e-9, box.Top + box.Height + 1e-9);
    }

    [Fact]
    public void After_a_late_or_failed_command_a_box_older_than_a_command_delay_moves_nothing()
    {
        // Dune 13:03: a tilt down failed (the camera did not answer) and went out 2.5 s late on a box from before it. The next decision waits for a box
        // taken no earlier than one command delay before the answer.
        var controller = new AutotrackController(Tuning);
        Assert.NotNull(controller.Next(Person(0.5, 0.80, T(0)), T(1.7)));
        controller.Revert();
        controller.AnsweredLate(T(4.2));

        Assert.Null(controller.Next(Person(0.5, 0.80, T(2.5)), T(4.3)));
        Assert.NotNull(controller.Next(Person(0.5, 0.80, T(3.6)), T(5.3)));
    }
}
