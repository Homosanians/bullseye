using System.Text.Json;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Motion;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Inference;
using Xunit.Abstractions;

namespace Bullseye.Tests.Component.Ai;

/// <summary>
/// The PTZ move's regression case: the owner's clip of a person on an entrance while the PTZ camera moves between presets, run through one
/// camera's pipeline with a shipped model on ONNX Runtime's CPU execution provider. The PTZ state is replayed from the move
/// times in <c>tests/fixtures/detect/ptz-moves.json</c>; a camera trigger keeps tier 0 on over the whole clip, since the test's
/// demux gives no grey plane for server motion. Skipped without the clip, the model files or the ffmpeg binary.
/// </summary>
public class PtzClipTests(ITestOutputHelper output)
{
    private const string Clip = "person_on_dune_while_camera_moves_with_ptz_presets.mp4";

    [ModelsTheory(needsClips: true)]
    [InlineData("yolo11n")]
    public void Objects_are_detected_during_and_after_the_moves(string model)
    {
        string clip = Path.Combine(DetectorRig.ClipsDirectory, Clip);
        Assert.True(File.Exists(clip), $"{Clip} is missing from {DetectorRig.ClipsDirectory}");
        (double From, double To)[] moves = Moves();
        using IDetector detector = DetectorRig.Load(model, [InferenceRuntimes.Cpu]);
        var sink = new Sink();
        long numbers = 0;
        var settings = new CameraSettings("ptz", MotionSource.Camera, 50, 50, 5, [], 0.5f, 0.03f, [], Ptz: true);
        var pipeline = new CameraPipeline(settings, () => ++numbers, sink);
        pipeline.Trigger(DateTimeOffset.UnixEpoch.AddHours(1));
        int duringMoves = 0, afterMoves = 0, framesInMoves = 0;
        bool wasMoving = false, moved = false;

        foreach (DecodedFrame frame in DetectorRig.Frames(clip, fps: 5))
        {
            double seconds = (frame.At - DateTimeOffset.UnixEpoch).TotalSeconds;
            bool moving = moves.Any(m => seconds >= m.From && seconds < m.To);
            if (moving != wasMoving)
            {
                // Home until the first move; away at a preset after it.
                pipeline.SetPtz(atHome: !moved && !moving, moving);
                moved |= moving;
                wasMoving = moving;
            }

            sink.At = frame.At;
            FrameVerdict verdict = pipeline.OnDecoded(frame);
            framesInMoves += moving ? 1 : 0;
            if (!verdict.Due)
            {
                continue;
            }

            IReadOnlyList<Detection> found = detector.Detect(frame, CameraPipeline.DetectorFloor);
            int people = found.Count(d => d.Label == "person" && d.Score >= 0.5f);
            if (moving)
            {
                duringMoves += people;
            }
            else if (moved)
            {
                afterMoves += people;
            }

            pipeline.OnDetections(frame, found, new DetectorIdentity(detector.Model, detector.ModelVersion));
        }

        pipeline.EndAll();
        output.WriteLine($"{framesInMoves} frames in moves; people found {duringMoves} times during the moves and {afterMoves} after them; {sink.Tracks.Count(t => t.Phase == TrackReportPhase.Confirmed)} tracks reported");

        // The detector ran through the moves at the cap, and found the person both during them and at the presets after them.
        Assert.True(framesInMoves > 50, $"{framesInMoves} frames in moves");
        Assert.True(duringMoves > 0, "no person found while the camera moved");
        Assert.True(afterMoves > 0, "no person found after a move");

        // Tracks seen away from home are reported, flagged, and carry no zones; a move ending ended the tracks alive then.
        TrackReport[] away = [.. sink.Tracks.Where(t => t.Phase == TrackReportPhase.Confirmed && t.PtzAway)];
        Assert.NotEmpty(away);
        Assert.All(sink.Tracks.Where(t => t.PtzAway), t => Assert.Empty(t.Zones));
        Assert.Equal(sink.Tracks.Count(t => t.Phase == TrackReportPhase.Confirmed), sink.Tracks.Count(t => t.Phase == TrackReportPhase.Ended));
    }

    private static (double From, double To)[] Moves()
    {
        string file = Path.Combine(DetectorRig.RepositoryRoot, "tests", "fixtures", "detect", "ptz-moves.json");
        using JsonDocument truth = JsonDocument.Parse(File.ReadAllText(file));
        return [.. truth.RootElement.GetProperty("moves").EnumerateArray().Select(m => (m[0].GetDouble(), m[1].GetDouble()))];
    }

    private sealed class Sink : IPipelineSink
    {
        public DateTimeOffset At { get; set; }

        public List<TrackReport> Tracks { get; } = [];

        public void Motion(string cameraId, MotionChange change)
        {
        }

        public void Track(TrackReport report) => Tracks.Add(report);

        public byte[] EncodeBestFrame(DecodedFrame frame) => [];
    }
}
