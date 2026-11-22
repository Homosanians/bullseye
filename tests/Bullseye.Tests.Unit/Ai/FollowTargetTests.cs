using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Motion;
using Bullseye.Ai.Domain.Pipeline;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>1k D2, D3: autotrack's pick by point, the followed track's box at every detector step, and the gate held on while it is followed.</summary>
public class FollowTargetTests
{
    [Fact]
    public void A_point_inside_a_box_picks_that_track()
    {
        PipelineRig rig = Standing(0.2, 0.6);

        FollowOutcome outcome = rig.Pipeline.Follow(0.64f, 0.6f, []);

        Assert.Null(outcome.Refused);
        Assert.Equal(0.6f, outcome.Box.X1, 2);
        Assert.Equal(outcome.Number, rig.Pipeline.Followed);
    }

    [Fact]
    public void A_point_near_a_standing_person_picks_them_though_unreported()
    {
        PipelineRig rig = Standing(0.3);

        // 0.07 to the right of the box's edge, within 0.1.
        FollowOutcome outcome = rig.Pipeline.Follow(0.45f, 0.6f, ["person", "vehicle"]);

        Assert.Null(outcome.Refused);
        Assert.Equal(0.3f, outcome.Box.X1, 2);
        Assert.Empty(rig.Tracks);
    }

    [Fact]
    public void A_filters_start_follows_the_track_it_names_and_a_gone_or_other_type_track_is_nothing_there()
    {
        PipelineRig rig = Standing(0.2, 0.6);
        long right = rig.Pipeline.Follow(0.64f, 0.6f, [], token: 1).Number;
        rig.Pipeline.StopFollow();

        // 1k Task 11: no point, the track by its number; the one at the left is not picked though it is first.
        FollowOutcome outcome = rig.Pipeline.FollowTrack(right, ["person"], token: 2);
        Assert.Null(outcome.Refused);
        Assert.Equal(right, outcome.Number);
        Assert.Equal(right, rig.Pipeline.Followed);
        Assert.Equal(0.6f, outcome.Box.X1, 2);

        Assert.Equal(FollowTarget.NothingThere, rig.Pipeline.FollowTrack(right + 100, [], token: 3).Refused);
        Assert.Equal(FollowTarget.NothingThere, rig.Pipeline.FollowTrack(right, ["vehicle"], token: 4).Refused);

        // A refusal leaves the follow as it was.
        Assert.Equal(right, rig.Pipeline.Followed);
    }

    [Fact]
    public void A_point_on_nothing_is_refused_nothing_there()
    {
        PipelineRig rig = Standing(0.3);

        // 0.12 to the right of the box's edge: past 0.1.
        FollowOutcome outcome = rig.Pipeline.Follow(0.5f, 0.6f, []);

        Assert.Equal(FollowTarget.NothingThere, outcome.Refused);
        Assert.Null(rig.Pipeline.Followed);
    }

    [Fact]
    public void A_car_is_refused_when_only_people_are_asked()
    {
        Func<DecodedFrame, float, IReadOnlyList<Detection>> blob = PipelineRig.ColorBlob();
        var rig = new PipelineRig(PipelineRig.Settings(), (frame, floor) => [.. blob(frame, floor).Select(d => d with { Label = "vehicle", SubLabel = "car" })]);
        rig.Pipeline.Trigger(PipelineRig.At(2));
        rig.Run(0, 2, _ => [PipelineRig.Walker(0.3)]);

        Assert.Equal(FollowTarget.NothingThere, rig.Pipeline.Follow(0.34f, 0.6f, ["person"]).Refused);

        // A sub-label is asked for as a label is.
        Assert.Null(rig.Pipeline.Follow(0.34f, 0.6f, ["person", "car"]).Refused);
    }

    [Fact]
    public void Of_two_boxes_holding_the_point_the_one_centred_nearer_is_picked()
    {
        FollowCandidate[] candidates =
        [
            new(1, "person", null, new Box(0.1f, 0.1f, 0.6f, 0.9f)),
            new(2, "person", null, new Box(0.4f, 0.4f, 0.6f, 0.8f)),
        ];

        Assert.Equal(1, FollowTarget.Pick(candidates, 0.5f, 0.6f, []));
        Assert.Equal(0, FollowTarget.Pick(candidates, 0.2f, 0.6f, []));
        Assert.Equal(-1, FollowTarget.Pick(candidates, 0.5f, 0.6f, ["vehicle"]));
    }

    [Fact]
    public void Of_boxes_at_or_near_the_point_a_persons_is_picked_first_in_the_asked_labels_order()
    {
        // A person standing in front of a car: the point holds both boxes, the car's centred nearer.
        FollowCandidate[] overlapping =
        [
            new(1, "vehicle", "car", new Box(0.3f, 0.4f, 0.7f, 0.8f)),
            new(2, "person", null, new Box(0.38f, 0.3f, 0.48f, 0.9f)),
        ];
        Assert.Equal(1, FollowTarget.Pick(overlapping, 0.47f, 0.6f, ["person", "vehicle"]));

        // The order is the request's: a list that names the vehicle first picks it; no labels keep the nearest centre.
        Assert.Equal(0, FollowTarget.Pick(overlapping, 0.47f, 0.6f, ["vehicle", "person"]));
        Assert.Equal(0, FollowTarget.Pick(overlapping, 0.47f, 0.6f, []));

        // Near both, inside neither: the person's box, though the car's is nearer the point.
        FollowCandidate[] beside =
        [
            new(1, "vehicle", null, new Box(0.5f, 0.4f, 0.7f, 0.8f)),
            new(2, "person", null, new Box(0.3f, 0.3f, 0.38f, 0.9f)),
        ];
        Assert.Equal(1, FollowTarget.Pick(beside, 0.46f, 0.6f, ["person", "vehicle"]));

        // A point squarely on a car still picks the car over a person only near it.
        FollowCandidate[] onTheCar =
        [
            new(1, "vehicle", null, new Box(0.5f, 0.4f, 0.7f, 0.8f)),
            new(2, "person", null, new Box(0.3f, 0.3f, 0.45f, 0.9f)),
        ];
        Assert.Equal(0, FollowTarget.Pick(onTheCar, 0.52f, 0.6f, ["person", "vehicle"]));
    }

    [Fact]
    public void A_followed_camera_runs_at_rate_fps_without_motion()
    {
        PipelineRig followed = Standing(0.3);
        PipelineRig plain = Standing(0.3);
        Assert.Null(followed.Pipeline.Follow(0.34f, 0.6f, []).Refused);

        followed.Run(2, 6, _ => [PipelineRig.Walker(0.3)]);
        plain.Run(2, 6, _ => [PipelineRig.Walker(0.3)]);

        // Nothing moves and nothing is reported: the camera that is not followed sleeps, the followed one runs at its 5 fps.
        Assert.Equal(0, plain.DetectorCallsBetween(4, 6));
        Assert.Equal(10, followed.DetectorCallsBetween(4, 6));
    }

    [Fact]
    public void A_followed_camera_woken_by_its_own_events_decodes_every_unit()
    {
        var sink = new PipelineRig();
        var driver = new CameraPipelineDriver(PipelineRig.Settings(source: MotionSource.Camera), () => 1, sink);
        driver.Apply(new DriverCommand.Wake(PipelineRig.At(2), ArrivedAt: PipelineRig.At(0)));
        var scene = new SceneRenderer();
        Func<DecodedFrame, float, IReadOnlyList<Detection>> detect = PipelineRig.ColorBlob();
        FollowOutcome? outcome = null;
        for (int i = 0; i < 100; i++)
        {
            DateTimeOffset at = PipelineRig.At(i / 10.0);
            if (i == 20)
            {
                driver.Apply(new DriverCommand.Follow(0.34f, 0.6f, [], new FollowTicket(1), o => outcome = o));
            }

            // Past the trigger and the tracker's remove-after, a followed camera still decodes each unit and keeps its target.
            if (driver.DecodeFrom(at) is null)
            {
                Assert.True(i < 20 || outcome?.Refused is not null, $"unit {i} was skipped while followed");
                continue;
            }

            DecodedFrame frame = scene.Frame(at, PipelineRig.Walker(0.3));
            if (driver.OnFrame(frame).Due)
            {
                driver.OnDetections(frame, detect(frame, CameraPipeline.DetectorFloor), PipelineRig.Model);
            }
        }

        Assert.NotNull(outcome);
        Assert.Null(outcome.Refused);
        Assert.Equal(outcome.Number, driver.Pipeline.Followed);
        Assert.Contains(sink.Targets, t => t.At >= PipelineRig.At(9.5) && t.Matched);
    }

    [Fact]
    public void Each_detector_step_sends_one_target_box()
    {
        PipelineRig rig = Standing(0.3);
        FollowOutcome outcome = rig.Pipeline.Follow(0.34f, 0.6f, []);

        rig.Run(2, 4, _ => [PipelineRig.Walker(0.3)]);

        Assert.Equal(rig.DetectorCallsBetween(2, 4), rig.Targets.Count);
        Assert.Equal(rig.DetectorCalls.Where(at => at >= PipelineRig.At(2)), rig.Targets.Select(t => t.At));
        Assert.All(rig.Targets, t =>
        {
            Assert.Equal(outcome.Number, t.Number);
            Assert.Equal("cam", t.CameraId);
            Assert.True(t.Matched);
            Assert.False(t.Lost);
            Assert.InRange(t.Box.X1, 0.29f, 0.31f);
            Assert.InRange(t.Vx, -0.05f, 0.05f);
        });
    }

    [Fact]
    public void The_targets_track_ending_sends_lost()
    {
        PipelineRig rig = Standing(0.3);
        FollowOutcome outcome = rig.Pipeline.Follow(0.34f, 0.6f, []);

        // The person is gone: the track goes unmatched, then ends after the tracker's remove-after.
        rig.Run(2, 9, _ => []);

        TargetReport last = rig.Targets[^1];
        Assert.True(last.Lost);
        Assert.Equal(FollowTarget.Ended, last.Reason);
        Assert.Equal(outcome.Number, last.Number);
        Assert.Single(rig.Targets, t => t.Lost);
        Assert.Contains(rig.Targets, t => !t.Matched && !t.Lost);
        Assert.Null(rig.Pipeline.Followed);

        // It ends at the tracker's remove-after past the last match, at 1.8 s; nothing follows it.
        Assert.InRange(last.At, PipelineRig.At(4.8), PipelineRig.At(5.1));
    }

    [Fact]
    public void A_followed_track_never_seen_moving_is_reported_as_it_ends()
    {
        // Autotrack can follow a person still short of D23's moved test (a click, or a retake near the lost target's path). The camera turned for
        // them: their track ending leaves an object and an event, not nothing.
        PipelineRig rig = Standing(0.3);
        FollowOutcome outcome = rig.Pipeline.Follow(0.34f, 0.6f, ["person"]);
        rig.Run(2, 3, _ => [PipelineRig.Walker(0.3)]);
        Assert.Empty(rig.Tracks);

        rig.Run(3, 9, _ => []);

        TrackReport ended = Assert.Single(rig.Tracks).Report;
        Assert.Equal((outcome.Number, TrackReportPhase.Ended), (ended.Number, ended.Phase));
        Assert.NotNull(ended.End);
        Assert.True(ended.LateKept);
    }

    [Fact]
    public void A_person_once_followed_is_kept_when_their_track_ends_after_the_follow_did()
    {
        // The follow session ended first (lost, timed out, or stopped: autotrack's Stop clears the follow), and the track went on and then ended unseen.
        PipelineRig rig = Standing(0.3);
        FollowOutcome outcome = rig.Pipeline.Follow(0.34f, 0.6f, ["person"]);
        rig.Run(2, 3, _ => [PipelineRig.Walker(0.3)]);
        rig.Pipeline.StopFollow();
        rig.Pipeline.Trigger(PipelineRig.At(20));
        rig.Run(3, 4, _ => [PipelineRig.Walker(0.3)]);
        Assert.Empty(rig.Tracks);
        Assert.Null(rig.Pipeline.Followed);

        rig.Run(4, 10, _ => []);

        TrackReport ended = Assert.Single(rig.Tracks).Report;
        Assert.Equal((outcome.Number, TrackReportPhase.Ended, true), (ended.Number, ended.Phase, ended.LateKept));
    }

    [Fact]
    public void An_unfollowed_person_never_seen_moving_who_leaves_is_still_not_reported()
    {
        // D23 as before, off a PTZ move and off a follow: a standing detection that goes is no object.
        PipelineRig rig = Standing(0.3);

        rig.Run(2, 9, _ => []);

        Assert.Empty(rig.Tracks);
        Assert.Equal(0, rig.Pipeline.LiveTracks);
    }

    [Fact]
    public void Stop_follow_drops_back_to_the_normal_gate()
    {
        PipelineRig rig = Standing(0.3);
        rig.Pipeline.Follow(0.34f, 0.6f, []);
        rig.Run(2, 3, _ => [PipelineRig.Walker(0.3)]);
        int targets = rig.Targets.Count;
        Assert.NotEqual(0, targets);

        rig.Pipeline.StopFollow();
        rig.Run(3, 6, _ => [PipelineRig.Walker(0.3)]);

        Assert.Null(rig.Pipeline.Followed);
        Assert.Equal(targets + 1, rig.Targets.Count);
        Assert.Equal((true, FollowTarget.Stopped), (rig.Targets[^1].Lost, rig.Targets[^1].Reason));
        Assert.Equal(0, rig.DetectorCallsBetween(3, 6));
        Assert.Equal(1, rig.Pipeline.LiveTracks);
    }

    [Fact]
    public void A_new_pick_sends_the_replaced_follows_lost()
    {
        PipelineRig rig = Standing(0.2, 0.6);
        long first = rig.Pipeline.Follow(0.24f, 0.6f, [], token: 1).Number;

        long second = rig.Pipeline.Follow(0.64f, 0.6f, [], token: 2).Number;

        TargetReport lost = Assert.Single(rig.Targets, t => t.Lost);
        Assert.Equal((first, FollowTarget.Replaced), (lost.Number, lost.Reason));
        Assert.Equal(second, rig.Pipeline.Followed);

        // Picking the track followed already keeps its follow: no lost.
        rig.Pipeline.Follow(0.64f, 0.6f, [], token: 3);
        Assert.Single(rig.Targets, t => t.Lost);
        Assert.Equal(second, rig.Pipeline.Followed);
    }

    [Fact]
    public void An_undo_after_a_replace_leaves_no_follow_and_nothing_awake()
    {
        PipelineRig rig = Standing(0.2, 0.6);
        long first = rig.Pipeline.Follow(0.24f, 0.6f, [], token: 1).Number;
        long second = rig.Pipeline.Follow(0.64f, 0.6f, [], token: 2).Number;

        rig.Pipeline.UndoFollow(2);
        rig.Pipeline.UndoFollow(1);
        rig.Run(2, 5, _ => [PipelineRig.Walker(0.2), PipelineRig.Walker(0.6)]);

        // Each follow ended once: the first replaced, the second undone. Nothing is put back, and the detector sleeps.
        Assert.Null(rig.Pipeline.Followed);
        Assert.Equal(
            [(first, FollowTarget.Replaced), (second, FollowTarget.Undone)],
            rig.Targets.Select(t => (t.Number, t.Reason)));
        Assert.All(rig.Targets, t => Assert.True(t.Lost));
        Assert.Equal(0, rig.DetectorCallsBetween(2, 5));
    }

    [Fact]
    public void Undoing_requests_out_of_order_never_brings_back_a_follow_whose_caller_gave_up()
    {
        // A is followed and delivered; B is taken, then C is taken before B's undo arrives; then both callers' undos come.
        PipelineRig rig = Standing(0.1, 0.4, 0.7);
        long a = rig.Pipeline.Follow(0.14f, 0.6f, [], token: 1).Number;
        long b = rig.Pipeline.Follow(0.44f, 0.6f, [], token: 2).Number;
        long c = rig.Pipeline.Follow(0.74f, 0.6f, [], token: 3).Number;

        rig.Pipeline.UndoFollow(2);
        Assert.Equal(c, rig.Pipeline.Followed);
        rig.Pipeline.UndoFollow(3);
        rig.Run(2, 5, _ => [PipelineRig.Walker(0.1), PipelineRig.Walker(0.4), PipelineRig.Walker(0.7)]);

        Assert.Null(rig.Pipeline.Followed);
        Assert.Equal(
            [(a, FollowTarget.Replaced), (b, FollowTarget.Replaced), (c, FollowTarget.Undone)],
            rig.Targets.Select(t => (t.Number, t.Reason)));
        Assert.Equal(0, rig.DetectorCallsBetween(2, 5));
    }

    [Fact]
    public void A_request_its_caller_gave_up_on_is_never_picked()
    {
        var sink = new PipelineRig();
        var driver = new CameraPipelineDriver(PipelineRig.Settings(), () => 1, sink);
        driver.Apply(new DriverCommand.Wake(PipelineRig.At(2), ArrivedAt: PipelineRig.At(0)));
        Run(driver, new SceneRenderer(), PipelineRig.ColorBlob(), 0, 2, PipelineRig.Walker(0.3));
        var ticket = new FollowTicket(5);
        Assert.True(ticket.TryAbandon());
        FollowOutcome? outcome = null;

        driver.Apply(new DriverCommand.Follow(0.34f, 0.6f, [], ticket, o => outcome = o));

        Assert.Equal(FollowTarget.NotRunning, outcome?.Refused);
        Assert.Null(driver.Pipeline.Followed);
        Assert.False(ticket.TryTake());
    }

    [Fact]
    public void A_move_that_is_not_ours_sends_the_target_lost()
    {
        var rig = new PipelineRig(PipelineRig.Settings(ptz: true));
        rig.Pipeline.Trigger(PipelineRig.At(2));
        rig.Run(0, 2, _ => [PipelineRig.Walker(0.3)]);
        long number = rig.Pipeline.Follow(0.34f, 0.6f, []).Number;

        rig.Pipeline.SetPtz(atHome: false, moving: true);
        rig.Pipeline.SetPtz(atHome: false, moving: false);

        TargetReport last = Assert.Single(rig.Targets, t => t.Lost);
        Assert.Equal(number, last.Number);
        Assert.Null(rig.Pipeline.Followed);
    }

    [Fact]
    public void New_settings_send_the_target_lost()
    {
        PipelineRig rig = Standing(0.3);
        long number = rig.Pipeline.Follow(0.34f, 0.6f, []).Number;

        rig.Pipeline.Configure(rig.Pipeline.Settings with { RateFps = 4 });

        TargetReport last = Assert.Single(rig.Targets, t => t.Lost);
        Assert.Equal(number, last.Number);
        Assert.Null(rig.Pipeline.Followed);
    }

    [Fact]
    public void A_planned_pan_right_shifts_an_unseen_target_left()
    {
        // Through the camera's command queue, as the AI host sends them: our own move, and its motion. A pan right moves the picture
        // left (dx below 0): a standing person the detector does not see this second is carried left with it.
        var sink = new PipelineRig();
        var driver = new CameraPipelineDriver(PipelineRig.Settings(ptz: true), () => 1, sink);
        var scene = new SceneRenderer();
        Func<DecodedFrame, float, IReadOnlyList<Detection>> detect = PipelineRig.ColorBlob();
        driver.Apply(new DriverCommand.Wake(PipelineRig.At(2), ArrivedAt: PipelineRig.At(0)));
        Run(driver, scene, detect, 0, 2, PipelineRig.Walker(0.46));
        FollowOutcome? outcome = null;
        driver.Apply(new DriverCommand.Follow(0.5f, 0.6f, [], new FollowTicket(1), o => outcome = o));
        Assert.Null(outcome?.Refused);

        driver.Apply(new DriverCommand.Ptz(AtHome: false, Moving: true, OwnMove: true));
        driver.Apply(new DriverCommand.Motion([new MotionSegment(PipelineRig.At(2), PipelineRig.At(3), DxPerS: -0.1f, DyPerS: 0f)]));
        Run(driver, scene, detect, 2, 3);

        TargetReport last = sink.Targets[^1];
        Assert.False(last.Matched);
        Assert.InRange(last.Box.X1, 0.46f - 0.1f, 0.46f - 0.07f);
        Assert.Equal(outcome!.Number, last.Number);
    }

    // A person standing at each of the given places, tracked over two seconds of a camera event; nothing is reported, since nobody moved.
    private static PipelineRig Standing(params double[] lefts)
    {
        var rig = new PipelineRig(PipelineRig.Settings());
        rig.Pipeline.Trigger(PipelineRig.At(2));
        rig.Run(0, 2, _ => [.. lefts.Select(PipelineRig.Walker)]);
        Assert.Equal(lefts.Length, rig.Pipeline.LiveTracks);
        return rig;
    }

    private static void Run(CameraPipelineDriver driver, SceneRenderer scene, Func<DecodedFrame, float, IReadOnlyList<Detection>> detect, double from, double to, params Box[] blocks)
    {
        for (double s = from; s < to - 1e-9; s += 0.1)
        {
            DecodedFrame frame = scene.Frame(PipelineRig.At(s), blocks);
            if (driver.OnFrame(frame).Due)
            {
                driver.OnDetections(frame, detect(frame, CameraPipeline.DetectorFloor), PipelineRig.Model);
            }
        }
    }
}
