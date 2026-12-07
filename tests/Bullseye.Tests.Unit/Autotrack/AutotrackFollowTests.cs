using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Autotrack;

namespace Bullseye.Tests.Unit.Autotrack;

/// <summary>The service's loop core: the wire both ways, the sign of the image motion, the tuning from the measurement, the ends of the range.</summary>
public class AutotrackFollowTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 14, 10, 0, 0, TimeSpan.Zero);

    private static AutotrackTuning Continuous => new() { Mode = AutotrackMoveKind.Continuous };

    /// <summary>A person's box whose aim point (0.35 of it from its top) is at <paramref name="x"/>, <paramref name="y"/>.</summary>
    private static FrameBox PersonAt(double x, double y) =>
        new() { X1 = (float)(x - 0.04), Y1 = (float)(y - 0.105), X2 = (float)(x + 0.04), Y2 = (float)(y + 0.195) };

    private static AutotrackFollow Follow(AutotrackTuning tuning, double x = 0.5, double y = 0.5, DateTimeOffset? started = null) =>
        new("gate", new FollowReply { TrackId = "gate:7", Label = DetectorLabels.Person, Box = PersonAt(x, y) }, started ?? T0, tuning, FollowLimits.Default, AutotrackStarter.Person("u1", "Usera"));

    private static TargetBox Box(double x, double y, DateTimeOffset at, bool matched = true, bool lost = false, string reason = "", string track = "gate:7") =>
        new() { CameraId = "gate", TrackId = track, Box = PersonAt(x, y), AtUnixMs = at.ToUnixTimeMilliseconds(), Matched = matched, Lost = lost, Reason = reason };

    [Fact]
    public void A_planned_pan_right_shifts_a_standing_box_left_and_a_tilt_up_shifts_it_down()
    {
        AutotrackFollow follow = Follow(Continuous);
        DateTimeOffset at = T0 + TimeSpan.FromMilliseconds(200);

        // The target far to the right and high: the camera pans right and tilts up.
        AutotrackDecision decision = follow.Target(Box(0.9, 0.25, at), at);

        AutotrackVelocity velocity = Assert.IsType<AutotrackVelocity>(decision.Command);
        Assert.True(velocity.Pan > 0);
        Assert.True(velocity.Tilt > 0);
        PtzMotionSegment segment = Assert.Single(decision.Motion!.Segments);
        Assert.True(segment.DxPerS < 0, "a pan right moves the picture left");
        Assert.True(segment.DyPerS > 0, "a tilt up moves the picture down");
        Assert.Equal((at + follow.Tuning.CommandDelay).ToUnixTimeMilliseconds(), segment.FromUnixMs);

        // The AI host's own plan, given these segments, moves a box that stands still in the scene to the left and down.
        var plan = new MotionPlan();
        plan.Set([.. decision.Motion.Segments.Select(s => new MotionSegment(DateTimeOffset.FromUnixTimeMilliseconds(s.FromUnixMs), DateTimeOffset.FromUnixTimeMilliseconds(s.ToUnixMs), s.DxPerS, s.DyPerS, s.ScalePerS))]);
        MotionShift shift = plan.Integral(at, at + TimeSpan.FromSeconds(1.5));
        Assert.True(shift.Dx < 0);
        Assert.True(shift.Dy > 0);
    }

    [Fact]
    public void A_step_to_the_right_plans_the_picture_moving_left_over_the_step_time()
    {
        AutotrackFollow follow = Follow(new AutotrackTuning { Mode = AutotrackMoveKind.Steps });

        AutotrackDecision decision = follow.Target(Box(0.85, 0.5, T0), T0);

        AutotrackStep step = Assert.IsType<AutotrackStep>(decision.Command);
        Assert.Equal(0.85, step.X, 3);
        PtzMotionSegment segment = Assert.Single(decision.Motion!.Segments);
        Assert.True(segment.DxPerS < 0);
        Assert.Equal(0, segment.DyPerS);
        Assert.Equal((T0 + follow.Tuning.StepTime).ToUnixTimeMilliseconds(), segment.ToUnixMs);
    }

    [Fact]
    public void A_stop_cuts_the_plan_where_it_takes_effect()
    {
        AutotrackFollow follow = Follow(Continuous);
        follow.Target(Box(0.9, 0.5, T0), T0);

        // Not seen for over a second: the target is lost and the camera holds, its move still under way (a short one since 2026-11-23, sized to its turn).
        DateTimeOffset later = T0 + TimeSpan.FromSeconds(1.05);
        AutotrackDecision held = follow.Tick(later);

        Assert.Equal(FollowState.Lost, held.State);
        Assert.IsType<AutotrackStop>(held.Command);
        PtzMotionSegment cut = Assert.Single(held.Motion!.Segments);
        Assert.Equal(cut.FromUnixMs, cut.ToUnixMs);
        Assert.Equal((later + follow.Tuning.CommandDelay).ToUnixTimeMilliseconds(), cut.FromUnixMs);
        Assert.True(held.Retake);
    }

    [Fact]
    public void An_ended_track_starts_the_lost_window_and_a_follow_given_up_on_the_ai_host_ends()
    {
        AutotrackFollow follow = Follow(Continuous);

        AutotrackDecision ended = follow.Target(Box(0.5, 0.5, T0, matched: false, lost: true, reason: AutotrackFollow.LostReasons.Ended), T0 + TimeSpan.FromSeconds(1.5));
        AutotrackDecision replaced = follow.Target(Box(0.5, 0.5, T0, lost: true, reason: AutotrackFollow.LostReasons.Replaced), T0 + TimeSpan.FromSeconds(1.6));
        AutotrackDecision other = follow.Target(Box(0.9, 0.5, T0, track: "gate:9"), T0 + TimeSpan.FromSeconds(1.7));
        AutotrackDecision undone = follow.Target(Box(0.5, 0.5, T0, lost: true, reason: AutotrackFollow.LostReasons.Undone), T0 + TimeSpan.FromSeconds(1.8));

        Assert.Equal(FollowState.Lost, ended.State);
        Assert.False(replaced.AiEnded);
        Assert.Null(other.Command);
        Assert.True(undone.AiEnded);
    }

    [Fact]
    public void A_late_lost_box_of_the_follow_before_does_not_end_a_new_follow_of_the_same_track()
    {
        // The follow before was stopped at T0 + 1.9 s; a click at T0 + 2 s picks the same object, which keeps its track id on the AI host.
        DateTimeOffset started = T0 + TimeSpan.FromSeconds(2);
        AutotrackFollow follow = Follow(Continuous, started: started);
        DateTimeOffset stoppedAt = started - TimeSpan.FromMilliseconds(100);

        AutotrackDecision stopped = follow.Target(Box(0.5, 0.5, stoppedAt, matched: false, lost: true, reason: AutotrackFollow.LostReasons.Stopped), started + TimeSpan.FromMilliseconds(50));
        AutotrackDecision undone = follow.Target(Box(0.5, 0.5, stoppedAt, matched: false, lost: true, reason: AutotrackFollow.LostReasons.Undone), started + TimeSpan.FromMilliseconds(60));

        Assert.False(stopped.AiEnded);
        Assert.False(undone.AiEnded);
        Assert.Equal(FollowState.Following, undone.State);

        // The new follow's own stop, stamped after it started, still ends it.
        DateTimeOffset later = started + TimeSpan.FromMilliseconds(300);
        Assert.True(follow.Target(Box(0.5, 0.5, later, matched: false, lost: true, reason: AutotrackFollow.LostReasons.Stopped), later).AiEnded);
    }

    [Fact]
    public void A_new_pick_near_the_lost_targets_path_is_taken_and_one_far_off_is_not()
    {
        AutotrackFollow follow = Follow(Continuous);
        DateTimeOffset lost = T0 + TimeSpan.FromSeconds(1.5);
        follow.Tick(lost);

        bool far = follow.Offer(new FollowReply { TrackId = "gate:8", Label = DetectorLabels.Person, Box = PersonAt(0.95, 0.9) }, lost);
        bool near = follow.Offer(new FollowReply { TrackId = "gate:9", Label = DetectorLabels.Person, Box = PersonAt(0.52, 0.5) }, lost);

        Assert.False(far);
        Assert.True(near);
        Assert.Equal("gate:9", follow.TrackId);
        Assert.Equal(1, follow.Session.Retakes);
        Assert.Equal(FollowState.Following, follow.Session.State);
    }

    [Fact]
    public void A_pick_of_a_standing_track_already_there_is_not_taken_and_one_begun_since_is()
    {
        AutotrackFollow follow = Follow(Continuous);
        DateTimeOffset lost = T0 + TimeSpan.FromSeconds(1.5);
        follow.Tick(lost);

        bool parked = follow.Offer(new FollowReply
        {
            TrackId = "gate:8",
            Label = DetectorLabels.Person,
            Box = PersonAt(0.52, 0.5),
            Unmoved = true,
            StartUnixMs = (T0 - TimeSpan.FromMinutes(5)).ToUnixTimeMilliseconds(),
        }, lost);
        bool fresh = follow.Offer(new FollowReply
        {
            TrackId = "gate:9",
            Label = DetectorLabels.Person,
            Box = PersonAt(0.52, 0.5),
            Unmoved = true,
            StartUnixMs = (T0 + TimeSpan.FromSeconds(1)).ToUnixTimeMilliseconds(),
        }, lost);

        Assert.False(parked);
        Assert.True(fresh);
        Assert.Equal("gate:9", follow.TrackId);
    }

    [Theory]
    [InlineData(AutotrackMoveKind.Steps)]
    [InlineData(AutotrackMoveKind.Continuous)]
    public void The_rig_holds_a_walker_driving_AutotrackFollow_with_the_wire_in_and_out(AutotrackMoveKind mode)
    {
        var walker = new Walker(1, DetectorLabels.Person, 0.46, 0.4, 0.08, 0.3, [new WalkLeg(10, Walker.WalkingSpeed, 0), new WalkLeg(4, 0, 0), new WalkLeg(10, -Walker.WalkingSpeed, 0.02), new WalkLeg(10, 0, 0)]);
        var motions = new List<(AutotrackCommand Command, PtzMotion Motion)>();

        RigRun run = new VirtualPtzRig(new RigCamera()).RunThroughFollow(walker, 32, new AutotrackTuning { Mode = mode }, motions);

        // 65% in steps, not 70% (2026-11-16): a step aims at the box as seen, with no lead by the tracker's velocity, which on a camera that turns less than planned
        // sent the camera after a parked car's phantom motion. A walker is a little behind the middle between steps; it never leaves the picture.
        Assert.True(run.MiddleThirdShare >= (mode == AutotrackMoveKind.Steps ? 0.65 : 0.7), $"middle third {run.MiddleThirdShare:P1}, in the picture {run.InPictureShare:P1}");
        Assert.True(run.InPictureShare >= 0.95, $"in the picture {run.InPictureShare:P1}");
        Assert.Equal(FollowState.Following, run.Session.State);
        Assert.NotEmpty(motions);

        // Every move went with its image motion, the picture moving against the camera.
        foreach ((AutotrackCommand command, PtzMotion motion) in motions)
        {
            Assert.NotEmpty(motion.Segments);
            double pan = command switch
            {
                AutotrackVelocity velocity => velocity.Pan,
                AutotrackStep step => step.X - 0.5,
                _ => 0,
            };
            Assert.All(motion.Segments, segment => Assert.True(pan == 0 || segment.DxPerS == 0 || Math.Sign(segment.DxPerS) == -Math.Sign(pan)));
        }
    }

    [Theory]
    [InlineData(AutotrackMoveKind.Steps)]
    [InlineData(AutotrackMoveKind.Continuous)]
    public void The_rig_holds_a_walker_whose_follow_a_filter_started_as_they_entered_its_zone(AutotrackMoveKind mode)
    {
        // Nobody at Live; the follow starts once the walker's box is in the zone (the right of the home picture), by its track id.
        var walker = new Walker(1, DetectorLabels.Person, 0.3, 0.4, 0.08, 0.3, [new WalkLeg(12, Walker.WalkingSpeed, 0), new WalkLeg(4, 0, 0), new WalkLeg(12, -Walker.WalkingSpeed, 0.02)]);
        var motions = new List<(AutotrackCommand Command, PtzMotion Motion)>();
        TargetBox? started = null;

        RigRun run = new VirtualPtzRig(new RigCamera()).RunThroughFollow(walker, 30, new AutotrackTuning { Mode = mode }, motions, box =>
        {
            bool inZone = (box.Box.X1 + box.Box.X2) / 2 >= 0.55;
            started ??= inZone ? box : null;
            return inZone;
        });

        Assert.NotNull(started);
        Assert.Equal(FollowState.Following, run.Session.State);
        Assert.NotEmpty(motions);
        Assert.True(run.InPictureShare >= 0.95, $"in the picture {run.InPictureShare:P1}");
        Assert.True(run.MiddleThirdShare >= 0.6, $"middle third {run.MiddleThirdShare:P1} (counted from before the walker reached the zone)");
    }

    [Fact]
    public void Measured_speeds_follow_swapped_axes_and_continuous_without_a_table_falls_back_to_steps()
    {
        var response = new PtzResponse
        {
            PanRates = [new AxisRate(0.5, 0.2), new AxisRate(1, 0.5)],
            TiltRates = [new AxisRate(0.5, 0.1), new AxisRate(1, 0.3)],
            PanWidth = 2,
            TiltWidth = 2,
            PanContinuous = true,
            TiltContinuous = true,
            ContinuousDelay = TimeSpan.FromMilliseconds(400),
            StepDelay = TimeSpan.FromMilliseconds(500),
            StepTime = TimeSpan.FromMilliseconds(900),
        };
        var caps = new PtzCapabilities { CanMove = true, Response = response, TestedAt = T0, CanMoveDiagonally = false };
        EffectiveSettings calibrated = BuiltInDefaults.Settings with { AutotrackMoveMode = AutotrackMoveMode.Continuous, PtzViewPanShare = 0.25, PtzViewTiltShare = 0.5 };

        AutotrackTuning straight = AutotrackFollow.TuningFor(calibrated, caps);
        AutotrackTuning swapped = AutotrackFollow.TuningFor(calibrated with { PtzSwapAxes = true }, caps);
        AutotrackTuning uncalibrated = AutotrackFollow.TuningFor(calibrated with { PtzViewTiltShare = null }, caps);
        AutotrackTuning steps = AutotrackFollow.TuningFor(calibrated with { AutotrackMoveMode = AutotrackMoveMode.Steps }, caps);

        Assert.Equal(AutotrackMoveKind.Continuous, straight.Mode);
        Assert.Equal(TimeSpan.FromMilliseconds(400), straight.CommandDelay);
        Assert.False(straight.CanMoveDiagonally);

        // 0.5 units a second over a range of 2 at a quarter: a picture a second; the tilt's 0.3 at a half: 0.3 of a picture.
        Assert.Equal(1.0, straight.PanSpeeds[^1].ImageSpeed, 3);
        Assert.Equal(0.3, straight.TiltSpeeds[^1].ImageSpeed, 3);
        Assert.Equal(straight.TiltSpeeds, swapped.PanSpeeds);
        Assert.Equal(straight.PanSpeeds, swapped.TiltSpeeds);

        // The tilt has rates but no share yet: no table, so steps, with the step's own delay and time.
        Assert.Equal(AutotrackMoveKind.Steps, uncalibrated.Mode);
        Assert.Equal(TimeSpan.FromMilliseconds(500), uncalibrated.CommandDelay);
        Assert.Equal(TimeSpan.FromMilliseconds(900), uncalibrated.StepTime);
        Assert.Equal(AutotrackMoveKind.Steps, steps.Mode);
    }

    [Fact]
    public void Near_the_end_of_its_range_the_planned_motion_is_no_more_than_the_room_left()
    {
        // Pan at 0.95 of -1..1, a quarter of the range across the picture: 0.05 / 0.5 = 0.1 of the picture left to the right; plenty to the left; none known
        // for a pan that turns all the way round.
        AxisRoom room = AxisRoom.At(new PtzPoint(0.95, 0, null), new PtzSpan(-1, 1), new PtzSpan(-1, 1), 0.25, 0.25, PtzAxes.None, panEnds: true, tiltEnds: true);
        AxisRoom wraps = AxisRoom.At(new PtzPoint(0.95, 0, null), new PtzSpan(-1, 1), new PtzSpan(-1, 1), 0.25, 0.25, PtzAxes.None, panEnds: false, tiltEnds: true);
        AutotrackFollow continuous = Follow(Continuous);
        continuous.Controller.Room = room;
        AutotrackFollow steps = Follow(new AutotrackTuning { Mode = AutotrackMoveKind.Steps });
        steps.Controller.Room = room;

        AutotrackDecision velocity = continuous.Target(Box(0.9, 0.5, T0), T0);
        AutotrackDecision step = steps.Target(Box(0.95, 0.5, T0), T0);

        Assert.Equal(0.1, room.Right, 6);
        Assert.Equal(1.95 / 0.5, room.Left, 6);
        Assert.Equal(double.PositiveInfinity, wraps.Right);
        AutotrackVelocity sent = Assert.IsType<AutotrackVelocity>(velocity.Command);
        Assert.True(sent.Pan > 0, "the camera is still sent the move; it stops at its end by itself");
        PtzMotionSegment planned = Assert.Single(velocity.Motion!.Segments);
        double seconds = (planned.ToUnixMs - planned.FromUnixMs) / 1000.0;
        Assert.True(-planned.DxPerS * seconds <= 0.1 + 1e-6, $"planned {-planned.DxPerS * seconds}");

        // The step is sent whole; only its planned motion stops at the room left.
        Assert.Equal(0.95, Assert.IsType<AutotrackStep>(step.Command).X, 6);
        PtzMotionSegment stepPlanned = Assert.Single(step.Motion!.Segments);
        Assert.True(-stepPlanned.DxPerS * ((stepPlanned.ToUnixMs - stepPlanned.FromUnixMs) / 1000.0) <= 0.1 + 1e-3);
    }

    /// <summary>A read <paramref name="second"/> seconds in, of a command sent just before it, on a camera with a 0.6 s delay.</summary>
    private static PtzReadTimes At(double second) => new(T0 + TimeSpan.FromSeconds(second), T0 + TimeSpan.FromSeconds(second), TimeSpan.FromMilliseconds(600));

    [Fact]
    public void A_read_near_the_seam_right_after_a_pan_command_does_not_block_the_pan()
    {
        // 2026-11-22, Dune: the service reads right after each command, before the camera's 0.88 s delay, so the camera still sits where it was. Reads
        // that close to the asking show no stop, however many there are.
        var pan = new PtzSpan(-1, 1);
        var tilt = new PtzSpan(-1, 1);
        TimeSpan delay = TimeSpan.FromMilliseconds(880);
        var range = new PtzRangeWatch();
        PtzEndLearnt? learnt = null;
        for (int i = 0; i < 4; i++)
        {
            DateTimeOffset at = T0 + TimeSpan.FromMilliseconds(200 * i);
            learnt ??= range.Read(new PtzPoint(0.995, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (1, 0), new PtzReadTimes(at, at + TimeSpan.FromMilliseconds(20), delay));
        }

        Assert.Null(learnt);
        Assert.False(range.Blocked.Right);
        Assert.Equal(double.PositiveInfinity, range.Room.Right);
    }

    [Fact]
    public void Two_still_reads_a_delay_past_the_asking_block_the_pan_and_say_where()
    {
        var pan = new PtzSpan(-1, 1);
        var tilt = new PtzSpan(-1, 1);
        var range = new PtzRangeWatch();

        PtzEndLearnt? early = range.Read(new PtzPoint(1, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (1, 0), At(0));
        PtzEndLearnt? anchor = range.Read(new PtzPoint(1, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (1, 0), At(0.7));
        bool blockedAfterOne = range.Blocked.Right;
        PtzEndLearnt? stop = range.Read(new PtzPoint(0.999, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (1, 0), At(1.4));

        Assert.Null(early);
        Assert.Null(anchor);
        Assert.False(blockedAfterOne, "one read past the delay is no stop yet");
        Assert.Equal(new PtzEndLearnt("pan", 1, 0.999), stop);
        Assert.True(range.Blocked.Right);
        Assert.False(range.Blocked.Left);
    }

    [Fact]
    public void A_pan_seen_crossing_its_seam_never_blocks_however_still_it_sits_there_after()
    {
        var pan = new PtzSpan(-1, 1);
        var tilt = new PtzSpan(-1, 1);
        var range = new PtzRangeWatch();

        // Across the seam from 0.99 to -0.99: it turns all the way round.
        range.Read(new PtzPoint(0.99, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (-1, 0), At(0));
        range.Read(new PtzPoint(-0.99, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (-1, 0), At(1));
        for (int i = 2; i < 8; i++)
        {
            Assert.Null(range.Read(new PtzPoint(-1, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (-1, 0), At(i)));
        }

        Assert.True(range.PanWraps);
        Assert.False(range.Blocked.Left);
        Assert.Equal(double.PositiveInfinity, range.Room.Left);

        // An earlier follow's crossing counts for the next follow too.
        var next = new PtzRangeWatch();
        next.KnowPanWraps();
        for (int i = 0; i < 6; i++)
        {
            next.Read(new PtzPoint(1, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (1, 0), At(i));
        }

        Assert.False(next.Blocked.Right);
        Assert.Equal(double.PositiveInfinity, next.Room.Right);
    }

    [Fact]
    public void A_held_end_lets_go_after_its_time_without_a_read()
    {
        var pan = new PtzSpan(-1, 1);
        var tilt = new PtzSpan(-1, 1);
        var range = new PtzRangeWatch();
        range.Read(new PtzPoint(1, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (1, 0), At(0));
        range.Read(new PtzPoint(1, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (1, 0), At(1));
        range.Read(new PtzPoint(1, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (1, 0), At(2));
        Assert.True(range.Blocked.Right);

        // A held axis sends no command, so no read: the clock lets it go.
        range.Expire(T0 + TimeSpan.FromSeconds(2) + AutotrackFigures.EndHoldLasts - TimeSpan.FromMilliseconds(1));
        Assert.True(range.Blocked.Right);
        range.Expire(T0 + TimeSpan.FromSeconds(2) + AutotrackFigures.EndHoldLasts);
        Assert.False(range.Blocked.Right);

        // A real end is learnt again from the next stop: the first read after the let-go is too soon.
        double later = 2 + AutotrackFigures.EndHoldLasts.TotalSeconds;
        range.Read(new PtzPoint(1, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (1, 0), At(later + 0.1));
        Assert.False(range.Blocked.Right);
        range.Read(new PtzPoint(1, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (1, 0), At(later + 1));
        range.Read(new PtzPoint(1, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (1, 0), At(later + 2));
        Assert.True(range.Blocked.Right);
    }

    [Fact]
    public void A_wrong_end_on_an_endless_pan_in_steps_lets_go_of_its_room_too_so_the_steps_cross_the_seam()
    {
        // An endless dome in steps whose reads came back stale at 0.995 while steps asked right: an end is learnt there before the wrap is, and its room
        // clamps the steps' planned motion to almost nothing. Once the hold lets go the room goes with it, the steps go whole, and the seam is crossed.
        var pan = new PtzSpan(-1, 1);
        var tilt = new PtzSpan(-1, 1);
        var range = new PtzRangeWatch();
        range.Read(new PtzPoint(0.995, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (0.4, 0), At(0));
        range.Read(new PtzPoint(0.995, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (0.4, 0), At(1));
        range.Read(new PtzPoint(0.995, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (0.4, 0), At(2));
        Assert.Equal(0.01, range.Room.Right, 6);

        static double PlannedRight(PtzRangeWatch range)
        {
            // Unblocked as a person's step would be: the room alone decides what is planned.
            AutotrackFollow follow = Follow(new AutotrackTuning { Mode = AutotrackMoveKind.Steps });
            follow.Controller.Room = range.Room;
            AutotrackDecision step = follow.Target(Box(0.9, 0.5, T0), T0);
            PtzMotionSegment planned = Assert.Single(step.Motion!.Segments);
            return -planned.DxPerS * ((planned.ToUnixMs - planned.FromUnixMs) / 1000.0);
        }

        Assert.True(PlannedRight(range) <= 0.01 + 1e-3);

        range.Expire(T0 + TimeSpan.FromSeconds(2) + AutotrackFigures.EndHoldLasts);
        Assert.False(range.Blocked.Right);
        Assert.Equal(double.PositiveInfinity, range.Room.Right);
        Assert.Equal(0.4, PlannedRight(range), 2);

        // The whole step takes it over the seam, and from then on no pan end is learnt.
        double later = 2 + AutotrackFigures.EndHoldLasts.TotalSeconds;
        range.Read(new PtzPoint(0.999, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (0.4, 0), At(later + 0.1));
        range.Read(new PtzPoint(-0.9, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (0.4, 0), At(later + 1));
        Assert.True(range.PanWraps);
        Assert.Equal(double.PositiveInfinity, range.Room.Right);
    }

    [Fact]
    public void A_target_crossing_right_with_the_camera_resting_near_the_seam_is_still_panned_to()
    {
        // The service's loop on Dune: a continuous camera with a 0.88 s delay resting at pan 0.995 of -1..1, whose pan turns all the way round. Each
        // command is read right after it is sent; the camera starts a delay after the first pan right and then goes on past the seam. The person walks right
        // ahead of the camera all along.
        var pan = new PtzSpan(-1, 1);
        var tilt = new PtzSpan(-1, 1);
        TimeSpan delay = TimeSpan.FromMilliseconds(880);
        AutotrackFollow follow = Follow(new AutotrackTuning { Mode = AutotrackMoveKind.Continuous, CommandDelay = delay });
        var range = new PtzRangeWatch();
        double position = 0.995;
        DateTimeOffset? panFrom = null;
        int pansRight = 0;
        int lateRight = 0;
        bool everBlocked = false;
        TimeSpan tick = TimeSpan.FromMilliseconds(200);
        for (DateTimeOffset now = T0; now < T0 + TimeSpan.FromSeconds(8); now += tick)
        {
            if (panFrom is { } from && now >= from + delay)
            {
                // 0.02 units a second to the right, over the seam after about a second.
                position += 0.02 * tick.TotalSeconds;
                position = position > 1 ? position - 2 : position;
            }

            range.Expire(now);
            follow.Controller.Blocked = range.Blocked;
            follow.Controller.Room = range.Room;
            everBlocked |= range.Blocked.Right;
            AutotrackDecision decision = follow.Target(Box(0.85, 0.5, now), now);
            if (decision.Command is not { } command)
            {
                continue;
            }

            if (command is AutotrackVelocity { Pan: > 0 })
            {
                pansRight++;
                lateRight += now >= T0 + TimeSpan.FromSeconds(4) ? 1 : 0;
                panFrom ??= now;
            }

            range.Read(new PtzPoint(position, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, PtzRangeWatch.Asked(command), new PtzReadTimes(now, now + TimeSpan.FromMilliseconds(20), delay));
        }

        Assert.False(everBlocked);
        Assert.True(pansRight > 2, $"{pansRight} pans right");
        Assert.True(lateRight > 0, "still panning right after the seam");
    }

    [Fact]
    public void A_wrapping_pan_near_its_top_still_steps_across_until_a_read_shows_it_held_at_an_end()
    {
        var pan = new PtzSpan(-1, 1);
        var tilt = new PtzSpan(-1, 1);
        var range = new PtzRangeWatch();

        // A dome whose pan turns all the way round, moving right past 0.97 and 0.99: no end is known, so it has all the room it needs.
        range.Read(new PtzPoint(0.97, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (1, 0), At(0));
        range.Read(new PtzPoint(0.99, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (1, 0), At(1));
        AutotrackFollow across = Follow(new AutotrackTuning { Mode = AutotrackMoveKind.Steps });
        across.Controller.Blocked = range.Blocked;
        across.Controller.Room = range.Room;
        AutotrackDecision step = across.Target(Box(0.9, 0.5, T0), T0);

        Assert.Equal(double.PositiveInfinity, range.Room.Right);
        Assert.Equal(0.9, Assert.IsType<AutotrackStep>(step.Command).X, 6);
        PtzMotionSegment planned = Assert.Single(step.Motion!.Segments);
        Assert.Equal(0.4, -planned.DxPerS * ((planned.ToUnixMs - planned.FromUnixMs) / 1000.0), 2);

        // A camera asked right and held at its top in two reads a delay past the asking has an end there: from then on its room near it is what is left.
        var stops = new PtzRangeWatch();
        stops.Read(new PtzPoint(1, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (1, 0), At(0));
        stops.Read(new PtzPoint(1, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (1, 0), At(1));
        stops.Read(new PtzPoint(1, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (1, 0), At(2));
        stops.Read(new PtzPoint(0.95, 0, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (-1, 0), At(3));

        Assert.Equal(0.1, stops.Room.Right, 6);
    }

    [Fact]
    public void A_tilt_only_step_with_pan_resting_at_its_seam_learns_no_pan_end_and_a_pan_only_step_no_tilt_end()
    {
        var pan = new PtzSpan(-1, 1);
        var tilt = new PtzSpan(-1, 1);
        (double Right, double Up) up = (0, 1);
        (double Right, double Up) right = (1, 0);

        // A dome whose pan turns all the way round, resting at its seam (1) while tilt-only steps run up into the tilt's top: pan never asked, so no pan end.
        var seam = new PtzRangeWatch();
        seam.Read(new PtzPoint(1, 0.9, null), pan, tilt, PtzAxes.None, 0.25, 0.25, up, At(0));
        seam.Read(new PtzPoint(1, 1, null), pan, tilt, PtzAxes.None, 0.25, 0.25, up, At(1));
        seam.Read(new PtzPoint(1, 1, null), pan, tilt, PtzAxes.None, 0.25, 0.25, up, At(2));
        seam.Read(new PtzPoint(0.95, 1, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (0, 0), At(3));

        Assert.Equal(double.PositiveInfinity, seam.Room.Right);
        Assert.False(seam.Blocked.Right);
        Assert.Equal(0, seam.Room.Up, 6);

        // Pan-only steps with tilt held at its top learn no tilt end; a pan asked right that does not change learns the pan end.
        var flat = new PtzRangeWatch();
        flat.Read(new PtzPoint(0.9, 1, null), pan, tilt, PtzAxes.None, 0.25, 0.25, right, At(0));
        flat.Read(new PtzPoint(1, 1, null), pan, tilt, PtzAxes.None, 0.25, 0.25, right, At(1));
        flat.Read(new PtzPoint(1, 1, null), pan, tilt, PtzAxes.None, 0.25, 0.25, right, At(2));

        Assert.False(flat.Blocked.Up);
        Assert.Equal(double.PositiveInfinity, flat.Room.Up);
        Assert.True(flat.Blocked.Right);
        Assert.Equal(0, flat.Room.Right, 6);

        // The pan end, once blocked, stays blocked through a tilt-only step that leaves pan where it is.
        flat.Read(new PtzPoint(1, 1, null), pan, tilt, PtzAxes.None, 0.25, 0.25, (0, -1), At(3));
        Assert.True(flat.Blocked.Right);

        // With the axes swapped the picture's up turns the camera's pan: a picture-up step learns the pan end, a picture-right one does not.
        var swap = new PtzAxes(true, false, false);
        var swappedUp = new PtzRangeWatch();
        swappedUp.Read(new PtzPoint(1, 0, null), pan, tilt, swap, 0.25, 0.25, up, At(0));
        swappedUp.Read(new PtzPoint(1, 0, null), pan, tilt, swap, 0.25, 0.25, up, At(1));
        swappedUp.Read(new PtzPoint(1, 0, null), pan, tilt, swap, 0.25, 0.25, up, At(2));
        var swappedRight = new PtzRangeWatch();
        swappedRight.Read(new PtzPoint(1, 0, null), pan, tilt, swap, 0.25, 0.25, right, At(0));
        swappedRight.Read(new PtzPoint(1, 0, null), pan, tilt, swap, 0.25, 0.25, right, At(1));
        swappedRight.Read(new PtzPoint(1, 0, null), pan, tilt, swap, 0.25, 0.25, right, At(2));

        Assert.True(swappedUp.Blocked.Up);
        Assert.Equal(0, swappedUp.Room.Up, 6);
        Assert.False(swappedRight.Blocked.Up);
        Assert.Equal(double.PositiveInfinity, swappedRight.Room.Up);
    }

    [Fact]
    public void A_command_that_never_reached_the_camera_leaves_no_motion_and_no_step_to_wait_for()
    {
        AutotrackFollow follow = Follow(new AutotrackTuning { Mode = AutotrackMoveKind.Steps });

        AutotrackDecision refused = follow.Target(Box(0.85, 0.5, T0), T0);
        follow.Controller.Revert();
        DateTimeOffset next = T0 + TimeSpan.FromMilliseconds(200);
        AutotrackDecision again = follow.Target(Box(0.85, 0.5, next), next);

        Assert.IsType<AutotrackStep>(refused.Command);
        Assert.IsType<AutotrackStep>(again.Command);
        ImageMotion motion = Assert.Single(follow.Controller.OwnMotion);
        Assert.Equal(next + follow.Tuning.CommandDelay, motion.From);
    }

    [Fact]
    public void At_the_end_of_its_pan_range_the_camera_is_not_moved_that_way_nor_counted_as_turning()
    {
        var pan = new PtzSpan(-1, 1);
        var tilt = new PtzSpan(-1, 1);

        // Held at the right end between two reads; a pan that passed its seam changed between them; one swapped puts the camera's pan on the picture's up and down.
        AxisBlocks held = AxisBlocks.At(new PtzPoint(1, 0, null), new PtzPoint(1, 0, null), pan, tilt, PtzAxes.None);
        AxisBlocks passing = AxisBlocks.At(new PtzPoint(1, 0, null), new PtzPoint(-0.98, 0, null), pan, tilt, PtzAxes.None);
        AxisBlocks swapped = AxisBlocks.At(new PtzPoint(1, 0, null), new PtzPoint(1, 0, null), pan, tilt, new PtzAxes(true, false, false));
        AutotrackFollow follow = Follow(Continuous);
        follow.Controller.Blocked = held;
        AutotrackDecision right = follow.Target(Box(0.9, 0.5, T0), T0);
        AutotrackDecision left = Follow(Continuous).Target(Box(0.1, 0.5, T0), T0);

        Assert.Equal(new AxisBlocks(Right: true, Left: false, Up: false, Down: false), held);
        Assert.Equal(AxisBlocks.None, passing);
        Assert.Equal(new AxisBlocks(Right: false, Left: false, Up: true, Down: false), swapped);
        Assert.Null(right.Command);
        Assert.Empty(follow.Controller.OwnMotion);
        Assert.IsType<AutotrackVelocity>(left.Command);
    }

    [Fact]
    public void The_tuning_carries_the_aim_on_steps_continuous_and_pulses()
    {
        var caps = new PtzCapabilities { CanMove = true, TestedAt = T0 };
        EffectiveSettings edges = BuiltInDefaults.Settings with { AutotrackAim = AutotrackAim.Edges };

        Assert.Equal(AutotrackAim.HeadBody, AutotrackFollow.TuningFor(BuiltInDefaults.Settings, caps).Aim);
        Assert.Equal(AutotrackAim.Edges, AutotrackFollow.TuningFor(edges, caps).Aim);
        Assert.Equal(AutotrackAim.Centre, AutotrackFollow.TuningFor(edges with { AutotrackAim = AutotrackAim.Centre }, caps, PtzStepRoute.Pulses).Aim);
        Assert.Equal(AutotrackAim.Edges, AutotrackFollow.PulseTuning(edges, caps).Aim);
    }
}
