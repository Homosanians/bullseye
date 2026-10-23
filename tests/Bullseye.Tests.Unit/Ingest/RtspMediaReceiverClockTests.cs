using System.Buffers.Binary;
using Bullseye.Diagnostics;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>What the receive path says and does when a camera's media clock runs at the wrong rate (Task 69).</summary>
public sealed class RtspMediaReceiverClockTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);
    private static readonly byte[] Sps = [0x67, 0x42, 0x00, 0x0A, 0x80];
    private static readonly byte[] Pps = [0x68, 0xCE, 0x01];
    private static readonly byte[] Idr = [0x65, 0x88, 0x84, 0x21];
    private static readonly byte[] NonIdr = [0x41, 0x9A, 0x01];

    private readonly ManualTimeProvider _time = new(Start);
    private readonly StringWriter _log = new();
    private readonly List<AccessUnit> _video = [];
    private readonly RtspStreamTimelines _timelines;
    private ushort _sequence;
    private uint _rtp = 1_000_000;
    private int _frame;

    public RtspMediaReceiverClockTests()
    {
        _timelines = new RtspStreamTimelines(new UnifiedClock(_time));
    }

    public void Dispose() => _log.Dispose();

    private RtspMediaReceiver NewReceiver()
    {
        var provider = new RuleConsoleLoggerProvider(new LogRuleSource(new LogRuleSet(LogLevel.Trace)), _log, _time);
        var video = new VideoTrackDescription(VideoCodec.H264, 96, new Uri("rtsp://camera.test/stream/trackID=0"), [Sps, Pps], false);
        var callbacks = new RtspStreamCallbacks { Video = _video.Add };
        _timelines.Restart();
        var receiver = new RtspMediaReceiver(
            video,
            null,
            _timelines,
            callbacks,
            new SessionWatchdog(_time, TimeSpan.FromHours(1)),
            4000,
            _time,
            provider.CreateLogger("Bullseye.Media.Ingest.Rtsp"))
        {
            CameraId = "nvt",
            StreamName = "sub",
        };
        receiver.Start();
        return receiver;
    }

    /// <summary>Frames at 25 per second of real time, a keyframe in every 25, the camera's clock at <paramref name="mediaPerSecond"/> times real time.</summary>
    private void Run(RtspMediaReceiver receiver, TimeSpan duration, double mediaPerSecond)
    {
        uint step = (uint)Math.Round(3_600 * mediaPerSecond);
        for (long i = 0; i < duration.Ticks / 400_000; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(40));
            _rtp = unchecked(_rtp + step);
            byte[] nal = _frame++ % 25 == 0 ? Idr : NonIdr;
            byte[] packet = new byte[12 + nal.Length];
            packet[0] = 0x80;
            packet[1] = 96 | 0x80;
            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), _sequence++);
            BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4), _rtp);
            BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8), 0x11223344);
            nal.CopyTo(packet, 12);
            receiver.Receive(0, packet);
        }
    }

    private int Lines(string text) => _log.ToString().Split('\n').Count(line => line.Contains(text, StringComparison.Ordinal));

    [Fact]
    public void A_slow_clock_is_told_of_once_and_then_every_hour_and_a_reconnect_does_not_tell_again()
    {
        using (RtspMediaReceiver receiver = NewReceiver())
        {
            Run(receiver, TimeSpan.FromMinutes(5), 0.5);
        }

        Assert.Equal(1, Lines("nvt/sub: the camera's clock runs at 0.50× real time; timestamps are corrected"));
        Assert.Equal(ClockCorrectionMode.RateCorrected, _timelines.Correction.Mode);

        using (RtspMediaReceiver again = NewReceiver())
        {
            Run(again, TimeSpan.FromMinutes(30), 0.5);
            Assert.Equal(1, Lines("the camera's clock runs at"));

            Run(again, TimeSpan.FromMinutes(40), 0.5);
        }

        Assert.Equal(2, Lines("the camera's clock runs at"));
    }

    [Fact]
    public void While_a_correction_goes_on_the_warning_about_time_moving_from_the_clock_is_rare()
    {
        using RtspMediaReceiver receiver = NewReceiver();

        Run(receiver, TimeSpan.FromSeconds(170), 0.5);
        int before = Lines("Video time has moved");
        Run(receiver, TimeSpan.FromMinutes(9), 0.5);

        // Before the rate was known the time fell behind the clock and that was told, at most once a minute.
        Assert.InRange(before, 1, 3);
        Assert.Equal(before, Lines("Video time has moved"));
        Assert.True(_timelines.Correction.IsActive);
    }

    [Fact]
    public void A_camera_with_the_right_clock_says_nothing_about_it()
    {
        using RtspMediaReceiver receiver = NewReceiver();

        Run(receiver, TimeSpan.FromMinutes(10), 1);

        Assert.Equal(0, Lines("timestamps are corrected"));
        Assert.Equal(0, Lines("Video time has moved"));
        Assert.False(_timelines.Correction.IsActive);
    }

    [Fact]
    public void A_clock_that_comes_right_is_told_of_once()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        Run(receiver, TimeSpan.FromSeconds(170), 0.5);

        Run(receiver, TimeSpan.FromMinutes(6), 1);

        Assert.Equal(1, Lines("is no longer corrected"));
    }

    [Fact]
    public void The_arrival_setting_says_so()
    {
        _timelines.Policy = TimestampPolicy.Arrival;
        using RtspMediaReceiver receiver = NewReceiver();

        Run(receiver, TimeSpan.FromSeconds(10), 0.5);

        Assert.Equal(1, Lines("frames are stamped by the time they arrive"));
    }
}
