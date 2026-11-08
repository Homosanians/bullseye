using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Domain.Tracking;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// Filters rework F7, <c>detection.keep_weak</c>: the camera's tracker stays exactly as with the setting off and is the only source of
/// strong tracks and of the stationary memory; a second tracker keeps, as weak tracks, the detections below the least score it left.
/// </summary>
public sealed class WeakDetectionPipelineTests
{
    /// <summary>One scripted object at a time: where it is and how sure the detector is of it.</summary>
    internal readonly record struct Seen(Box Box, float Score, string Label = "person");

    /// <summary>The walker at <paramref name="left"/>.</summary>
    private static Seen Walker(double left, float score, string label = "person") => new(PipelineRig.Walker(left), score, label);

    /// <summary>
    /// The scenarios: each says what the detector sees at a time. The first three are the review's: a single sure detection among unsure
    /// ones, a lost track met again by unsure detections, and an unsure object standing where a sure one then appears.
    /// </summary>
    public static TheoryData<string> Scenarios => [.. Script.Keys];

    private static readonly Dictionary<string, Func<double, Seen[]>> Script = new(StringComparer.Ordinal)
    {
        ["one sure detection among unsure ones"] = s => s < 6 ? [Walker(0.05 + (s * 0.1), Math.Abs(s - 2) < 0.05 ? 0.9f : 0.3f)] : [],
        ["a lost track met again by unsure detections"] = s => s switch
        {
            < 3 => [Walker(0.05 + (s * 0.1), 0.8f)],
            < 5 => [],
            < 7 => [Walker(0.05 + (s * 0.1), 0.35f)],
            < 10 => [Walker(0.05 + (s * 0.1), 0.8f)],
            _ => [],
        },
        ["an unsure object standing where a sure one then appears"] = s => s switch
        {
            < 3 => [Walker(0.4, 0.3f)],
            < 5 => [],
            < 9 => [Walker(0.4 + ((s - 5) * 0.08), 0.8f)],
            _ => [],
        },
        ["a sure walk beside an unsure one"] = s => s < 8 ? [Walker(0.05 + (s * 0.1), 0.8f), Walker(0.8 - (s * 0.05), 0.25f, "vehicle")] : [],
        ["a score that wavers around the least score"] = s => s < 8 ? [Walker(0.05 + (s * 0.1), (int)(s * 5) % 3 == 0 ? 0.45f : 0.65f)] : [],
        ["an unsure object over a sure one"] = s => s < 8 ? [Walker(0.05 + (s * 0.1), 0.8f), Walker(0.06 + (s * 0.1), 0.3f)] : [],
    };

    private static PipelineRig Rig(string scenario, float weakFloor)
    {
        Func<double, Seen[]> script = Script[scenario];
        var rig = new PipelineRig(
            PipelineRig.Settings(always: true) with { WeakFloor = weakFloor },
            (frame, _) => [.. script((frame.At - PipelineRig.Start).TotalSeconds).Select(seen => new Detection(seen.Box, seen.Score, seen.Label, null))]);
        rig.Run(0, 16, s => [.. script(s).Select(seen => seen.Box)]);
        return rig;
    }

    /// <summary>A strong report as the control host would store it, its number read as the order the track first came.</summary>
    private static string[] Strong(PipelineRig rig)
    {
        var order = new Dictionary<long, int>();
        return
        [
            .. rig.Tracks.Where(t => !t.Report.Weak).Select(t =>
            {
                TrackReport r = t.Report;
                int n = order.TryGetValue(r.Number, out int known) ? known : order[r.Number] = order.Count;
                return string.Join('|', t.At.ToUnixTimeMilliseconds(), n, r.Phase, r.Label, r.MaxScore, r.Start.ToUnixTimeMilliseconds(),
                    r.End?.ToUnixTimeMilliseconds(), Convert.ToHexString(r.BoxPath), Convert.ToHexString(r.GroundPath), string.Join(',', r.EnteredNow),
                    string.Join(',', r.Zones.Select(z => $"{z.ZoneId}:{z.In.ToUnixTimeMilliseconds()}:{z.Out?.ToUnixTimeMilliseconds()}")),
                    r.BestFrameAt?.ToUnixTimeMilliseconds(), r.BestFrameJpeg.Length > 0, r.PtzAway);
            }),
        ];
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void The_camera_s_tracks_are_the_same_with_weak_detections_kept_or_not(string scenario)
    {
        PipelineRig off = Rig(scenario, weakFloor: 0);
        PipelineRig on = Rig(scenario, weakFloor: 0.2f);

        Assert.Equal(Strong(off), Strong(on));
        Assert.Equal(off.DetectorCalls, on.DetectorCalls);
        Assert.All(off.Tracks, t => Assert.False(t.Report.Weak));
    }

    [Fact]
    public void Unsure_detections_the_camera_s_tracker_left_make_a_weak_track_with_one_small_picture()
    {
        PipelineRig on = Rig("a sure walk beside an unsure one", weakFloor: 0.2f);

        TrackReport[] weak = [.. on.Tracks.Select(t => t.Report).Where(r => r.Weak)];
        Assert.NotEmpty(weak);
        Assert.All(weak, r => Assert.Equal("vehicle", r.Label));
        Assert.All(weak, r => Assert.True(r.MaxScore < 0.5f));
        Assert.Single(weak, r => r.BestFrameJpeg.Length > 0);
        Assert.Single(weak, r => r.Phase == TrackReportPhase.Confirmed);
        Assert.Single(weak, r => r.Phase == TrackReportPhase.Ended);
    }

    [Fact]
    public void An_unsure_object_over_a_sure_one_is_not_kept_apart()
    {
        PipelineRig on = Rig("an unsure object over a sure one", weakFloor: 0.2f);

        Assert.DoesNotContain(on.Tracks, t => t.Report.Weak);
    }

    [Fact]
    public void A_weak_track_never_enters_the_stationary_memory()
    {
        PipelineRig on = Rig("an unsure object standing where a sure one then appears", weakFloor: 0.2f);
        PipelineRig off = Rig("an unsure object standing where a sure one then appears", weakFloor: 0);

        Assert.Equal(off.Pipeline.Stationary, on.Pipeline.Stationary);
        Assert.Equal(
            off.Phase(TrackReportPhase.Confirmed).Select(r => r.Start),
            on.Tracks.Select(t => t.Report).Where(r => !r.Weak && r.Phase == TrackReportPhase.Confirmed).Select(r => r.Start));
    }

    [Fact]
    public void The_weak_options_start_tracks_from_the_floor_and_the_camera_s_stay_as_they_were()
    {
        ByteTracker.Options weak = ByteTracker.Options.Weak(0.2f);

        Assert.Equal((0.2f, 0.2f, 0.1f), (weak.High, weak.NewTrack, weak.Low));
        Assert.Equal(0f, PipelineRig.Settings().WeakFloor);
        Assert.Throws<ArgumentOutOfRangeException>(() => ByteTracker.Options.Weak(0.05f));
        Assert.Throws<ArgumentOutOfRangeException>(() => ByteTracker.Options.Weak(0.35f));
    }

    [Fact]
    public void A_thumbnail_is_at_most_320_pixels_on_its_long_side()
    {
        var frame = new DecodedFrame(PipelineRig.Start, 640, 360, new byte[640 * 360 * 3], new Bullseye.Ai.Domain.Frames.GreyPlane(160, 90, new byte[160 * 90]));
        DecodedFrame small = Bullseye.Ai.Domain.BestFrame.FrameThumbnail.Of(frame, CameraPipeline.WeakThumbnailSide);

        Assert.Equal((320, 180), (small.Width, small.Height));
        Assert.Same(small, Bullseye.Ai.Domain.BestFrame.FrameThumbnail.Of(small, 320));
    }
}
