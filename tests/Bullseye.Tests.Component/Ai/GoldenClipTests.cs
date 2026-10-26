using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Tracking;
using Bullseye.Ai.Inference;

namespace Bullseye.Tests.Component.Ai;

/// <summary>
/// The golden regression test (D19, Review Focus 6): each shipped model, on ONNX Runtime's CPU execution provider with one
/// thread, over the owner's four clips at 5 fps, tracked by the 1d tracker at the default <c>detection.min_score</c> of 0.5,
/// against that model's <c>tests/fixtures/detect/&lt;model&gt;.tracks.json</c>. Within tolerance: the track count per clip exact,
/// each track matched by one of its label whose first and last frames are within 2, no track left over, and on every frame
/// where both are alive the same frames matched, at an IoU of at least 0.5. The clips are checked against <c>clips.sha256</c>
/// and never leave this machine; the expected tracks are boxes
/// and labels only. Set <c>BULLSEYE_GOLDEN_RECORD=1</c> to record the expected tracks again (the owner checks them by eye).
/// The frames come from the <c>ffmpeg</c> binary until Task 8's <c>FfmpegDecoder</c> exists; the tolerance absorbs the difference.
/// </summary>
public class GoldenClipTests
{
    private const int Fps = 5;
    private const float MinScore = 0.5f;
    private const float Floor = 0.1f;
    private const int FirstFrameTolerance = 2;
    private const float BoxIoU = 0.5f;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static TheoryData<string> ShippedModels => DetectorRig.ShippedModels;

    [ModelsTheory(needsClips: true)]
    [MemberData(nameof(ShippedModels))]
    public void The_golden_clip_gives_the_recorded_tracks_within_tolerance(string model)
    {
        IReadOnlyList<(string Clip, string Sha256)> clips = Clips();
        using IDetector detector = DetectorRig.Load(model, [InferenceRuntimes.Cpu]);
        var actual = new GoldenRecord(model, DetectorRig.Entry(model).Version, Fps, MinScore, [.. clips.Select(clip => Run(detector, clip.Clip, clip.Sha256))]);

        string expectedPath = Path.Combine(DetectorRig.RepositoryRoot, "tests", "fixtures", "detect", model + ".tracks.json");
        if (Environment.GetEnvironmentVariable("BULLSEYE_GOLDEN_RECORD") == "1")
        {
            File.WriteAllText(expectedPath, Write(actual));
            return;
        }

        Assert.True(File.Exists(expectedPath), $"{expectedPath} is not recorded yet: run this test once with BULLSEYE_GOLDEN_RECORD=1 and check the tracks by eye.");
        GoldenRecord expected = JsonSerializer.Deserialize<GoldenRecord>(File.ReadAllText(expectedPath), Json)!;
        foreach (GoldenClip want in expected.Clips)
        {
            GoldenClip got = Assert.Single(actual.Clips, c => c.Clip == want.Clip);
            Compare(want, got);
        }
    }

    private static void Compare(GoldenClip want, GoldenClip got)
    {
        Assert.True(want.Tracks.Count == got.Tracks.Count, $"{want.Clip}: {got.Tracks.Count} tracks, {want.Tracks.Count} recorded. Got: {Describe(got)}");
        var unmatched = new List<GoldenTrack>(got.Tracks);
        foreach (GoldenTrack track in want.Tracks)
        {
            GoldenTrack? match = unmatched
                .Where(candidate => candidate.Label == track.Label && Math.Abs(candidate.FirstFrame - track.FirstFrame) <= FirstFrameTolerance)
                .OrderByDescending(candidate => MeanIoU(track, candidate))
                .FirstOrDefault();
            Assert.True(match is not null, $"{want.Clip}: no {track.Label} track starts within {FirstFrameTolerance} frames of frame {track.FirstFrame}. Got: {Describe(got)}");
            unmatched.Remove(match);
            string name = $"{want.Clip}: the {track.Label} track of frames {track.FirstFrame}-{track.LastFrame} (got {match.FirstFrame}-{match.LastFrame})";
            Assert.True(Math.Abs(match.LastFrame - track.LastFrame) <= FirstFrameTolerance, $"{name} ends more than {FirstFrameTolerance} frames away.");

            // Every frame of both tracks where both are alive: matched in one is matched in the other, at an IoU of 0.5 or more.
            int from = Math.Max(track.FirstFrame, match.FirstFrame);
            int to = Math.Min(track.LastFrame, match.LastFrame);
            Dictionary<int, float[]> expectedBoxes = track.Boxes.ToDictionary(b => (int)b[0], b => b);
            Dictionary<int, float[]> actualBoxes = match.Boxes.ToDictionary(b => (int)b[0], b => b);
            for (int frame = from; frame <= to; frame++)
            {
                bool wanted = expectedBoxes.TryGetValue(frame, out float[]? box);
                bool found = actualBoxes.TryGetValue(frame, out float[]? other);
                Assert.True(wanted == found, $"{name} is {(wanted ? "missing" : "matched without")} a box at frame {frame}.");
                if (wanted)
                {
                    float iou = Box.IoU(new Box(box![1], box[2], box[3], box[4]), new Box(other![1], other[2], other[3], other[4]));
                    Assert.True(iou >= BoxIoU, $"{name} has an IoU of {iou:0.00} at frame {frame}.");
                }
            }
        }

        Assert.True(unmatched.Count == 0, $"{want.Clip}: tracks no recording has: {string.Join("; ", unmatched.Select(t => $"{t.Label} {t.FirstFrame}-{t.LastFrame}"))}.");
    }

    private static float MeanIoU(GoldenTrack a, GoldenTrack b)
    {
        Dictionary<int, float[]> boxes = b.Boxes.ToDictionary(x => (int)x[0], x => x);
        float[] ious = [.. a.Boxes.Where(x => boxes.ContainsKey((int)x[0])).Select(x =>
        {
            float[] y = boxes[(int)x[0]];
            return Box.IoU(new Box(x[1], x[2], x[3], x[4]), new Box(y[1], y[2], y[3], y[4]));
        })];
        return ious.Length == 0 ? 0f : ious.Average();
    }

    private static string Describe(GoldenClip clip) => string.Join("; ", clip.Tracks.Select(t => $"{t.Label} {t.FirstFrame}-{t.LastFrame}"));

    /// <summary>One clip through decode, the detector and the tracker; the confirmed tracks with their matched boxes per frame.</summary>
    private static GoldenClip Run(IDetector detector, string clip, string sha256)
    {
        string path = Path.Combine(DetectorRig.ClipsDirectory, clip);
        using (FileStream stream = File.OpenRead(path))
        {
            Assert.True(string.Equals(sha256, Convert.ToHexStringLower(SHA256.HashData(stream)), StringComparison.OrdinalIgnoreCase), $"{clip} differs from tests/fixtures/detect/clips.sha256.");
        }

        long next = 0;
        var tracker = new ByteTracker(ByteTracker.Options.FromMinScore(MinScore), () => ++next);
        var tracks = new SortedDictionary<long, GoldenTrack>();
        int frames = 0;
        DateTimeOffset last = DateTimeOffset.UnixEpoch;
        foreach (Bullseye.Ai.Domain.Decode.DecodedFrame frame in DetectorRig.Frames(path, Fps))
        {
            frames++;
            last = frame.At;
            Collect(tracks, tracker.Step(frame.At, detector.Detect(frame, Floor)));
        }

        Collect(tracks, tracker.EndAll(last.AddSeconds(10)));
        return new GoldenClip(clip, frames, [.. tracks.Values.OrderBy(t => t.FirstFrame).ThenBy(t => t.Label, StringComparer.Ordinal)]);
    }

    private static void Collect(SortedDictionary<long, GoldenTrack> tracks, IReadOnlyList<TrackUpdate> updates)
    {
        foreach (TrackUpdate update in updates)
        {
            int at = Frame(update.At);
            if (!tracks.TryGetValue(update.Number, out GoldenTrack? track))
            {
                track = new GoldenTrack(update.Label, Frame(update.Start), at, []);
                tracks[update.Number] = track;
            }

            if (update.Phase is TrackPhase.Confirmed or TrackPhase.Updated && update.Matched)
            {
                track.Boxes.Add([at, Round(update.Box.X1), Round(update.Box.Y1), Round(update.Box.X2), Round(update.Box.Y2)]);
                tracks[update.Number] = track with { LastFrame = at };
            }
        }
    }

    private static int Frame(DateTimeOffset at) => (int)Math.Round((at - DateTimeOffset.UnixEpoch).TotalMilliseconds * Fps / 1000.0);

    private static float Round(float value) => MathF.Round(value, 4);

    private static IReadOnlyList<(string Clip, string Sha256)> Clips() =>
    [
        .. File.ReadAllLines(Path.Combine(DetectorRig.RepositoryRoot, "tests", "fixtures", "detect", "clips.sha256"))
            .Where(line => line.Trim().Length > 0)
            .Select(line => line.Split(' ', 2, StringSplitOptions.TrimEntries))
            .Select(parts => (parts[1].TrimStart('*'), parts[0])),
    ];

    /// <summary>One line per track, so the owner can read the file and a review diff shows which track changed.</summary>
    private static string Write(GoldenRecord record)
    {
        var text = new System.Text.StringBuilder();
        text.Append("{\n");
        text.Append(System.Globalization.CultureInfo.InvariantCulture, $"  \"model\": {JsonSerializer.Serialize(record.Model)},\n  \"version\": {JsonSerializer.Serialize(record.Version)},\n");
        text.Append(System.Globalization.CultureInfo.InvariantCulture, $"  \"fps\": {record.Fps},\n  \"minScore\": {record.MinScore.ToString(System.Globalization.CultureInfo.InvariantCulture)},\n  \"clips\": [\n");
        for (int c = 0; c < record.Clips.Count; c++)
        {
            GoldenClip clip = record.Clips[c];
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"    {{\n      \"clip\": {JsonSerializer.Serialize(clip.Clip)},\n      \"frames\": {clip.Frames},\n      \"tracks\": [\n");
            for (int t = 0; t < clip.Tracks.Count; t++)
            {
                text.Append("        ").Append(JsonSerializer.Serialize(clip.Tracks[t], Json)).Append(t < clip.Tracks.Count - 1 ? ",\n" : "\n");
            }

            text.Append("      ]\n    }").Append(c < record.Clips.Count - 1 ? ",\n" : "\n");
        }

        text.Append("  ]\n}\n");
        return text.ToString();
    }

    /// <summary>A model's expected tracks on every clip.</summary>
    public sealed record GoldenRecord(string Model, string Version, int Fps, float MinScore, IReadOnlyList<GoldenClip> Clips);

    public sealed record GoldenClip(string Clip, int Frames, IReadOnlyList<GoldenTrack> Tracks);

    /// <summary>A confirmed track: its label, the frame it was first seen and last matched, and [frame, x1, y1, x2, y2] per matched frame (fractions).</summary>
    public sealed record GoldenTrack(string Label, int FirstFrame, int LastFrame, List<float[]> Boxes);
}
