using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Motion;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Domain.Zones;
using Bullseye.Ai.Testing;
using Bullseye.Tests.Unit.AiDomain;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// One camera's pipeline driven frame by frame, as its thread would drive it, with the <c>colorblob</c> detector called in line
/// where the worker would call it. Frames are 320 × 180 BGR with magenta blocks on a dull background, and a 160 × 90 grey plane
/// from <see cref="SyntheticPlanes"/> with the same blocks drawn bright, so server motion sees what the detector sees.
/// </summary>
internal sealed class PipelineRig : IPipelineSink
{
    public const int Width = 320, Height = 180;

    public static readonly DateTimeOffset Start = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);

    public static readonly DetectorIdentity Model = new("colorblob", "1");

    private readonly Func<DecodedFrame, float, IReadOnlyList<Detection>> _detect;
    private readonly SceneRenderer _scene = new();
    private long _numbers;

    /// <param name="detect">The detector; the <c>colorblob</c> one when null. A test that sets scores wraps it.</param>
    /// <param name="trace">The pipeline's observer; none, as in live analysis, when null.</param>
    public PipelineRig(CameraSettings? settings = null, Func<DecodedFrame, float, IReadOnlyList<Detection>>? detect = null, IPipelineTrace? trace = null)
    {
        _detect = detect ?? new ColorBlobDetector(DetectorFactoryTests.ColorBlobEntry).Detect;
        Pipeline = new CameraPipeline(settings ?? Settings(), () => ++_numbers, this, trace);
    }

    /// <summary>The <c>colorblob</c> detector, for a test that wraps it.</summary>
    public static Func<DecodedFrame, float, IReadOnlyList<Detection>> ColorBlob() => new ColorBlobDetector(DetectorFactoryTests.ColorBlobEntry).Detect;

    public CameraPipeline Pipeline { get; }

    /// <summary>Track numbers handed out: each is a track the tracker confirmed.</summary>
    public long TracksMade => _numbers;

    public DateTimeOffset Now { get; private set; } = Start;

    public List<DateTimeOffset> DetectorCalls { get; } = [];

    public List<(DateTimeOffset At, TrackReport Report)> Tracks { get; } = [];

    public List<MotionChange> Motions { get; } = [];

    public int Encodes { get; private set; }

    public static CameraSettings Settings(IReadOnlyList<ZoneSpec>? zones = null, int rateFps = 5, bool ptz = false, MotionSource source = MotionSource.Server, int wake = 50, int motionEvent = 50, bool always = false) =>
        new("cam", source, MotionSensitivity: wake, MotionEventSensitivity: motionEvent, RateFps: rateFps, Labels: [], MinScore: 0.5f, MinBoxHeight: 0.03f, zones ?? [], ptz, always);

    /// <summary>A rectangle zone over the given fractions of the picture.</summary>
    public static ZoneSpec Zone(string id, string kind, float x1, float y1, float x2, float y2) =>
        new(id, kind, new Polygon([(x1, y1), (x2, y1), (x2, y2), (x1, y2)]), [], null);

    public static DateTimeOffset At(double seconds) => Start.AddSeconds(seconds);

    /// <summary>The walker's box at a horizontal position (left edge, fraction), 0.08 wide and 0.4 tall, its feet at 0.8.</summary>
    public static Box Walker(double left) => new((float)left, 0.4f, (float)left + 0.08f, 0.8f);

    /// <summary>Renders the frame at <paramref name="seconds"/> with the given magenta blocks.</summary>
    public DecodedFrame Frame(double seconds, params Box[] blocks) => _scene.Frame(At(seconds), blocks);

    /// <summary>One decoded frame through steps 1 to 3; the detector runs in line when the frame is due.</summary>
    public FrameVerdict Step(double seconds, params Box[] blocks)
    {
        Now = At(seconds);
        return Step(Frame(seconds, blocks));
    }

    /// <summary>A frame made by the test through steps 1 to 3, as <see cref="Step(double, Box[])"/> does.</summary>
    public FrameVerdict Step(DecodedFrame frame)
    {
        Now = frame.At;
        FrameVerdict verdict = Pipeline.OnDecoded(frame);
        if (verdict.Due)
        {
            DetectorCalls.Add(Now);
            Pipeline.OnDetections(frame, _detect(frame, CameraPipeline.DetectorFloor), Model);
        }

        return verdict;
    }

    /// <summary>Frames at <paramref name="fps"/> from <paramref name="from"/> (inclusive) to <paramref name="to"/> (exclusive), each with the blocks of its time.</summary>
    public void Run(double from, double to, Func<double, Box[]> scene, double fps = 10)
    {
        int frames = (int)Math.Round((to - from) * fps);
        for (int i = 0; i < frames; i++)
        {
            double seconds = from + (i / fps);
            Step(seconds, scene(seconds));
        }
    }

    public IEnumerable<TrackReport> Phase(TrackReportPhase phase) => Tracks.Select(t => t.Report).Where(r => r.Phase == phase);

    public int DetectorCallsBetween(double from, double to) => DetectorCalls.Count(at => at >= At(from) && at < At(to));

    void IPipelineSink.Motion(string cameraId, MotionChange change) => Motions.Add(change);

    void IPipelineSink.Track(TrackReport report) => Tracks.Add((Now, report));

    /// <summary>1k D2: the followed track's boxes, one per detector step of a followed camera.</summary>
    public List<TargetReport> Targets { get; } = [];

    void IPipelineSink.Target(TargetReport report) => Targets.Add(report);

    byte[] IPipelineSink.EncodeBestFrame(DecodedFrame frame)
    {
        Encodes++;
        return [0xFF, 0xD8, (byte)Encodes];
    }
}

/// <summary>
/// The rig's pictures: 320 × 180 BGR with magenta blocks on a dull background, and a 160 × 90 grey plane from
/// <see cref="SyntheticPlanes"/> with the first block drawn bright. One pair of buffers, reused frame after frame as a decoder's are.
/// </summary>
internal sealed class SceneRenderer
{
    public const int Width = PipelineRig.Width, Height = PipelineRig.Height;

    private readonly SyntheticPlanes _planes = new();
    private readonly byte[] _bgr = new byte[Width * Height * 3];

    public DecodedFrame Frame(DateTimeOffset at, params Box[] blocks)
    {
        for (int i = 0; i < _bgr.Length; i += 3)
        {
            _bgr[i] = 96;
            _bgr[i + 1] = 104;
            _bgr[i + 2] = 112;
        }

        foreach (Box block in blocks)
        {
            Paint(block);
        }

        GreyPlane grey = blocks.Length == 0
            ? _planes.Next()
            : _planes.Next(block: (blocks[0].X1 * SyntheticPlanes.Width, blocks[0].Y1 * SyntheticPlanes.Height, (int)Math.Round(blocks[0].Width * SyntheticPlanes.Width), (int)Math.Round(blocks[0].Height * SyntheticPlanes.Height), 235));
        return new DecodedFrame(at, Width, Height, _bgr, grey);
    }

    private void Paint(Box box)
    {
        int x1 = Math.Clamp((int)Math.Round(box.X1 * Width), 0, Width), x2 = Math.Clamp((int)Math.Round(box.X2 * Width), 0, Width);
        int y1 = Math.Clamp((int)Math.Round(box.Y1 * Height), 0, Height), y2 = Math.Clamp((int)Math.Round(box.Y2 * Height), 0, Height);
        for (int y = y1; y < y2; y++)
        {
            for (int x = x1; x < x2; x++)
            {
                int i = ((y * Width) + x) * 3;
                _bgr[i] = 230;
                _bgr[i + 1] = 40;
                _bgr[i + 2] = 225;
            }
        }
    }
}
