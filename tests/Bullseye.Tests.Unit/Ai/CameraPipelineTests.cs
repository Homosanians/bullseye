using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Paths;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Domain.Zones;
using Bullseye.Tests.Unit.AiDomain;

namespace Bullseye.Tests.Unit.Ai;

public class CameraPipelineTests
{
    /// <summary>The walker crosses the picture left to right at 0.1 a second from <paramref name="left"/>, between the given times.</summary>
    private static Box[] Walking(double seconds, double from = 0, double to = 8, double left = 0.05) =>
        seconds >= from && seconds < to ? [PipelineRig.Walker(left + ((seconds - from) * 0.1))] : [];

    private static int Entries(PipelineRig rig, string zone) => rig.Tracks.Sum(t => t.Report.EnteredNow.Count(z => z == zone));

    [Fact]
    public void With_no_motion_the_detector_is_never_called()
    {
        // A person standing still from the first frame is part of the background: nothing moves, so tier 1 never runs.
        var rig = new PipelineRig();

        rig.Run(0, 20, _ => [PipelineRig.Walker(0.4)]);

        Assert.Empty(rig.Motions);
        Assert.Empty(rig.DetectorCalls);
        Assert.Empty(rig.Tracks);
    }

    /// <summary>
    /// A faint, soft-edged blob drifting across a quiet grey plane for ten seconds at 25 fps: found at sensitivity 100, not at 50.
    /// The colour picture stays dull, so the detector finds nothing and only motion is in play.
    /// </summary>
    private static PipelineRig FaintBlob(int wake, int motionEvent)
    {
        var rig = new PipelineRig(PipelineRig.Settings(wake: wake, motionEvent: motionEvent));
        var planes = new SyntheticPlanes { Noise = 2 };
        byte[] bgr = new byte[PipelineRig.Width * PipelineRig.Height * 3];
        bgr.AsSpan().Fill(100);
        for (int n = 0; n < 250; n++)
        {
            GreyPlane grey = n < 25 ? planes.Next() : planes.Next(softBlock: (20 + ((n - 25) / 2), 45, 8, 40));
            rig.Step(new DecodedFrame(PipelineRig.At(n * 0.04), PipelineRig.Width, PipelineRig.Height, bgr, grey));
        }

        return rig;
    }

    [Fact]
    public void Motion_over_the_wake_threshold_but_under_the_event_threshold_wakes_the_detector_and_makes_no_event()
    {
        PipelineRig rig = FaintBlob(wake: 100, motionEvent: 50);

        Assert.NotEmpty(rig.DetectorCalls);
        Assert.Empty(rig.Motions);
    }

    [Fact]
    public void Motion_over_the_event_threshold_but_under_the_wake_threshold_makes_an_event_and_does_not_wake_the_detector()
    {
        PipelineRig rig = FaintBlob(wake: 50, motionEvent: 100);

        Assert.Empty(rig.DetectorCalls);
        Assert.True(Assert.Single(rig.Motions, m => m.Started).Started);
    }

    [Theory]
    [InlineData(MotionSource.Camera)]
    [InlineData(MotionSource.Server)]
    public void Always_calls_the_detector_at_the_camera_cap_with_nothing_moving(MotionSource source)
    {
        var rig = new PipelineRig(PipelineRig.Settings(rateFps: 2, source: source, always: true));

        rig.Run(0, 10, _ => [PipelineRig.Walker(0.4)]);

        // A still scene at 10 frames a second: no motion and no trigger, and the detector runs 2 a second all the same.
        Assert.Empty(rig.Motions);
        Assert.InRange(rig.DetectorCallsBetween(0, 10), 19, 21);
    }

    [Fact]
    public void Only_frames_the_awake_cameras_rate_cap_passes_over_are_marked_rate_capped()
    {
        // AI load: an awake camera at 2 a second of 10 frames a second skips 8 of each 10 for its cap; a sleeping one skips none.
        var awake = new PipelineRig(PipelineRig.Settings(rateFps: 2, always: true));
        var asleep = new PipelineRig(PipelineRig.Settings(rateFps: 2));
        int capped = 0, cappedAsleep = 0;
        for (int i = 0; i < 100; i++)
        {
            double seconds = i / 10.0;
            capped += awake.Step(seconds, PipelineRig.Walker(0.4)).RateCapped ? 1 : 0;
            cappedAsleep += asleep.Step(seconds, PipelineRig.Walker(0.4)).RateCapped ? 1 : 0;
        }

        Assert.Equal(100 - awake.DetectorCalls.Count, capped);
        Assert.InRange(capped, 78, 82);
        Assert.Equal(0, cappedAsleep);
    }

    [Fact]
    public void Motion_calls_the_detector_at_the_camera_cap()
    {
        var rig = new PipelineRig(PipelineRig.Settings(rateFps: 2));

        rig.Run(0, 10, s => Walking(s, to: 10));

        Assert.True(rig.Motions[0].Started);
        Assert.All(rig.DetectorCalls, at => Assert.True(at >= rig.Motions[0].At, $"a call at {at:O} before motion"));

        // Frames come at 10 a second; the detector runs at the cap of 2 a second.
        Assert.InRange(rig.DetectorCallsBetween(2, 8), 11, 13);
        Assert.All(rig.DetectorCalls.Zip(rig.DetectorCalls.Skip(1)), pair => Assert.True(pair.Second - pair.First >= TimeSpan.FromMilliseconds(450)));
    }

    [Fact]
    public void A_walk_through_an_alert_zone_reports_one_confirmed_track_one_entry_and_one_end()
    {
        var rig = new PipelineRig(PipelineRig.Settings([PipelineRig.Zone("z", "alert", 0.4f, 0f, 0.6f, 1f)]));

        rig.Run(0, 20, s => Walking(s));

        TrackReport confirmed = Assert.Single(rig.Phase(TrackReportPhase.Confirmed));
        TrackReport ended = Assert.Single(rig.Phase(TrackReportPhase.Ended));
        Assert.Equal(1, rig.TracksMade);
        Assert.Equal(confirmed.Number, ended.Number);
        Assert.Equal("person", ended.Label);
        Assert.Equal(PipelineRig.Model, ended.Model);
        Assert.Equal(1, Entries(rig, "z"));

        // The visit is closed with the time the walker left the zone, and the track's end is its last match, not its removal.
        ZoneVisit visit = Assert.Single(ended.Zones);
        Assert.InRange(visit.In, PipelineRig.At(3.1), PipelineRig.At(3.9));
        Assert.InRange(visit.Out!.Value, PipelineRig.At(5.1), PipelineRig.At(5.9));
        Assert.InRange(ended.End!.Value, PipelineRig.At(7.4), PipelineRig.At(8));
        Assert.NotNull(ended.BestFrameAt);
        Assert.True(rig.Encodes >= 1);
    }

    [Fact]
    public void A_zone_entry_is_sent_at_once_not_after_the_throttle()
    {
        var rig = new PipelineRig(PipelineRig.Settings([PipelineRig.Zone("z", "alert", 0.4f, 0f, 0.6f, 1f)]));

        rig.Run(0, 20, s => Walking(s));

        // D10: entered after the third detection in a row with the ground point inside. The change goes with that frame.
        DateTimeOffset third = rig.DetectorCalls.Where(at =>
        {
            double left = 0.05 + ((at - PipelineRig.Start).TotalSeconds * 0.1);
            return PipelineRig.Walker(left).GroundPoint.X is >= 0.4f and <= 0.6f;
        }).ElementAt(2);
        (DateTimeOffset sentAt, TrackReport entry) = Assert.Single(rig.Tracks, t => t.Report.EnteredNow.Contains("z"));
        Assert.Equal(TrackReportPhase.Updated, entry.Phase);
        Assert.Equal(third, sentAt);
        DateTimeOffset previous = rig.Tracks.Last(t => t.At < sentAt).At;
        Assert.True(sentAt - previous < CameraPipeline.UpdateEvery, $"sent {(sentAt - previous).TotalMilliseconds} ms after the previous change");
    }

    [Fact]
    public void A_track_inside_an_exclude_zone_is_not_reported_until_it_leaves_and_is_reported_after()
    {
        // The walker starts inside the exclude zone and leaves it (ground point past 0.35) at 2.6 s.
        var rig = new PipelineRig(PipelineRig.Settings([PipelineRig.Zone("x", "exclude", 0f, 0f, 0.35f, 1f)]));

        rig.Run(0, 20, s => Walking(s));

        Assert.Equal(1, rig.TracksMade);
        (DateTimeOffset first, TrackReport confirmed) = rig.Tracks[0];
        Assert.Equal(TrackReportPhase.Confirmed, confirmed.Phase);
        Assert.True(first >= PipelineRig.At(2.6), $"reported at {first:O}, while still inside");
        Assert.Contains("x", confirmed.EnteredNow);
        Assert.Single(rig.Phase(TrackReportPhase.Ended));
    }

    [Fact]
    public void A_track_that_walks_into_an_exclude_zone_stays_reported()
    {
        // Reported early; enters the exclude zone (ground point past 0.6) at 5.1 s and walks on inside it.
        var rig = new PipelineRig(PipelineRig.Settings([PipelineRig.Zone("x", "exclude", 0.6f, 0f, 1f, 1f)]));

        rig.Run(0, 20, s => Walking(s));

        Assert.True(rig.Tracks[0].At < PipelineRig.At(2));
        (DateTimeOffset enteredAt, _) = Assert.Single(rig.Tracks, t => t.Report.EnteredNow.Contains("x"));
        Assert.True(enteredAt > PipelineRig.At(5.1));
        Assert.Contains(rig.Tracks, t => t.At > enteredAt && t.Report.Phase == TrackReportPhase.Updated);
        Assert.Contains("x", Assert.Single(rig.Phase(TrackReportPhase.Ended)).Zones.Select(v => v.ZoneId));
    }

    [Fact]
    public void A_tentative_track_is_never_reported()
    {
        var rig = new PipelineRig();
        rig.Pipeline.Trigger(PipelineRig.At(10));

        // Seen on two detections only (2.0 s and 2.2 s), one short of the three that confirm a track.
        rig.Run(0, 10, s => s is >= 2 and < 2.3 ? [PipelineRig.Walker(0.3)] : []);

        Assert.Equal(2, rig.DetectorCalls.Count(at => at >= PipelineRig.At(2) && at < PipelineRig.At(2.3)));
        Assert.Equal(0, rig.TracksMade);
        Assert.Empty(rig.Tracks);
    }

    [Fact]
    public void A_detection_under_the_minimum_size_never_reaches_the_tracker()
    {
        var rig = new PipelineRig();
        rig.Pipeline.Trigger(PipelineRig.At(10));

        // A strip 4 px high on a 180 px frame: 2 % of the height, under the camera's 3 %.
        rig.Run(0, 10, s => [new Box((float)(0.1 + (s * 0.05)), 0.78f, (float)(0.3 + (s * 0.05)), 0.795f)]);

        Assert.NotEmpty(rig.DetectorCalls);
        Assert.Equal(rig.DetectorCalls.Count, rig.Pipeline.TooSmall);
        Assert.Equal(0, rig.TracksMade);
        Assert.Empty(rig.Tracks);
    }

    [Fact]
    public void A_box_that_never_moves_is_never_reported_and_its_re_detection_makes_no_new_track()
    {
        var rig = new PipelineRig();
        rig.Pipeline.Trigger(PipelineRig.At(40));

        // A parked car: there for 5 s, gone long enough for its track to end, then found again in the same place.
        rig.Run(0, 15, s => s is < 5 or >= 10 ? [PipelineRig.Walker(0.3)] : []);

        Assert.Equal(1, rig.TracksMade);
        Assert.Equal(1, rig.Pipeline.Stationary);
        Assert.Empty(rig.Tracks);
        Assert.Equal(0, rig.Pipeline.LiveTracks);
    }

    [Fact]
    public void A_remembered_box_that_starts_moving_becomes_a_reported_track()
    {
        var rig = new PipelineRig();
        rig.Pipeline.Trigger(PipelineRig.At(40));

        rig.Run(0, 15, s => s is < 5 or >= 10 ? [PipelineRig.Walker(0.3)] : []);
        rig.Run(15, 25, s => Walking(s, from: 15, to: 22, left: 0.3));

        Assert.Equal(2, rig.TracksMade);
        TrackReport confirmed = Assert.Single(rig.Phase(TrackReportPhase.Confirmed));
        Assert.Equal(2, confirmed.Number);
        Assert.True(rig.Tracks[0].At > PipelineRig.At(15));
    }

    [Fact]
    public void A_person_who_pauses_keeps_the_detector_at_one_frame_per_second_and_keeps_the_track()
    {
        var rig = new PipelineRig();

        // Walks for 4 s, then stands still: the background takes the person in over about 7 s, and motion ends 5 s after that.
        rig.Run(0, 26, s => s < 4 ? Walking(s, left: 0.1) : [PipelineRig.Walker(0.5)]);

        Assert.False(rig.Pipeline.MotionActive);
        Assert.InRange(rig.DetectorCallsBetween(19, 25), 5, 7);
        Assert.Single(rig.Phase(TrackReportPhase.Confirmed));
        Assert.Empty(rig.Phase(TrackReportPhase.Ended));
        Assert.Equal(1, rig.TracksMade);
        Assert.Equal(1, rig.Pipeline.LiveTracks);
    }

    [Fact]
    public void A_pause_and_a_restart_in_the_same_zone_alert_only_once()
    {
        var rig = new PipelineRig(PipelineRig.Settings([PipelineRig.Zone("z", "alert", 0.3f, 0f, 0.7f, 1f)]));

        // Into the zone, a 12 s pause inside it, then on again, still inside.
        rig.Run(0, 22, s => s switch
        {
            < 4 => Walking(s, left: 0),
            < 16 => [PipelineRig.Walker(0.4)],
            < 17.5 => Walking(s, from: 16, to: 17.5, left: 0.4),
            _ => [PipelineRig.Walker(0.55)],
        });

        Assert.Equal(1, rig.TracksMade);
        Assert.Single(rig.Phase(TrackReportPhase.Confirmed));
        Assert.Equal(1, Entries(rig, "z"));
    }

    [Fact]
    public void The_ended_change_carries_the_whole_path()
    {
        var rig = new PipelineRig();

        rig.Run(0, 20, s => Walking(s));

        TrackReport confirmed = Assert.Single(rig.Phase(TrackReportPhase.Confirmed));
        TrackReport ended = Assert.Single(rig.Phase(TrackReportPhase.Ended));
        IReadOnlyList<(int Ms, Box Box)> whole = PathCodec.ReadBoxes(ended.BoxPath);
        List<(int Ms, Box Box)> sent = [.. PathCodec.ReadBoxes(confirmed.BoxPath), .. rig.Phase(TrackReportPhase.Updated).SelectMany(u => PathCodec.ReadBoxes(u.BoxPath))];

        // The confirmed change's path and every update's tail, in order, then what came after the last update: nothing is missing.
        Assert.Equal(sent, whole.Take(sent.Count));
        Assert.True(whole.Count >= sent.Count);
        Assert.Equal((int)(ended.End!.Value - ended.Start).TotalMilliseconds, whole[^1].Ms);
        Assert.Equal(whole.Count, PathCodec.ReadGround(ended.GroundPath).Count);
        Assert.True(whole.Count >= 20, $"{whole.Count} records over about 7 s");
    }

    [Fact]
    public void Each_stage_runs_once_per_frame()
    {
        var rig = new PipelineRig();
        var ran = new List<string>();
        rig.Pipeline.StageObserver = ran.Add;
        var expected = new List<string>();

        for (int i = 0; i < 60; i++)
        {
            FrameVerdict verdict = rig.Step(i / 10.0, Walking(i / 10.0));
            expected.AddRange(["motion", "detection gate"]);
            if (verdict.Due)
            {
                expected.AddRange(["tracker and zones", "best frame and path"]);
            }
        }

        Assert.NotEmpty(rig.DetectorCalls);
        Assert.Equal(expected, ran);
        Assert.Equal(["motion", "detection gate", "tracker and zones", "best frame and path"], rig.Pipeline.Stages.Select(s => s.Name));
    }
}
