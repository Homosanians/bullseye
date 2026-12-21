using System.Globalization;
using System.Text.Json;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Motion;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Inference;
using Bullseye.Control.Domain.Settings;
using Xunit.Abstractions;

namespace Bullseye.Tests.Component.Ai;

/// <summary>
/// The short-pass bench: how many of the people and animals that cross a camera's view become an event, and how many events
/// match nothing that crossed. A set's clips run back to back, on the set's own timeline, through one camera's real pipeline
/// (tracker and reporting rules) with a shipped model, under every variant the set asks for: each detector rate, in the clips'
/// own pixels and, when the set names the camera's picture, in its shape. The detector runs on every frame due at the rate:
/// what wakes it is not measured here.
/// <para>
/// A set is a folder outside git holding a <c>passes.json</c> (see <see cref="PassSet"/>) and its clips, named by
/// <c>BULLSEYE_SHORT_PASSES</c>; clips that show people stay out of git. Without a set the bench is skipped. It prints a line per
/// variant and fails only when a variant catches a smaller share of the passes than the set's <c>floor</c>.
/// </para>
/// </summary>
public class ShortPassBench(ITestOutputHelper output)
{
    /// <summary>The folder of a set: its <c>passes.json</c> and the clips it names.</summary>
    public const string Variable = "BULLSEYE_SHORT_PASSES";

    // An event matches a pass when it starts within this of the pass: a track is reported a little after the first sight.
    private static readonly TimeSpan Slack = TimeSpan.FromSeconds(1);

    [ShortPassFact]
    public void Each_variant_says_how_many_passes_became_events_and_how_many_events_matched_none()
    {
        string folder = Environment.GetEnvironmentVariable(Variable)!;
        PassSet set = PassSet.Read(Path.Combine(folder, "passes.json"));
        using IDetector detector = DetectorRig.Load(set.Model, [InferenceRuntimes.Cpu]);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{set.Passes.Count} passes in {set.Clips.Count} clips; {set.Model}, score {set.MinScore}"));
        var failures = new List<string>();

        foreach (int fps in set.Fps)
        {
            foreach ((int Width, int Height)? picture in set.Picture is null ? [null] : new[] { null, set.Picture })
            {
                List<TrackReport> events = [.. Run(detector, folder, set, fps, picture).Where(report => set.Labels.Count == 0 || set.Labels.Contains(report.Label))];
                Pass[] missed = [.. set.Passes.Where(pass => !events.Any(report => Matches(report, pass)))];
                int caught = set.Passes.Count - missed.Length;
                TrackReport[] unmatched = [.. events.Where(report => !set.Passes.Any(pass => Matches(report, pass)))];
                int empty = unmatched.Length;
                string variant = $"{fps} fps, {(picture is { } shape ? $"in the picture's shape {shape.Width} x {shape.Height}" : "in the clips' own pixels")}";
                double share = set.Passes.Count == 0 ? 0 : (double)caught / set.Passes.Count;
                output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{variant}: {caught} of {set.Passes.Count} passes became events ({share:P0}), {empty} events matched no pass"));
                if (missed.Length > 0)
                {
                    output.WriteLine($"  missed: {string.Join(", ", missed.Select(pass => string.Create(CultureInfo.InvariantCulture, $"{pass.Label} at {pass.From:0.#} s")))}");
                }

                if (unmatched.Length > 0)
                {
                    output.WriteLine($"  matched no pass: {string.Join(", ", unmatched.Select(report => string.Create(CultureInfo.InvariantCulture, $"{report.Label} at {(report.Start - DateTimeOffset.UnixEpoch).TotalSeconds:0.#} s")))}");
                }

                if (set.Floor is { } floor && set.Passes.Count > 0 && share < floor)
                {
                    failures.Add(string.Create(CultureInfo.InvariantCulture, $"{variant}: {caught} of {set.Passes.Count} is under the floor {floor:P0}"));
                }
            }
        }

        Assert.Empty(failures);
    }

    private static bool Matches(TrackReport report, Pass pass) =>
        string.Equals(report.Label, pass.Label, StringComparison.Ordinal)
        && report.Start >= At(pass.From) - Slack && report.Start <= At(pass.To) + Slack;

    private static DateTimeOffset At(double seconds) => DateTimeOffset.UnixEpoch.AddSeconds(seconds);

    // The set's clips in order through one camera's pipeline at the rate, every due frame detected: the confirmed tracks.
    private static List<TrackReport> Run(IDetector detector, string folder, PassSet set, int fps, (int Width, int Height)? picture)
    {
        var sink = new Sink();
        long numbers = 0;

        // The built-in defaults but the rate and the score the set asks for; every label, no zones, the detector always on.
        EffectiveSettings defaults = BuiltInDefaults.Settings;
        var settings = new CameraSettings("bench", MotionSource.Camera, defaults.MotionSensitivity, defaults.MotionEventSensitivity, fps, [], (float)set.MinScore, (float)(defaults.DetectionMinBoxHeight / 100), [], Ptz: false, Always: true);
        var pipeline = new CameraPipeline(settings, () => ++numbers, sink);
        var identity = new DetectorIdentity(detector.Model, detector.ModelVersion);
        foreach (PassClip clip in set.Clips.OrderBy(clip => clip.At))
        {
            string file = Path.Combine(folder, clip.File);
            Assert.True(File.Exists(file), $"{clip.File} is missing");
            foreach (DecodedFrame frame in DetectorRig.Frames(file, fps, picture, At(clip.At)))
            {
                if (pipeline.OnDecoded(frame).Due)
                {
                    pipeline.OnDetections(frame, detector.Detect(frame, CameraPipeline.DetectorFloor), identity);
                }
            }
        }

        pipeline.EndAll();
        return [.. sink.Tracks.Where(report => report.Phase == TrackReportPhase.Confirmed && !report.Weak)];
    }

    private sealed class Sink : IPipelineSink
    {
        public List<TrackReport> Tracks { get; } = [];

        public void Motion(string cameraId, MotionChange change)
        {
        }

        public void Track(TrackReport report) => Tracks.Add(report);

        public byte[] EncodeBestFrame(DecodedFrame frame) => [];
    }
}

/// <summary>
/// A set's <c>passes.json</c>, one camera's footage:
/// <code>
/// { "picture": [1920, 1080], "labels": ["person"], "fps": [5, 10], "floor": 0.8,
///   "clips": [ { "file": "a.mp4", "at": 0 }, { "file": "b.mp4", "at": 60.04 } ],
///   "passes": [ { "label": "person", "from": 12.5, "to": 14.0 } ] }
/// </code>
/// Times are seconds on the set's timeline; a clip's <c>at</c> is where it starts on it. Every crossing of a label the set
/// covers goes in as a pass, so an event that matches none is one with nothing behind it. <c>labels</c> are the labels the passes
/// cover (all when left out): events of other labels are not counted. <c>picture</c> is the camera's main stream size, for clips
/// of its sub stream. <c>model</c>, <c>fps</c> and <c>min_score</c> default to the built-in settings; <c>floor</c>, the least share
/// of passes each variant must catch, is optional.
/// </summary>
internal sealed record PassSet(
    string Model,
    IReadOnlyList<int> Fps,
    double MinScore,
    double? Floor,
    (int Width, int Height)? Picture,
    IReadOnlyList<string> Labels,
    IReadOnlyList<PassClip> Clips,
    IReadOnlyList<Pass> Passes)
{
    public static PassSet Read(string file)
    {
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(file));
        JsonElement root = json.RootElement;
        EffectiveSettings defaults = BuiltInDefaults.Settings;
        return new PassSet(
            root.TryGetProperty("model", out JsonElement model) ? model.GetString()! : defaults.DetectionModel,
            root.TryGetProperty("fps", out JsonElement fps) ? [.. fps.EnumerateArray().Select(rate => rate.GetInt32())] : [defaults.DetectionRateFps],
            root.TryGetProperty("min_score", out JsonElement score) ? score.GetDouble() : defaults.DetectionMinScore,
            root.TryGetProperty("floor", out JsonElement floor) ? floor.GetDouble() : null,
            root.TryGetProperty("picture", out JsonElement picture) ? (picture[0].GetInt32(), picture[1].GetInt32()) : null,
            root.TryGetProperty("labels", out JsonElement labels) ? [.. labels.EnumerateArray().Select(label => label.GetString()!)] : [],
            [.. root.GetProperty("clips").EnumerateArray().Select(clip => new PassClip(clip.GetProperty("file").GetString()!, clip.GetProperty("at").GetDouble()))],
            [.. root.GetProperty("passes").EnumerateArray().Select(pass => new Pass(pass.GetProperty("label").GetString()!, pass.GetProperty("from").GetDouble(), pass.GetProperty("to").GetDouble()))]);
    }
}

internal sealed record PassClip(string File, double At);

internal sealed record Pass(string Label, double From, double To);

internal sealed class ShortPassFactAttribute : FactAttribute
{
    public ShortPassFactAttribute()
    {
        Skip = new ModelsTheoryAttribute().Skip
            ?? (DetectorRig.Ffmpeg is null ? "ffmpeg is not on the PATH; the bench decodes its clips with it." : null)
            ?? (Environment.GetEnvironmentVariable(ShortPassBench.Variable) is not { Length: > 0 } folder || !File.Exists(Path.Combine(folder, "passes.json"))
                ? $"No short-pass set: {ShortPassBench.Variable} names a folder outside git holding passes.json and its clips."
                : null);
    }
}
