using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Domain.Tracking;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// Filters rework F7, <c>detection.keep_weak</c>: with a floor, the detector keeps tracks the camera's threshold would never start, marked
/// weak; a weak track that passes the threshold ends and goes on as a new track that is not weak. Without one, nothing changes.
/// </summary>
public sealed class WeakDetectionPipelineTests
{
    /// <summary>The walker crosses the picture for 8 s; the detector is unsure of it (0.3) for the first 4 s, then sure (0.8).</summary>
    private static Box[] Walking(double seconds) => seconds < 8 ? [PipelineRig.Walker(0.05 + (seconds * 0.1))] : [];

    private static PipelineRig Rig(float weakFloor) =>
        new(PipelineRig.Settings() with { WeakFloor = weakFloor }, Scored(PipelineRig.ColorBlob()));

    private static Func<Bullseye.Ai.Domain.Decode.DecodedFrame, float, IReadOnlyList<Detection>> Scored(Func<Bullseye.Ai.Domain.Decode.DecodedFrame, float, IReadOnlyList<Detection>> detect) =>
        (frame, floor) =>
        {
            float score = frame.At < PipelineRig.At(4) ? 0.3f : 0.8f;
            return [.. detect(frame, floor).Select(d => d with { Score = score })];
        };

    [Fact]
    public void Off_the_tracker_keeps_its_thresholds_and_an_unsure_track_is_never_reported()
    {
        Assert.Equal(0f, PipelineRig.Settings().WeakFloor);
        var rig = Rig(weakFloor: 0);

        rig.Run(0, 14, Walking);

        // Only the sure part is a track, as before: nothing reported before 4 s, nothing weak.
        TrackReport confirmed = Assert.Single(rig.Phase(TrackReportPhase.Confirmed));
        Assert.True(confirmed.Start >= PipelineRig.At(4));
        Assert.All(rig.Tracks, t => Assert.False(t.Report.Weak));
    }

    [Fact]
    public void On_an_unsure_track_is_reported_weak_and_ends_when_it_passes_the_threshold_going_on_as_a_new_track()
    {
        var rig = Rig(weakFloor: 0.2f);

        rig.Run(0, 14, Walking);

        TrackReport[] confirmed = [.. rig.Phase(TrackReportPhase.Confirmed)];
        TrackReport[] ended = [.. rig.Phase(TrackReportPhase.Ended)];
        Assert.Equal(2, confirmed.Length);
        Assert.Equal(2, ended.Length);

        // The weak part: from the start, weak at every report, ended before the threshold was passed.
        TrackReport weak = confirmed[0];
        Assert.True(weak.Weak);
        Assert.True(weak.Start < PipelineRig.At(4));
        Assert.All(rig.Tracks.Where(t => t.Report.Number == weak.Number), t => Assert.True(t.Report.Weak));
        Assert.True(ended.Single(r => r.Number == weak.Number).End < PipelineRig.At(4.01));

        // The sure part: its own number, from when it passed, never weak.
        TrackReport strong = confirmed[1];
        Assert.False(strong.Weak);
        Assert.NotEqual(weak.Number, strong.Number);
        Assert.True(strong.Start >= PipelineRig.At(4));
        Assert.All(rig.Tracks.Where(t => t.Report.Number == strong.Number), t => Assert.False(t.Report.Weak));
    }

    [Fact]
    public void The_weak_options_start_tracks_from_the_floor_and_call_strong_what_the_threshold_would_start()
    {
        ByteTracker.Options strong = ByteTracker.Options.FromMinScore(0.5f);
        ByteTracker.Options weak = ByteTracker.Options.KeepingWeak(0.5f, 0.2f);

        Assert.Equal(0.2f, weak.High);
        Assert.Equal(0.2f, weak.NewTrack);
        Assert.Equal(strong.Low, weak.Low);
        Assert.False(strong.Strong(0.55f));
        Assert.True(strong.Strong(0.6f));
        Assert.Throws<ArgumentOutOfRangeException>(() => ByteTracker.Options.KeepingWeak(0.5f, 0.05f));
        Assert.Throws<ArgumentOutOfRangeException>(() => ByteTracker.Options.KeepingWeak(0.5f, 0.35f));
    }
}
