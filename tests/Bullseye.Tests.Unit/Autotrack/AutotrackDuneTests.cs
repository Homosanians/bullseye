using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Autotrack;

/// <summary>
/// The Dune follow (2026-11-22): a Dahua PTZ in continuous mode, aim centre. A full speed tilt up of 0.6, planned to move the picture by 0.327, moved it
/// about 0.41; the next command was built from a sighting about 1.7 s old led by its age and the 0.6 s command delay, and sent tilt down 0.6, which arrived
/// with the person back at the top; later a tilt 1 went out on a box the tracker had not matched. Then the follow of track 33, unseen, kept a new person out.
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

    [Fact]
    public void No_move_is_built_on_a_sighting_taken_before_the_last_move_took_effect()
    {
        var controller = new AutotrackController(Tuning);

        // The person at the top, seen 1.7 s ago: tilt up 0.6, in effect at 2.3 s.
        Assert.Equal(0.6, Assert.IsType<AutotrackVelocity>(controller.Next(Person(0.5, 0.17, T(0)), T(1.7))).Tilt);

        // A sighting taken at 0.7 s, before the tilt reached the camera, its velocity already down: on main, carried by the tilt planned and led by 2.3 s of
        // that velocity, it read the person far below the middle and sent tilt down 0.6. Now the tilt up under way is only kept alive as it is.
        Assert.Equal(new AutotrackVelocity(0, 0.6, AutotrackFigures.ContinuousTimeout), controller.Next(Person(0.5, 0.15, T(0.7), vy: 0.13), T(2.4)));

        // Once a sighting taken after the tilt took effect comes, the camera acts on it.
        Assert.NotNull(controller.Next(Person(0.5, 0.75, T(2.4)), T(3.1)));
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

    [Fact]
    public void With_a_long_pipeline_a_walker_is_followed_without_the_move_running_out_between_sightings()
    {
        // PR 377 review: 1.7 s from a frame to the controller. The gate kept every sighting from the keep-alive, so each move ran out a second after it took
        // effect and the camera stood still until a fresh sighting came.
        var run = Loop(tilt: false, latency: 1.7, turnShare: 1, start: 0.8, pace: 0.15, seconds: 12);

        Assert.True(run.Still < 0.3, $"a move ran out and the camera stood still {run.Still:F1} s");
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
    public void A_stale_sighting_inside_the_dead_zone_zooms_nothing()
    {
        // PR 377 review: a move ran out, and a sighting from before it took effect, inside the dead zone once carried by the move, reached the zoom.
        var controller = new AutotrackController(Tuning with { Zoom = true });
        controller.ReadZoom(0.3, settled: false);
        var small = new TargetSighting(33, DetectorLabels.Person, new PictureBox(0.78, 0.45, 0.04, 0.1), 0, 0, T(0));
        Assert.IsType<AutotrackVelocity>(controller.Next(small, T(0)));

        // Taken at 0.5 s (the pan took effect at 0.6 s), handled at 1.7 s with the pan over: carried by the pan it reads inside.
        Assert.Null(controller.Next(small with { Box = small.Box with { Left = 0.81 }, At = T(0.5) }, T(1.7)));
    }

    [Theory]
    [InlineData(1.7, 0.67)]
    [InlineData(0.2, 0.56)]
    public void The_lead_by_the_targets_own_velocity_is_its_age_or_the_command_delay_never_both(double age, double aimY)
    {
        var controller = new AutotrackController(Tuning);

        // Out to the right and moving down 0.1 a second. 1.7 s old, as logged: led 1.7 s, not 2.3 s. 0.2 s old: led the command delay, 0.6 s, not 0.8 s.
        Assert.IsType<AutotrackVelocity>(controller.Next(Person(0.8, 0.5, T(0), vy: 0.1), T(age)));

        Assert.Equal(aimY, controller.LastPlan!.AimY, 3);
    }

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
    /// The Dune's tilt: the person standing at the top, tilt up 0.6 planned to move the picture 0.327; once the camera is still the box is
    /// <paramref name="moved"/> lower; then the person back at the top. Returns the turn the second tilt up plans.
    /// </summary>
    private static double SecondTilt(double moved, double firstVy = 0)
    {
        var controller = new AutotrackController(Tuning);
        Assert.Equal(0.6, Assert.IsType<AutotrackVelocity>(controller.Next(Person(0.5, 0.173, T(0), firstVy), T(0))).Tilt);
        Assert.Equal(0.327, controller.LastPlan!.PlannedUp, 3);

        controller.Next(Person(0.5, 0.173 + moved, T(1.7)), T(1.8));

        Assert.IsType<AutotrackVelocity>(controller.Next(Person(0.5, 0.17, T(3.0)), T(3.0)));
        return controller.LastPlan!.PlannedUp;
    }

    [Fact]
    public void A_camera_that_turns_more_than_its_speeds_say_is_then_planned_closer_to_what_it_turns()
    {
        // 0.41 for 0.327: the figure goes halfway there, in proportion (0.327 times the root of 0.41 / 0.327).
        Assert.Equal(0.366, SecondTilt(0.41), 3);
    }

    [Fact]
    public void One_reading_moves_the_turn_only_so_far()
    {
        // A box 0.8 lower (a person who walked off as well) reads as at most twice the turn, and the figure goes halfway: 0.327 times the root of 2.
        Assert.Equal(0.462, SecondTilt(0.8), 3);
    }

    [Fact]
    public void A_walking_target_teaches_nothing_of_the_turn()
    {
        // Walking up when the tilt was sent: the box's shift is the walk's as much as the camera's.
        Assert.Equal(0.327, SecondTilt(0.41, firstVy: -0.04), 3);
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
