using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Motion;
using Bullseye.Ai.Domain.Pipeline;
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
    /// The same scene measured just before the trace's hooks went in (2026-11-09): 228 bytes a frame. With no trace each hook is a
    /// null check; a new allocation of 24 bytes or more per detection or per motion sample (every other frame) adds 12 a frame.
    /// </summary>
    private const int BytesPerFrameBeforeTheTrace = 228;

    private const int Positions = 20;

    private const int Measured = 1000;

    [Fact]
    public void A_steady_state_frame_allocates_nothing_beyond_the_known_figure()
    {
        long bytes = MeasureLiveFrames();

        Assert.True(bytes / Measured <= KnownBytesPerFrame, $"{bytes / Measured} bytes a frame");
    }

    [Fact]
    public void A_frame_with_no_trace_allocates_nothing_new()
    {
        long bytes = MeasureLiveFrames();

        Assert.True(bytes / Measured < BytesPerFrameBeforeTheTrace + 12, $"{bytes / Measured} bytes a frame");
    }

    /// <summary>The bytes a live pipeline (no trace) allocates over <see cref="Measured"/> frames of the steady state.</summary>
    private long MeasureLiveFrames()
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
        var pipeline = new CameraPipeline(PipelineRig.Settings(), () => ++numbers, sink, trace: null);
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
