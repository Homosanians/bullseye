using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Motion;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Domain.Tracking;
using Bullseye.Ai.Host;
using Bullseye.Ai.Testing;
using Bullseye.Tests.Unit.Ai;
using Xunit.Abstractions;

namespace Bullseye.Tests.Unit.AiHost;

public class PipelineAllocationTests(ITestOutputHelper output)
{
    /// <summary>
    /// The known figure, per frame on average, of a camera's thread in the steady state (a walker tracked at the cap, motion on,
    /// a change every 2 s): the slot's frame wrapper (one <see cref="DecodedFrame"/> per copy) and the tracker's list and
    /// records of each step, and the changes themselves. Measured at 228 bytes a frame (2026-10-31); the bound leaves 40 % for the
    /// runtime's own variation. The pictures, the motion arrays and the slot's buffers are reused and count for nothing.
    /// </summary>
    private const int KnownBytesPerFrame = 320;

    /// <summary>
    /// A new allocation of 24 bytes or more per detection or per motion sample (every other frame) adds 12 a frame: the margin
    /// between two measures of the same scene in the same run.
    /// </summary>
    private const int NewAllocationPerFrame = 12;

    private const int Positions = 20;

    private const int Measured = 1000;

    [Fact]
    public void A_steady_state_frame_allocates_nothing_beyond_the_known_figure()
    {
        long bytes = MeasureLiveFrames(trace: null);

        Assert.True(bytes / Measured <= KnownBytesPerFrame, $"{bytes / Measured} bytes a frame");
    }

    /// <summary>
    /// The baseline is this run's own: the same scene with a trace that keeps nothing, so a runtime's update moves both alike. The
    /// trace-off pipeline allocates no more than it: no hook builds anything for a trace that is not there. (An allocation made
    /// before a hook's null check would land in both measures alike; the known figure above is the bound on that.)
    /// </summary>
    [Fact]
    public void A_frame_with_no_trace_allocates_nothing_new()
    {
        long traced = MeasureLiveFrames(new DiscardingTrace());
        long live = MeasureLiveFrames(trace: null);

        Assert.True(live / Measured < (traced / Measured) + NewAllocationPerFrame, $"{live / Measured} bytes a frame, {traced / Measured} traced");
    }

    /// <summary>The bytes a pipeline allocates over <see cref="Measured"/> frames of the steady state.</summary>
    private long MeasureLiveFrames(IPipelineTrace? trace)
    {
        // Everything a decoder and a detector would hand over is made first: 20 pictures of a walker pacing to and fro, their
        // detections, and a frame wrapper per time (a decoder allocates that wrapper, not the pipeline).
        var renderer = new SceneRenderer();
        var detector = new ColorBlobDetector(DetectorFactoryTests.ColorBlobEntry);
        var pictures = new (byte[] Bgr, byte[] Grey, IReadOnlyList<Detection> Detections)[Positions];
        for (int p = 0; p < Positions; p++)
        {
            DecodedFrame drawn = renderer.Frame(PipelineRig.Start, PipelineRig.Walker(0.2 + (p * 0.01)));
            pictures[p] = (drawn.Bgr.ToArray(), drawn.Grey.Pixels.ToArray(), detector.Detect(drawn, CameraPipeline.DetectorFloor));
        }

        const int warmUp = 400;
        var frames = new DecodedFrame[warmUp + Measured];
        for (int i = 0; i < frames.Length; i++)
        {
            int cycle = i % (2 * Positions);
            int p = cycle < Positions ? cycle : (2 * Positions) - 1 - cycle;
            frames[i] = new DecodedFrame(PipelineRig.At(i / 10.0), PipelineRig.Width, PipelineRig.Height, pictures[p].Bgr, new GreyPlane(160, 90, pictures[p].Grey));
        }

        var sink = new CountingSink();
        long numbers = 0;
        var pipeline = new CameraPipeline(PipelineRig.Settings(), () => ++numbers, sink, trace);
        var slot = new LatestFrameSlot("cam");
        int due = 0;
        void Run(int i)
        {
            DecodedFrame frame = frames[i];
            FrameVerdict verdict = pipeline.OnDecoded(frame);
            if (verdict.Due)
            {
                due++;
                slot.Offer(frame, verdict.Priority, i);
                SlotFrame taken = slot.Take()!;
                int cycle = i % (2 * Positions);
                int p = cycle < Positions ? cycle : (2 * Positions) - 1 - cycle;
                pipeline.OnDetections(taken.Frame, pictures[p].Detections, PipelineRig.Model);
                slot.Return(taken);
            }
        }

        for (int i = 0; i < warmUp; i++)
        {
            Run(i);
        }

        int dueBefore = due, reportsBefore = sink.Reports;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = warmUp; i < warmUp + Measured; i++)
        {
            Run(i);
        }

        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        output.WriteLine($"{bytes} bytes over {Measured} frames ({bytes / Measured} a frame), {due - dueBefore} detections, {sink.Reports - reportsBefore} changes");

        // The scene is the steady state it is meant to be: one track, tracked at the cap, its changes sent.
        Assert.Equal(1, numbers);
        Assert.True(pipeline.MotionActive);
        Assert.InRange(due - dueBefore, 450, 550);
        Assert.InRange(sink.Reports - reportsBefore, 45, 55);
        return bytes;
    }

    /// <summary>A trace that keeps nothing: what the hooks cost to call, and nothing of its own.</summary>
    private sealed class DiscardingTrace : IPipelineTrace
    {
        public void Decode(DateTimeOffset at, bool decoded)
        {
        }

        public void Motion(DateTimeOffset at, in MotionSample sample)
        {
        }

        public void Gate(DateTimeOffset at, GateCause cause, bool due)
        {
        }

        public void Detected(DateTimeOffset at, ReadOnlySpan<Detection> raw)
        {
        }

        public void Dropped(DateTimeOffset at, in Detection detection, DropReason reason)
        {
        }

        public void Associated(DateTimeOffset at, in Detection detection, Association outcome, long track, bool weak)
        {
        }

        public void Track(DateTimeOffset at, long track, TrackEvent change, TrackHold hold, bool weak)
        {
        }

        public void Zone(DateTimeOffset at, long track, string zoneId, bool entered)
        {
        }
    }

    private sealed class CountingSink : IPipelineSink
    {
        private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xD9];

        public int Reports { get; private set; }

        public void Motion(string cameraId, MotionChange change)
        {
        }

        public void Track(TrackReport report) => Reports++;

        public byte[] EncodeBestFrame(DecodedFrame frame) => Jpeg;
    }
}
