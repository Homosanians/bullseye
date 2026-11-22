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
        Mode = AutotrackMoveKind.Continuous, Aim = AutotrackAim.Centre, PanSpeeds = Measured, TiltSpeeds = Measured, CommandDelay = TimeSpan.FromMilliseconds(600),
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
    /// <paramref name="turnShare"/> of what its speeds say: how many times the fast tilts or pans (0.6 and up) changed way, and where the person ended, for a
    /// person near the top walking up at each speed and one walking out sideways. Main (a1a6be6) at 1.25: 0, 3, 3, 0, 0 and 0 reversals, the person ending at
    /// 0.93 at 0.02 and 0.05; at 1.0: 0, 1, 2, 0, 0, 0; at 0.8: 0, 1, 2, 0, 0, 0. The guard chased the box as seen in frames older than the turn, past the
    /// aim that had already taken the turn away.
    /// </summary>
    [Theory]
    [InlineData(1.25, true, 0.00, 0, 0.41)]
    [InlineData(1.25, true, 0.02, 2, 0.43)]
    [InlineData(1.25, true, 0.05, 0, 0.42)]
    [InlineData(1.25, true, 0.08, 0, 0.43)]
    [InlineData(1.25, true, 0.10, 0, 0.44)]
    [InlineData(1.25, false, 0.06, 0, 0.57)]
    [InlineData(1.0, true, 0.00, 0, 0.35)]
    [InlineData(1.0, true, 0.02, 0, 0.35)]
    [InlineData(1.0, true, 0.05, 0, 0.37)]
    [InlineData(1.0, true, 0.08, 0, 0.37)]
    [InlineData(1.0, true, 0.10, 0, 0.38)]
    [InlineData(1.0, false, 0.06, 0, 0.62)]
    [InlineData(0.8, true, 0.00, 0, 0.42)]
    [InlineData(0.8, true, 0.02, 0, 0.38)]
    [InlineData(0.8, true, 0.05, 0, 0.42)]
    [InlineData(0.8, true, 0.08, 0, 0.39)]
    [InlineData(0.8, true, 0.10, 0, 0.40)]
    [InlineData(0.8, false, 0.06, 0, 0.60)]
    public void The_simulated_dune_camera_does_not_swing(double turnShare, bool upward, double speed, int reversals, double end)
    {
        var run = upward
            ? Loop(tilt: true, latency: 1.7, turnShare: turnShare, start: 0.12, pace: -speed, seconds: 12)
            : Loop(tilt: false, latency: 1.7, turnShare: turnShare, start: 0.8, pace: speed, seconds: 12);

        List<int> ways = [.. run.Commands.Select(c => c.Command).OfType<AutotrackVelocity>().Select(v => upward ? v.Tilt : v.Pan).Where(v => Math.Abs(v) >= 0.6).Select(Math.Sign)];
        Assert.Equal(reversals, ways.Zip(ways.Skip(1)).Count(pair => pair.First != pair.Second));
        Assert.Equal(end, run.Seen[^1], 2);
    }

    [Fact]
    public void The_logged_tilt_replayed_step_by_step_does_not_swing()
    {
        // Dune 01:30, step by step: the person near the top and still walking up a little, 1.7 s from a frame to the controller, and a camera that turns
        // a quarter more than its speeds say, its overshoot in the tracker's velocity. On main the tilt up overshot, a tilt down built on a sighting from
        // before it swung the camera back, and it went on swinging, the person ending at 0.80. One fast correction back is the overshoot's.
        var run = Loop(tilt: true, latency: 1.7, turnShare: 1.25, start: 0.12, pace: -0.03, seconds: 12);

        // The fast tilts (0.6 and up) only: a slow nudge of 0.2 once the person is in the dead zone is keeping pace, not a swing.
        List<int> ways = [.. run.Commands.Select(c => c.Command).OfType<AutotrackVelocity>().Where(v => Math.Abs(v.Tilt) >= 0.6).Select(v => Math.Sign(v.Tilt))];
        int reversals = ways.Zip(ways.Skip(1)).Count(pair => pair.First != pair.Second);
        Assert.True(ways.Count > 0 && ways[0] > 0, "the first tilt should go up to the person");
        Assert.True(reversals <= 1, $"{reversals} reversals: {string.Join(" ", ways)}");
        Assert.True(Math.Abs(run.Seen[^1] - 0.5) <= AutotrackFigures.DeadZone, $"the person ended at {run.Seen[^1]:F3}");
    }

    [Fact]
    public void A_box_seen_moving_out_in_frames_older_than_the_turn_is_crept_toward_not_chased()
    {
        var controller = new AutotrackController(Tuning);

        // Frames every 0.2 s, 1.7 s late, of a person at the top walking up 0.02 a second: none shows the tilt up sent at 1.7 s and 2.3 s (it reaches the
        // camera at 2.3 s). From 2.7 s the aim, the box carried by that tilt, is inside; the box as seen is still out and moving out. On main the guard sent
        // tilt 0.6 on it at 2.9 s, the camera ran on past the person, and a tilt down swung it back. Now the camera creeps up at the slowest speed.
        var later = new List<AutotrackVelocity>();
        for (int i = 0; i <= 6; i++)
        {
            double now = 1.7 + (0.2 * i);
            double taken = now - 1.7;
            AutotrackCommand? sent = controller.Next(Person(0.5, 0.12 - (0.02 * taken), T(taken), vy: -0.02), T(now));
            if (now > 2.6 && sent is AutotrackVelocity velocity)
            {
                later.Add(velocity);
            }
        }

        Assert.NotEmpty(later);
        Assert.All(later, velocity => Assert.True(velocity.Tilt > 0 && velocity.Tilt < 0.6, $"tilt {velocity.Tilt}"));
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(0.8)]
    public void A_camera_that_reports_no_position_is_kept_turning_while_its_frames_lag(double turnShare)
    {
        // A Fence-like camera: no position read, so no room, no ends and no zoom level for the controller. A person walking out sideways, frames 1.7 s late:
        // the camera never stands still for want of a move, and the person ends in the dead zone.
        var run = Loop(tilt: false, latency: 1.7, turnShare: turnShare, start: 0.8, pace: 0.06, seconds: 12);

        Assert.True(run.Still < 0.5, $"stood still {run.Still:F1} s");
        Assert.True(Math.Abs(run.Seen[^1] - 0.5) <= AutotrackFigures.DeadZone, $"the person ended at {run.Seen[^1]:F3}");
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
}
