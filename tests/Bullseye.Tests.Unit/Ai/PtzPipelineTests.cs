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
}
