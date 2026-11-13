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
    /// records of each step, and the changes themselves. Measured at 228 bytes a frame (2026-10-31, again 2026-11-09 with the
    /// trace's hooks in); the bound is that plus one new allocation's worth (<see cref="NewAllocationPerFrame"/>), so a new
    /// allocation on the live path fails here. A runtime update may move the figure: the slope tests below are the guard it
    /// cannot move. The pictures, the motion arrays and the slot's buffers are reused and count for nothing.
    /// </summary>
    private const int KnownBytesPerFrame = 228 + NewAllocationPerFrame;

    /// <summary>
    /// A new allocation of 24 bytes or more per detection or per motion sample (every other frame) adds 12 a frame: the margin
    /// between two measures in the same run.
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
    /// 1k D2: a followed camera's frame costs no more: its target box goes out at every step as a value, and the pick allocates nothing
    /// once made.
    /// </summary>
    [Fact]
    public void A_followed_frame_allocates_nothing_beyond_the_known_figure()
    {
        long followed = MeasureLiveFrames(trace: null, follow: true);
        long plain = MeasureLiveFrames(trace: null);

        Assert.True(followed / Measured <= KnownBytesPerFrame, $"{followed / Measured} bytes a frame followed");
        Assert.True(followed / Measured < (plain / Measured) + NewAllocationPerFrame, $"{followed / Measured} bytes a frame followed, {plain / Measured} not");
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

    /// <summary>
    /// The slope, the guard no runtime update moves: the same scene with 8 and with 16 more detections on each due frame (half too
    /// small, half under the camera's least score: each passes the detector, filter and tracker hooks and makes no track). With no
    /// trace a detection costs nothing, so the extra bytes are about 0. A new allocation of 24 bytes per detection would add 96 a
    /// frame here.
    /// </summary>
    [Fact]
    public void More_detections_allocate_nothing_more()
    {
        long few = MeasureLiveFrames(trace: null, extra: 8);
        long more = MeasureLiveFrames(trace: null, extra: 16);

        Assert.True((more - few) / Measured < NewAllocationPerFrame, $"{few / Measured} bytes a frame with 8 more detections, {more / Measured} with 16");
    }

    /// <summary>
    /// The slope for motion: the same pictures a frame apart at 0.1 s (a sample every other frame) and at 0.2 s (a sample every
    /// frame). Motion stays on throughout, so a sample costs nothing and the bytes a frame are about the same. A new allocation of
    /// 24 bytes per sample would add 12 a frame here.
    /// </summary>
    [Fact]
    public void More_motion_samples_allocate_nothing_more()
    {
        (long few, long fewSamples) = MeasureMotionFrames(spacing: 0.1);
        (long more, long moreSamples) = MeasureMotionFrames(spacing: 0.2);

        Assert.InRange(fewSamples, (Measured / 2) - 10, (Measured / 2) + 10);
        Assert.InRange(moreSamples, Measured * 9 / 10, Measured);
        Assert.True((more - few) / Measured < NewAllocationPerFrame / 2, $"{few / Measured} bytes a frame with {fewSamples} samples, {more / Measured} with {moreSamples}");
    }

    /// <summary>
    /// The slope for <c>detection.motion_lookback_seconds</c>: a quiet camera, its detector asleep, with the lookback off and at
    /// its most (3 s). Every other frame (the 5 a second of the rate, frames 0.1 s apart) is copied into the ring's buffers, made
    /// once: the bytes a frame are about the same.
    /// </summary>
    [Fact]
    public void Frames_kept_for_the_lookback_allocate_nothing_more()
    {
        (long off, _) = MeasureQuietFrames(lookback: 0);
        (long on, LookbackRing? ring) = MeasureQuietFrames(lookback: 3);

        Assert.NotNull(ring);
        Assert.Equal(15, ring.Capacity);
        Assert.Equal(15, ring.Count);
        Assert.Equal(15, ring.Buffers);
        Assert.True((on - off) / Measured < NewAllocationPerFrame / 2, $"{off / Measured} bytes a frame with no lookback, {on / Measured} with 3 s");
    }

    private (long Bytes, LookbackRing? Ring) MeasureQuietFrames(double lookback)
    {
        DecodedFrame drawn = new SceneRenderer().Frame(PipelineRig.Start);
        (byte[] bgr, byte[] grey) = (drawn.Bgr.ToArray(), drawn.Grey.Pixels.ToArray());
        const int warmUp = 400;
        var frames = new DecodedFrame[warmUp + Measured];
        for (int i = 0; i < frames.Length; i++)
        {
            frames[i] = new DecodedFrame(PipelineRig.At(i / 10.0), PipelineRig.Width, PipelineRig.Height, bgr, new GreyPlane(160, 90, grey));
        }

        var pipeline = new CameraPipeline(PipelineRig.Settings() with { MotionLookbackSeconds = lookback }, () => 1, new CountingSink(), trace: null);
        for (int i = 0; i < warmUp; i++)
        {
            Assert.False(pipeline.OnDecoded(frames[i]).Due);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = warmUp; i < warmUp + Measured; i++)
        {
            pipeline.OnDecoded(frames[i]);
        }

        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        output.WriteLine($"{bytes} bytes over {Measured} quiet frames, lookback {lookback} s");
        Assert.False(pipeline.MotionActive);
        return (bytes, pipeline.Ring);
    }

    /// <summary>The bytes the motion stage alone allocates over <see cref="Measured"/> frames (the detector never answers), and its samples.</summary>
    private (long Bytes, long Samples) MeasureMotionFrames(double spacing)
    {
        var renderer = new SceneRenderer();
        var pictures = new (byte[] Bgr, byte[] Grey)[Positions];
        for (int p = 0; p < Positions; p++)
        {
            DecodedFrame drawn = renderer.Frame(PipelineRig.Start, PipelineRig.Walker(0.2 + (p * 0.01)));
            pictures[p] = (drawn.Bgr.ToArray(), drawn.Grey.Pixels.ToArray());
        }

        const int warmUp = 400;
        var frames = new DecodedFrame[warmUp + Measured];
        for (int i = 0; i < frames.Length; i++)
        {
            int cycle = i % (2 * Positions);
            int p = cycle < Positions ? cycle : (2 * Positions) - 1 - cycle;
            frames[i] = new DecodedFrame(PipelineRig.At(i * spacing), PipelineRig.Width, PipelineRig.Height, pictures[p].Bgr, new GreyPlane(160, 90, pictures[p].Grey));
        }

        var sink = new CountingSink();
        var pipeline = new CameraPipeline(PipelineRig.Settings(), () => 1, sink, trace: null);
        for (int i = 0; i < warmUp; i++)
        {
            pipeline.OnDecoded(frames[i]);
        }

        long samplesBefore = pipeline.Motion!.SamplesExamined;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = warmUp; i < warmUp + Measured; i++)
        {
            pipeline.OnDecoded(frames[i]);
        }

        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        long samples = pipeline.Motion.SamplesExamined - samplesBefore;
        output.WriteLine($"{bytes} bytes over {Measured} frames {spacing} s apart, {samples} motion samples");
        Assert.True(pipeline.MotionActive);
        return (bytes, samples);
    }

    /// <summary>The bytes a pipeline allocates over <see cref="Measured"/> frames of the steady state.</summary>
    /// <param name="extra">More detections on each due frame, none of which makes a track: half too small, half under the least score.</param>
    /// <param name="follow">1k D2: the walker is followed from the end of the warm-up: one target box per detector step.</param>
    private long MeasureLiveFrames(IPipelineTrace? trace, int extra = 0, bool follow = false)
    {
        // Everything a decoder and a detector would hand over is made first: 20 pictures of a walker pacing to and fro, their
        // detections, and a frame wrapper per time (a decoder allocates that wrapper, not the pipeline).
        var renderer = new SceneRenderer();
        var detector = new ColorBlobDetector(DetectorFactoryTests.ColorBlobEntry);
        var pictures = new (byte[] Bgr, byte[] Grey, IReadOnlyList<Detection> Detections)[Positions];
        for (int p = 0; p < Positions; p++)
        {
            DecodedFrame drawn = renderer.Frame(PipelineRig.Start, PipelineRig.Walker(0.2 + (p * 0.01)));
            List<Detection> found = [.. detector.Detect(drawn, CameraPipeline.DetectorFloor)];
            for (int e = 0; e < extra; e++)
            {
                // Along the top of the picture, apart from each other and from the walker.
                float left = 0.02f + (e * 0.06f);
                found.Add(e % 2 == 0
                    ? new Detection(new Box(left, 0.02f, left + 0.03f, 0.04f), 0.9f, "person", null)
                    : new Detection(new Box(left, 0.02f, left + 0.04f, 0.2f), 0.3f, "person", null));
            }

            pictures[p] = (drawn.Bgr.ToArray(), drawn.Grey.Pixels.ToArray(), found);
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

        if (follow)
        {
            // The walker paces between 0.2 and 0.47: a point in the middle of its walk is within 0.1 of its box wherever it is.
            Assert.Null(pipeline.Follow(0.34f, 0.6f, []).Refused);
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
        Assert.Equal(follow ? due - dueBefore : 0, sink.Targets);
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

        public int Targets { get; private set; }

        public void Target(TargetReport report) => Targets++;

        public void Motion(string cameraId, MotionChange change)
        {
        }

        public void Track(TrackReport report) => Reports++;

        public byte[] EncodeBestFrame(DecodedFrame frame) => Jpeg;
    }
}
