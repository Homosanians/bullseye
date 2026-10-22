using Bullseye.Media.Domain;
using Bullseye.Media.Recording;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Mp4;
using Bullseye.Tests.Unit.Storage;
using Bullseye.Tools.GapCheck;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.Recording;

/// <summary>
/// What the timeline's slew does to the files: a camera whose clock is off is recorded through the
/// real recorder into real files, and gapcheck's scanner reads them back with its default tolerance.
/// A slew must leave no trace there, and a real break must leave exactly its own.
/// </summary>
public sealed class RecorderDriftTests : IDisposable
{
    private const long FramesPerSecond = 25;

    /// <summary>What gapcheck uses when it is given no <c>--tolerance-ms</c>.</summary>
    private static readonly TimeSpan Tolerance = TimeSpan.FromMilliseconds(5);

    /// <summary>A file name holds its start to the millisecond, so two files cannot be compared closer than that.</summary>
    private static readonly TimeSpan Tight = TimeSpan.FromMilliseconds(1.5);

    private static readonly byte[] Keyframe = TestStreams.Keyframe264();
    private static readonly byte[] Delta = TestStreams.Delta264();

    private readonly TempDirectory _directory = new();
    private readonly RecordedLog _log = new();
    private readonly StreamRecorder _recorder;
    private long _recorded;
    private long _sinceKeyframe;

    public RecorderDriftTests()
    {
        _recorder = new StreamRecorder("gate", StreamRole.Main, new FileSegmentStore(_directory.Path), new StreamRecorderOptions { JumpTolerance = TimeSpan.FromSeconds(2), JumpGopFactor = 1 }, _log);
        _recorder.BeginSession(VideoCodec.H264);
    }

    public void Dispose() => _directory.Dispose();

    /// <summary>Hands one mapped frame to the recorder. A keyframe every second, and first in every session.</summary>
    private void Record(TimelineSample sample)
    {
        bool keyframe = _sinceKeyframe % FramesPerSecond == 0;
        _sinceKeyframe++;
        _recorded++;
        _recorder.Append(new AccessUnit(sample.Time, keyframe, keyframe ? Keyframe : Delta));
    }

    private void Record(DriftingCamera camera, long frames, long serverTicks)
    {
        for (long i = 0; i < frames; i++)
        {
            Record(camera.Next(serverTicks));
        }
    }

    private GapReport Scan(TimeSpan tolerance) => GapScanner.Scan(_directory.Path, tolerance);

    private static void AssertNothingButFootage(GapReport report)
    {
        Assert.Empty(report.Gaps);
        Assert.Empty(report.Overlaps);
        Assert.Empty(report.Stalls);
        Assert.Empty(report.TruncatedFiles);
        Assert.Empty(report.UnreadableFiles);
        Assert.True(report.IsClean);
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(-1000)]
    [InlineData(500)]
    [InlineData(-500)]
    public void A_slewed_stream_is_recorded_without_a_gap_an_overlap_or_a_break(int ppmFast)
    {
        var camera = new DriftingCamera(jitter: 30 * TimeSpan.TicksPerMillisecond);
        Record(camera.Last);

        Record(camera, 15 * 60 * FramesPerSecond, DriftingCamera.FrameOfCameraFastBy(ppmFast));
        _recorder.Complete();

        // The slew was at work for the later part of it, shortening or stretching the frames by a tick or two.
        Assert.True(camera.FramesSlewed > 60 * FramesPerSecond, $"Only {camera.FramesSlewed} frames were slewed.");
        Assert.Empty(_log.At(LogLevel.Warning));
        Assert.Empty(_log.At(LogLevel.Error));
        Assert.Equal(0, _recorder.Counters.FramesDropped);
        Assert.Equal(_recorded, _recorder.Counters.FramesWritten);

        GapReport report = Scan(Tolerance);
        AssertNothingButFootage(report);
        Assert.InRange(report.Segments, 14, 16);
        AssertNothingButFootage(Scan(Tight));

        // What is on disk is the stream as the timeline gave it out: fifteen minutes, less or more the slew.
        Coverage coverage = Assert.Single(report.Coverage);
        TimeSpan onTimeline = camera.Last.Time.Since(MediaTime.FromUtc(DriftingCamera.Start)) + TimeSpan.FromMilliseconds(40);
        Assert.InRange((coverage.To - coverage.From - onTimeline).Duration(), TimeSpan.Zero, Tight);
    }

    [Fact]
    public void A_stream_that_fell_three_seconds_behind_is_pushed_on_without_a_trace_in_the_files()
    {
        var camera = new DriftingCamera();
        Record(camera.Last);
        Record(camera, 30 * FramesPerSecond, DriftingCamera.FrameTime);

        // Three seconds without a frame; the camera stamps the next one as if nothing happened.
        Record(camera.Next(DriftingCamera.FrameTime + (3 * TimeSpan.TicksPerSecond)));
        Record(camera, 10 * 60 * FramesPerSecond, DriftingCamera.FrameTime);
        _recorder.Complete();

        Assert.True(camera.TotalSlew > 20_000, $"Pushed on by {camera.TotalSlew} ticks only.");
        Assert.Empty(_log.At(LogLevel.Warning));
        Assert.Equal(0, _recorder.Counters.FramesDropped);
        AssertNothingButFootage(Scan(Tolerance));
        AssertNothingButFootage(Scan(Tight));
    }

    [Theory]
    [InlineData(1000, 2_560)] // ahead of the clock by 400 ms when the camera went away, so the hole is that much shorter
    [InlineData(-1000, 3_360)] // behind it by 400 ms
    public void A_reconnect_in_the_middle_of_a_slew_leaves_one_gap_as_long_as_the_camera_was_away(int ppmFast, int gapMilliseconds)
    {
        var camera = new DriftingCamera();
        long frame = DriftingCamera.FrameOfCameraFastBy(ppmFast);
        Record(camera.Last);
        Record(camera, 10 * 60 * FramesPerSecond, frame);
        Assert.True(camera.FramesSlewed > 0, "The slew never started.");

        // Three seconds from the last frame of the old session to the first of the new one.
        TimelineSample first = camera.Reconnect(TimeSpan.FromSeconds(3), firstRtp: 123_456);
        _recorder.BeginSession(VideoCodec.H264);
        _sinceKeyframe = 0;
        Record(first);
        Record(camera, 2 * 60 * FramesPerSecond, frame);
        _recorder.Complete();

        Assert.True(first.Jumped);
        GapReport report = Scan(Tolerance);
        Gap gap = Assert.Single(report.Gaps);
        Assert.InRange(gap.Length.TotalMilliseconds, gapMilliseconds - 15, gapMilliseconds + 15);
        Assert.Empty(report.Overlaps);
        Assert.Empty(report.Stalls);
        Assert.Equal(0, _recorder.Counters.FramesDropped);
    }

    [Fact]
    public void A_real_break_in_the_stream_is_still_cut_by_the_recorder_while_the_timeline_is_slewing()
    {
        var camera = new DriftingCamera();
        long frame = DriftingCamera.FrameOfCameraFastBy(1000);
        Record(camera.Last);
        Record(camera, (10 * 60 * FramesPerSecond) + 12, frame);
        Assert.True(camera.FramesSlewed > 0, "The slew never started.");

        // The camera sends nothing for three seconds and counts them in its timestamps. That is under the
        // five seconds of a jump on the timeline, so the timeline goes on; it is the recorder that cuts.
        TimelineSample after = camera.Next(3 * TimeSpan.TicksPerSecond, rtpStep: 3 * 90_000);
        Record(after);
        Record(camera, 2 * 60 * FramesPerSecond, frame);
        _recorder.Complete();

        Assert.False(after.Jumped);
        LoggedLine line = Assert.Single(_log.At(LogLevel.Warning));
        Assert.Contains("time jumped forward", line.Message, StringComparison.Ordinal);

        // From the end of the last frame before the pause to the first keyframe after it, half a second later.
        GapReport report = Scan(Tolerance);
        Gap gap = Assert.Single(report.Gaps);
        Assert.InRange(gap.Length.TotalMilliseconds, 2_900, 3_600);
        Assert.Empty(report.Overlaps);
        Assert.Equal(12, _recorder.Counters.FramesDropped);
    }
}
