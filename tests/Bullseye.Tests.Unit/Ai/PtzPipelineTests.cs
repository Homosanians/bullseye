using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Pipeline;

namespace Bullseye.Tests.Unit.Ai;

public class PtzPipelineTests
{
    private static Box[] Walking(double seconds, double from = 0, double to = 8, double left = 0.05) =>
        seconds >= from && seconds < to ? [PipelineRig.Walker(left + ((seconds - from) * 0.1))] : [];

    private static PipelineRig Ptz() => new(PipelineRig.Settings([PipelineRig.Zone("z", "alert", 0.4f, 0f, 0.6f, 1f)], ptz: true));

    [Fact]
    public void Away_from_home_zone_membership_pauses_and_detection_continues()
    {
        PipelineRig rig = Ptz();
        rig.Pipeline.SetPtz(atHome: false, moving: false);

        rig.Run(0, 20, s => Walking(s));

        Assert.Single(rig.Phase(TrackReportPhase.Confirmed));
        Assert.Single(rig.Phase(TrackReportPhase.Ended));
        Assert.All(rig.Tracks, t =>
        {
            Assert.Empty(t.Report.Zones);
            Assert.Empty(t.Report.EnteredNow);
        });
    }

    [Fact]
    public void While_moving_the_detector_runs_at_the_cap_without_motion()
    {
        PipelineRig rig = Ptz();
        rig.Pipeline.SetPtz(atHome: false, moving: true);

        // A still picture: no server motion, yet the move counts as tier 0 at the cap of 5 a second.
        rig.Run(0, 6, _ => []);

        Assert.Empty(rig.Motions);
        Assert.InRange(rig.DetectorCallsBetween(1, 5), 19, 21);
    }

    [Fact]
    public void A_move_ending_ends_the_live_tracks_and_clears_the_stationary_memory()
    {
        PipelineRig rig = Ptz();
        rig.Pipeline.Trigger(PipelineRig.At(60));

        // A parked car remembered, then a walker reported.
        rig.Run(0, 15, s => s < 5 ? [PipelineRig.Walker(0.8)] : []);
        rig.Run(15, 19, s => Walking(s, from: 15, to: 30));
        Assert.Equal(1, rig.Pipeline.Stationary);
        Assert.Equal(1, rig.Pipeline.LiveTracks);
        Assert.Empty(rig.Phase(TrackReportPhase.Ended));

        rig.Pipeline.SetPtz(atHome: false, moving: true);
        Assert.Empty(rig.Phase(TrackReportPhase.Ended));
        rig.Pipeline.SetPtz(atHome: false, moving: false);

        TrackReport ended = Assert.Single(rig.Phase(TrackReportPhase.Ended));
        Assert.Equal(2, ended.Number);
        Assert.Equal(0, rig.Pipeline.LiveTracks);
        Assert.Equal(0, rig.Pipeline.Stationary);
    }

    [Fact]
    public void Back_at_home_zones_apply_again_from_the_next_detection()
    {
        PipelineRig rig = Ptz();
        rig.Pipeline.SetPtz(atHome: false, moving: false);

        // The walker stands in the zone while the camera is away; nothing enters. Home again at 6 s, without a move.
        rig.Run(0, 2, s => Walking(s, left: 0.3));
        rig.Run(2, 6, _ => [PipelineRig.Walker(0.46)]);
        Assert.DoesNotContain(rig.Tracks, t => t.Report.EnteredNow.Count > 0);
        rig.Pipeline.SetPtz(atHome: true, moving: false);
        rig.Run(6, 10, _ => [PipelineRig.Walker(0.46)]);

        (DateTimeOffset enteredAt, TrackReport entry) = Assert.Single(rig.Tracks, t => t.Report.EnteredNow.Contains("z"));
        Assert.True(enteredAt >= PipelineRig.At(6));
        Assert.Equal("z", Assert.Single(entry.Zones).ZoneId);
        Assert.True(Assert.Single(entry.Zones).In >= PipelineRig.At(6));
    }

    [Fact]
    public void A_camera_sent_as_fixed_PTZ_switched_off_included_is_never_away_so_a_filters_zone_never_counts_the_whole_picture()
    {
        // PR 391: PTZ controls switched off send the camera as fixed (ptz false). A stray away word changes nothing: no track is flagged, so the
        // filters' "whole picture while turned" never applies to it.
        var rig = new PipelineRig(PipelineRig.Settings([PipelineRig.Zone("z", "alert", 0.4f, 0f, 0.6f, 1f)], ptz: false));
        rig.Pipeline.SetPtz(atHome: false, moving: false);
        rig.Run(0, 15, s => Walking(s));

        Assert.NotEmpty(rig.Tracks);
        Assert.All(rig.Tracks, t => Assert.False(t.Report.PtzAway));
    }

    [Fact]
    public void Track_changes_seen_away_from_home_are_flagged()
    {
        PipelineRig rig = Ptz();

        // One walk at home, a second one away from home.
        rig.Run(0, 15, s => Walking(s));
        rig.Pipeline.SetPtz(atHome: false, moving: false);
        rig.Run(15, 30, s => Walking(s, from: 15, to: 23));

        Assert.Equal(2, rig.TracksMade);
        Assert.All(rig.Tracks.Where(t => t.Report.Number == 1), t => Assert.False(t.Report.PtzAway));
        Assert.All(rig.Tracks.Where(t => t.Report.Number == 2), t => Assert.True(t.Report.PtzAway));
        Assert.Contains(rig.Tracks, t => t.Report.Number == 2 && t.Report.Phase == TrackReportPhase.Ended);
    }

    [Fact]
    public void A_person_not_yet_seen_moving_is_reported_when_a_move_not_ours_ends_their_track()
    {
        // Fence, 2026-11-18: a person confirmed but short of the moved test when the camera turned away; the move's end ended their track, and it
        // left no object and no event.
        PipelineRig rig = Ptz();
        rig.Pipeline.Trigger(PipelineRig.At(60));
        rig.Run(0, 3, _ => [PipelineRig.Walker(0.3)]);
        Assert.Equal(1, rig.Pipeline.LiveTracks);
        Assert.Empty(rig.Tracks);

        rig.Pipeline.SetPtz(atHome: false, moving: true);
        rig.Pipeline.SetPtz(atHome: false, moving: false);

        TrackReport ended = Assert.Single(rig.Tracks).Report;
        Assert.Equal(TrackReportPhase.Ended, ended.Phase);
        Assert.Equal(CameraPipeline.KeptAtPtzEnd, ended.Label);
        Assert.NotNull(ended.End);
        Assert.NotEmpty(ended.BoxPath);
        Assert.NotEmpty(ended.BestFrameJpeg);
        Assert.Equal(0, rig.Pipeline.LiveTracks);
    }

    [Fact]
    public void A_standing_vehicle_ended_by_a_move_stays_unreported_and_autotracks_own_move_ends_no_track()
    {
        Func<DecodedFrame, float, IReadOnlyList<Detection>> blob = PipelineRig.ColorBlob();
        var cars = new PipelineRig(PipelineRig.Settings(ptz: true), (frame, floor) => [.. blob(frame, floor).Select(d => d with { Label = "vehicle", SubLabel = "car" })]);
        cars.Pipeline.Trigger(PipelineRig.At(60));
        cars.Run(0, 3, _ => [PipelineRig.Walker(0.3)]);
        Assert.Equal(1, cars.Pipeline.LiveTracks);
        cars.Pipeline.SetPtz(atHome: false, moving: true);
        cars.Pipeline.SetPtz(atHome: false, moving: false);

        // The stationary memory for a parked car: no event at each move.
        Assert.Empty(cars.Tracks);
        Assert.Equal(0, cars.Pipeline.LiveTracks);

        // Autotrack's own move keeps the person's track: nothing ends, nothing is reported yet.
        PipelineRig rig = Ptz();
        rig.Pipeline.Trigger(PipelineRig.At(60));
        rig.Run(0, 3, _ => [PipelineRig.Walker(0.3)]);
        rig.Pipeline.SetPtz(atHome: false, moving: true, ownMove: true);
        rig.Pipeline.SetPtz(atHome: false, moving: false, ownMove: true);
        Assert.Empty(rig.Tracks);
        Assert.Equal(1, rig.Pipeline.LiveTracks);
    }

    [Fact]
    public void A_person_seated_in_view_is_not_kept_at_each_move_unless_followed()
    {
        // Seated for 15 s, then a patrol's move: a standing person, no event at every stop.
        PipelineRig rig = Ptz();
        rig.Pipeline.Trigger(PipelineRig.At(60));
        rig.Run(0, 15, _ => [PipelineRig.Walker(0.3)]);
        rig.Pipeline.SetPtz(atHome: false, moving: true);
        rig.Pipeline.SetPtz(atHome: false, moving: false);
        Assert.Empty(rig.Tracks);
        Assert.Equal(0, rig.Pipeline.LiveTracks);

        // The same seated person, once followed by autotrack: the camera turned for them, so they are kept.
        PipelineRig followed = Ptz();
        followed.Pipeline.Trigger(PipelineRig.At(60));
        followed.Run(0, 15, _ => [PipelineRig.Walker(0.3)]);
        followed.Pipeline.Follow(0.34f, 0.6f, ["person"]);
        followed.Pipeline.StopFollow();
        followed.Pipeline.SetPtz(atHome: false, moving: true);
        followed.Pipeline.SetPtz(atHome: false, moving: false);
        Assert.True(Assert.Single(followed.Tracks).Report.LateKept);
    }

    [Fact]
    public void A_late_kept_report_says_so_and_a_live_report_does_not()
    {
        PipelineRig rig = Ptz();
        rig.Pipeline.Trigger(PipelineRig.At(60));
        rig.Run(0, 3, _ => [PipelineRig.Walker(0.3)]);
        rig.Pipeline.SetPtz(atHome: false, moving: true);
        rig.Pipeline.SetPtz(atHome: false, moving: false);
        Assert.True(Assert.Single(rig.Tracks).Report.LateKept);

        // A walker reported live, then ended by a move: an ordinary end.
        PipelineRig walked = Ptz();
        walked.Run(0, 5, s => Walking(s));
        walked.Pipeline.SetPtz(atHome: false, moving: true);
        walked.Pipeline.SetPtz(atHome: false, moving: false);
        Assert.NotEmpty(walked.Phase(TrackReportPhase.Ended));
        Assert.All(walked.Tracks, t => Assert.False(t.Report.LateKept));
    }

    [Fact]
    public void A_vehicle_once_followed_is_kept_when_the_return_move_ends_it_after_the_follow_stopped()
    {
        // Autotrack ends a follow (Stop: the follow is cleared on the AI host) and then sends the camera back; that move, not its own, ends the track.
        Func<DecodedFrame, float, IReadOnlyList<Detection>> blob = PipelineRig.ColorBlob();
        var rig = new PipelineRig(PipelineRig.Settings(ptz: true), (frame, floor) => [.. blob(frame, floor).Select(d => d with { Label = "vehicle", SubLabel = "car" })]);
        rig.Pipeline.Trigger(PipelineRig.At(60));
        rig.Run(0, 3, _ => [PipelineRig.Walker(0.3)]);
        long number = rig.Pipeline.Follow(0.34f, 0.6f, ["vehicle"]).Number;
        rig.Run(3, 4, _ => [PipelineRig.Walker(0.3)]);
        rig.Pipeline.StopFollow();
        Assert.Null(rig.Pipeline.Followed);

        rig.Pipeline.SetPtz(atHome: false, moving: true);
        rig.Pipeline.SetPtz(atHome: true, moving: false);

        TrackReport ended = Assert.Single(rig.Tracks).Report;
        Assert.Equal((number, TrackReportPhase.Ended, true), (ended.Number, ended.Phase, ended.LateKept));
    }

    [Fact]
    public void A_person_held_back_by_a_home_exclusion_zone_stays_unreported_though_seen_during_a_foreign_move()
    {
        // The person stands inside an exclusion zone at home; a move not ours starts, and they are matched while it runs (no zone is read then).
        PipelineRig rig = new(PipelineRig.Settings([PipelineRig.Zone("x", "exclude", 0f, 0f, 0.5f, 1f)], ptz: true));
        rig.Pipeline.Trigger(PipelineRig.At(60));
        rig.Run(0, 3, _ => [PipelineRig.Walker(0.3)]);
        rig.Pipeline.SetPtz(atHome: false, moving: true);
        rig.Run(3, 4, _ => [PipelineRig.Walker(0.3)]);
        Assert.Equal(1, rig.Pipeline.LiveTracks);

        rig.Pipeline.SetPtz(atHome: false, moving: false);

        Assert.Empty(rig.Tracks);
        Assert.Equal(0, rig.Pipeline.LiveTracks);
    }
}
