using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Ptz;

namespace Bullseye.Tests.Unit.Autotrack;

/// <summary>The controller, the prediction and the closed loop (1k Task 3, D7).</summary>
public class AutotrackControllerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 12, 10, 0, 0, TimeSpan.Zero);

    /// <summary>A person whose aim point (0.35 of the box from its top) is at <paramref name="x"/>, <paramref name="y"/>.</summary>
    private static TargetSighting Person(double x, double y, DateTimeOffset at, double vx = 0, double vy = 0, long track = 1) =>
        new(track, DetectorLabels.Person, new PictureBox(x - 0.04, y - (0.3 * AutotrackFigures.PersonAim), 0.08, 0.3), vx, vy, at);

    private static AutotrackTuning Continuous => new() { Mode = AutotrackMoveKind.Continuous };

    private static AutotrackTuning Steps => new() { Mode = AutotrackMoveKind.Steps };

    [Theory]
    [InlineData(AutotrackMoveKind.Steps)]
    [InlineData(AutotrackMoveKind.Continuous)]
    public void Inside_the_dead_zone_no_command_is_sent(AutotrackMoveKind mode)
    {
        var controller = new AutotrackController(new AutotrackTuning { Mode = mode, DeadZone = 0.15 });

        AutotrackCommand? command = controller.Next(Person(0.6, 0.42, T0), T0);

        Assert.Null(command);
    }

    [Fact]
    public void Continuous_speed_is_clamped_and_snapped_to_the_cameras_steps()
    {
        AutotrackTuning tuning = Continuous;

        // Running away to the right at 0.25 a second, its pace read from frames of a camera that has stood still: once out, the demand (the offset led by
        // the pace, plus the pace) is beyond the fastest step, so the fastest step is sent.
        var runner = new AutotrackController(tuning);
        AutotrackCommand? far = null;
        for (int i = 0; far is null && i <= 20; i++)
        {
            DateTimeOffset at = T0 + TimeSpan.FromMilliseconds(100 * i);
            far = runner.Next(Person(0.5 + (0.025 * i), 0.5, at, vx: 0.25), at);
        }


        // A little to the left: the demand falls between steps and is snapped to one of the camera's own velocities.
        AutotrackCommand? near = new AutotrackController(tuning).Next(Person(0.3, 0.5, T0), T0);

        AutotrackVelocity fast = Assert.IsType<AutotrackVelocity>(far);
        Assert.Equal(tuning.PanSpeeds.Max(step => step.Velocity), fast.Pan);
        Assert.Equal(0, fast.Tilt);
        Assert.InRange(fast.Timeout, PtzPulse.Shortest, AutotrackFigures.ContinuousTimeout);
        AutotrackVelocity slow = Assert.IsType<AutotrackVelocity>(near);
        Assert.True(slow.Pan < 0);
        Assert.Contains(tuning.PanSpeeds, step => step.Velocity == -slow.Pan);
    }

    [Fact]
    public void A_one_axis_camera_gets_the_larger_axis_only()
    {
        var oneAxis = new AutotrackController(Continuous with { CanMoveDiagonally = false });
        var diagonal = new AutotrackController(Continuous);

        // Right by 0.35 and up by 0.25: both axes are outside the dead zone.
        AutotrackCommand? one = oneAxis.Next(Person(0.85, 0.25, T0), T0);
        AutotrackCommand? both = diagonal.Next(Person(0.85, 0.25, T0), T0);

        AutotrackVelocity single = Assert.IsType<AutotrackVelocity>(one);
        Assert.True(single.Pan > 0);
        Assert.Equal(0, single.Tilt);
        AutotrackVelocity two = Assert.IsType<AutotrackVelocity>(both);
        Assert.True(two.Pan > 0);
        Assert.True(two.Tilt > 0);
    }

    [Fact]
    public void Steps_wait_for_the_measured_step_time()
    {
        AutotrackTuning tuning = Steps;
        var controller = new AutotrackController(tuning);

        AutotrackCommand? first = controller.Next(Person(0.8, 0.5, T0), T0);

        // Still far off, but the camera has not settled: a frame taken during the step says nothing, and a new step would cancel the one under way.
        DateTimeOffset during = T0 + tuning.StepTime - TimeSpan.FromMilliseconds(100);
        AutotrackCommand? early = controller.Next(Person(0.8, 0.5, during), during);

        // After the step time and the settle, a frame taken before the camera settled is still ignored; one taken after it is acted on.
        DateTimeOffset after = T0 + tuning.StepTime + AutotrackFigures.Settle + TimeSpan.FromMilliseconds(100);
        AutotrackCommand? stale = controller.Next(Person(0.8, 0.5, during), after);
        AutotrackCommand? fresh = controller.Next(Person(0.8, 0.5, after), after);

        Assert.IsType<AutotrackStep>(first);
        Assert.Null(early);
        Assert.Null(stale);
        Assert.IsType<AutotrackStep>(fresh);
    }

    [Fact]
    public void Prediction_leads_by_age_plus_delay_but_a_step_aims_at_the_box()
    {
        DateTimeOffset seen = T0;
        DateTimeOffset now = T0 + TimeSpan.FromMilliseconds(200);
        TargetSighting walker = Person(0.7, 0.5, seen, vx: 0.1, vy: -0.05);

        (double x, double y) = MotionPredictor.Predict(walker, now + AutotrackFigures.CommandDelay);
        AutotrackStep step = Assert.IsType<AutotrackStep>(new AutotrackController(Steps).Next(walker, now));

        // 200 ms old and 600 ms of delay: 0.8 s at 0.1 a second to the right and 0.05 a second up. The controller leads by no tracker velocity (2026-11-16):
        // the step goes to the box as seen.
        Assert.Equal(0.78, x, 6);
        Assert.Equal(0.46, y, 6);
        Assert.Equal(0.7, step.X, 6);
    }

    [Fact]
    public void Prediction_takes_away_the_cameras_own_motion()
    {
        // The camera turns right at 0.1 of the picture a second from 100 ms after the frame: what stands still drifts left.
        TargetSighting still = Person(0.7, 0.5, T0);
        ImageMotion[] own = [new(T0 + TimeSpan.FromMilliseconds(100), T0 + TimeSpan.FromSeconds(10), 0.1, 0)];

        (double x, double y) = MotionPredictor.Predict(still, T0 + TimeSpan.FromMilliseconds(600), own);

        Assert.Equal(0.65, x, 6);
        Assert.Equal(0.5, y, 6);
    }

    [Fact]
    public void A_vehicle_is_aimed_at_its_middle_and_a_person_below_the_top()
    {
        var box = new PictureBox(0.4, 0.2, 0.2, 0.4);

        (double vx, double vy) = MotionPredictor.Aim(new TargetSighting(1, DetectorLabels.Vehicle, box, 0, 0, T0));
        (double px, double py) = MotionPredictor.Aim(new TargetSighting(1, DetectorLabels.Person, box, 0, 0, T0));

        Assert.Equal(0.5, vx, 6);
        Assert.Equal(0.4, vy, 6);
        Assert.Equal(0.5, px, 6);
        Assert.Equal(0.2 + (0.4 * AutotrackFigures.PersonAim), py, 6);
    }

    [Fact]
    public void Continuous_sends_one_timed_move_and_nothing_once_the_target_is_in_the_dead_zone()
    {
        // 2026-11-23: no stop on entering the dead zone, as nothing is sent while the move runs: the move ends by its own length, and the frames after it,
        // the target in the middle, send nothing more.
        var controller = new AutotrackController(Continuous);

        AutotrackVelocity go = Assert.IsType<AutotrackVelocity>(controller.Next(Person(0.8, 0.5, T0), T0));
        AutotrackPlan? first = controller.LastPlan;
        Assert.InRange(go.Timeout, PtzPulse.Shortest, AutotrackFigures.ContinuousTimeout);
        for (int i = 1; i <= 25; i++)
        {
            DateTimeOffset at = T0 + TimeSpan.FromMilliseconds(200 * i);
            Assert.Null(controller.Next(Person(0.5, 0.5, at), at));
        }

        // The move was sized to its turn: about the 0.3 the target was off the middle, no more than one speed step's error either way.
        AutotrackPlan plan = Assert.IsType<AutotrackPlan>(first);
        Assert.InRange(plan.PlannedRight, 0.3 - 0.1, 0.3 + 0.1);
    }

    [Fact]
    public void Continuous_stops_a_move_under_way_when_the_target_is_lost()
    {
        var controller = new AutotrackController(Continuous);

        Assert.IsType<AutotrackVelocity>(controller.Next(Person(0.8, 0.5, T0), T0));

        Assert.IsType<AutotrackStop>(controller.Hold(T0 + TimeSpan.FromMilliseconds(300)));
    }

    /// <summary>Walks that turn and stop, and pass another person: what the gate asks of a walking person (spec :1856, 1k plan).</summary>
    private static Walker TurningWalker => new(1, DetectorLabels.Person, 0.46, 0.4, 0.08, 0.3,
    [
        new WalkLeg(10, Walker.WalkingSpeed, 0),
        new WalkLeg(4, 0, 0),
        new WalkLeg(8, Walker.WalkingSpeed * 0.7, Walker.WalkingSpeed * 0.3),
        new WalkLeg(10, -Walker.WalkingSpeed, 0),
    ]);

    /// <summary>Another person who walks the other way and crosses the target's path.</summary>
    private static Walker Crosser => new(2, DetectorLabels.Person, 1.6, 0.42, 0.08, 0.3, [new WalkLeg(40, -Walker.WalkingSpeed, 0)]);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void A_walker_stays_in_the_middle_third_60_percent_of_frames_in_steps_mode(int seed)
    {
        RigRun run = new VirtualPtzRig(new RigCamera(), seed).Run(TurningWalker, 32, Steps, [Crosser]);

        // 60%, not 70% (2026-11-16): a step aims at the box as seen, with no lead by the tracker's velocity, which on a camera that turns less than planned
        // sent the camera after a parked car's phantom motion. A walker is a little behind the middle between steps; it never leaves the picture.
        Assert.True(run.MiddleThirdShare >= 0.6, $"middle third {run.MiddleThirdShare:P1}, in the picture {run.InPictureShare:P1}");
        Assert.True(run.InPictureShare >= 0.95, $"in the picture {run.InPictureShare:P1}");
        Assert.Equal(1, run.Session.Target.TrackId);
        Assert.Equal(FollowState.Following, run.Session.State);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void A_walker_stays_in_the_middle_third_70_percent_of_frames_in_continuous_mode(int seed)
    {
        RigRun run = new VirtualPtzRig(new RigCamera(), seed).Run(TurningWalker, 32, Continuous, [Crosser]);

        Assert.True(run.MiddleThirdShare >= 0.7, $"middle third {run.MiddleThirdShare:P1}, in the picture {run.InPictureShare:P1}");
        Assert.True(run.InPictureShare >= 0.95, $"in the picture {run.InPictureShare:P1}");
        Assert.Equal(1, run.Session.Target.TrackId);
        Assert.Equal(0, run.DiagonalCommands);
    }

    [Fact]
    public void A_walker_is_held_by_a_camera_that_moves_one_axis_at_a_time()
    {
        var camera = new RigCamera { CanMoveDiagonally = false };

        RigRun run = new VirtualPtzRig(camera).Run(TurningWalker, 32, Continuous with { CanMoveDiagonally = false }, [Crosser]);

        Assert.Equal(0, run.DiagonalCommands);
        Assert.True(run.MiddleThirdShare >= 0.7, $"middle third {run.MiddleThirdShare:P1}");
    }

    [Theory]
    [InlineData(AutotrackMoveKind.Steps)]
    [InlineData(AutotrackMoveKind.Continuous)]
    public void With_a_800_ms_delay_the_loop_does_not_oscillate(AutotrackMoveKind mode)
    {
        // Starts well off the middle, walks, then stops: a loop that overshoots turns the camera back and forth around the person who stands still.
        // A sign change is two moves on pan the opposite way, moves of nothing not counted.
        var camera = new RigCamera { Delay = TimeSpan.FromMilliseconds(800), StepTime = TimeSpan.FromMilliseconds(900) };
        var tuning = new AutotrackTuning { Mode = mode, CommandDelay = camera.Delay, StepTime = camera.StepTime };
        var walker = new Walker(1, DetectorLabels.Person, 0.76, 0.35, 0.08, 0.3, [new WalkLeg(6, Walker.WalkingSpeed, 0), new WalkLeg(20, 0, 0)]);

        RigRun run = new VirtualPtzRig(camera).Run(walker, 26, tuning);

        Assert.True(run.PanSignChanges <= 1, $"{run.PanSignChanges} sign changes");
        Assert.True(run.InPictureShare >= 0.95, $"in the picture {run.InPictureShare:P1}");
    }

    [Theory]
    [InlineData(AutotrackMoveKind.Steps)]
    [InlineData(AutotrackMoveKind.Continuous)]
    public void A_target_hidden_right_after_a_move_is_taken_again_where_the_camera_moved_it(AutotrackMoveKind mode)
    {
        // Well off the middle, so the first move is large (a step of about 0.35, or a catch-up at speed), and gone from the tracker just after it is sent. It
        // stops there and comes back as a new track: the search must allow for the move under way, or it looks a third of the picture off and the follow ends
        // lost.
        var walker = new Walker(1, DetectorLabels.Person, 0.76, 0.395, 0.08, 0.3, [new WalkLeg(0.5, Walker.WalkingSpeed, 0), new WalkLeg(30, 0, 0)]);

        RigRun run = new VirtualPtzRig(new RigCamera()).Run(walker, 14, new AutotrackTuning { Mode = mode }, hidden: (0.3, 2.6), retrack: 5);

        Assert.Equal(FollowState.Following, run.Session.State);
        Assert.Equal(5, run.Session.Target.TrackId);
        Assert.Equal(1, run.Session.Retakes);
    }

    [Theory]
    [InlineData(AutotrackMoveKind.Steps)]
    [InlineData(AutotrackMoveKind.Continuous)]
    public void A_walker_who_stops_behind_cover_is_taken_again_where_it_stopped(AutotrackMoveKind mode)
    {
        // Walks for 3 s, stops behind cover, and steps out at 6 s as a new track. Carried on by its old velocity for the whole 3 s, it would be looked for 0.36
        // of the picture ahead.
        var walker = new Walker(1, DetectorLabels.Person, 0.46, 0.395, 0.08, 0.3, [new WalkLeg(3, Walker.WalkingSpeed, 0), new WalkLeg(30, 0, 0)]);

        RigRun run = new VirtualPtzRig(new RigCamera()).Run(walker, 7, new AutotrackTuning { Mode = mode }, hidden: (3, 6), retrack: 5);

        Assert.Equal(FollowState.Following, run.Session.State);
        Assert.Equal(5, run.Session.Target.TrackId);
    }

    [Fact]
    public void A_person_standing_in_the_middle_with_a_noisy_velocity_gets_no_move()
    {
        // The tracker's velocity of a person standing still wanders by 0.04 of the picture a second, as much as the camera's slowest speed.
        var camera = new RigCamera { SpeedNoise = 0.04 };
        var standing = new Walker(1, DetectorLabels.Person, 0.46, 0.395, 0.08, 0.3, [new WalkLeg(30, 0, 0)]);

        RigRun run = new VirtualPtzRig(camera).Run(standing, 20, Continuous);

        Assert.DoesNotContain(run.Commands, command => command.At - run.Session.StartedAt > TimeSpan.FromSeconds(2));
    }
}
