using System.Buffers;
using System.Buffers.Binary;
using Bullseye.Diagnostics;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>The receive path of a session, fed with hand-made RTP and RTCP packets instead of a socket.</summary>
public sealed partial class RtspMediaReceiverTests : IDisposable
{
    private const int VideoData = 0;
    private const int VideoControl = 1;
    private const int AudioData = 2;
    private const int AudioControl = 3;
    private const int VideoPayloadType = 96;
    private const int AudioPayloadType = 8;
    private const int MaxFrameBytes = 4000;

    private static readonly DateTimeOffset Start = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(5);
    private static readonly Uri Control = new("rtsp://camera.test/stream/trackID=0");

    private static readonly byte[] Sps = [0x67, 0x42, 0x00, 0x0A];
    private static readonly byte[] Pps = [0x68, 0xCE, 0x01];
    private static readonly byte[] Idr = [0x65, 0x88, 0x84, 0x00];
    private static readonly byte[] NonIdr = [0x41, 0x9A, 0x01];

    private readonly ManualTimeProvider _time = new(Start);
    private readonly StringWriter _log = new();
    private readonly List<string> _events = [];
    private readonly List<AccessUnit> _video = [];
    private readonly List<AudioFrame> _audio = [];
    private readonly List<RtcpSenderReport> _reports = [];
    private readonly List<(RtspEndReason Reason, string Detail)> _ended = [];
    private readonly List<int> _reportsWanted = [];
    private readonly CountingPool _pool = new();
    private readonly SessionWatchdog _watchdog;
    private ushort _sequence;

    public RtspMediaReceiverTests()
    {
        _watchdog = new SessionWatchdog(_time, Silence);
    }

    public void Dispose() => _log.Dispose();

    private RtspMediaReceiver NewReceiver(
        VideoCodec codec = VideoCodec.H264,
        string? audioCodec = "PCMA",
        RtspStreamCallbacks? callbacks = null)
    {
        var provider = new RuleConsoleLoggerProvider(new LogRuleSource(new LogRuleSet(LogLevel.Trace)), _log, _time);
        IReadOnlyList<ReadOnlyMemory<byte>> described = codec == VideoCodec.H264 ? [Sps, Pps] : [];
        var video = new VideoTrackDescription(codec, VideoPayloadType, Control, described, false);
        AudioTrackDescription? audio = audioCodec is null
            ? null
            : new AudioTrackDescription(audioCodec, AudioPayloadType, audioCodec == "AAC" ? 16000 : 8000, Control, audioCodec == "AAC" ? "1408" : string.Empty);
        callbacks ??= new RtspStreamCallbacks
        {
            Tracks = tracks => _events.Add($"tracks {tracks.Video}/{tracks.Audio?.Codec ?? "none"}"),
            Video = unit =>
            {
                _events.Add(unit.IsKeyframe ? "keyframe" : "frame");
                _video.Add(unit);
            },
            Audio = _audio.Add,
            SenderReport = _reports.Add,
        };
        return new RtspMediaReceiver(
            video,
            audio,
            new RtspStreamTimelines(new UnifiedClock(_time)),
            callbacks,
            _watchdog,
            MaxFrameBytes,
            _time,
            provider.CreateLogger("Bullseye.Media.Ingest.Rtsp"),
            _pool)
        {
            Ended = (reason, detail) => _ended.Add((reason, detail)),
            ReceiverReportWanted = _reportsWanted.Add,
        };
    }

    private byte[] Rtp(int payloadType, uint timestamp, bool marker, params byte[] payload)
    {
        byte[] packet = new byte[12 + payload.Length];
        packet[0] = 0x80;
        packet[1] = (byte)(payloadType | (marker ? 0x80 : 0));
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), _sequence++);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4), timestamp);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8), 0x11223344);
        payload.CopyTo(packet, 12);
        return packet;
    }

    /// <summary>One video frame in one packet, with the marker that ends it.</summary>
    private byte[] Frame(uint timestamp, params byte[] nal) => Rtp(VideoPayloadType, timestamp, marker: true, nal);

    private static byte[] SenderReport(uint rtpTimestamp)
    {
        byte[] packet = new byte[28];
        packet[0] = 0x80;
        packet[1] = 200;
        packet[3] = 6;

        // NTP seconds for 2026-10-12 08:00:00 UTC: seconds since 1900.
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8), (uint)(Start - new DateTimeOffset(1900, 1, 1, 0, 0, 0, TimeSpan.Zero)).TotalSeconds);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(16), rtpTimestamp);
        return packet;
    }

    private static List<int> NalTypes(AccessUnit unit) => [.. NalUnits.Split(unit.Data).Select(nal => nal.Span[0] & 0x1F)];

    [Fact]
    public void Start_raises_tracks_and_nothing_is_delivered_before_it()
    {
        using RtspMediaReceiver receiver = NewReceiver();

        receiver.Receive(VideoData, Frame(1000, Idr));
        bool started = receiver.Start();
        receiver.Receive(VideoData, Frame(4600, Idr));

        Assert.True(started);
        Assert.Equal(["tracks H264/PCMA", "keyframe"], _events);
    }

    [Fact]
    public void Video_begins_with_a_keyframe_and_the_frames_before_it_are_dropped_and_counted()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();

        receiver.Receive(VideoData, Frame(1000, NonIdr));
        receiver.Receive(VideoData, Frame(4600, NonIdr));
        receiver.Receive(VideoData, Frame(8200, Idr));
        receiver.Receive(VideoData, Frame(11800, NonIdr));

        Assert.Equal(["tracks H264/PCMA", "keyframe", "frame"], _events);
        Assert.Equal([7, 8, 5], NalTypes(_video[0]));
        Assert.Equal(2, receiver.FramesBeforeKeyframe);
        Assert.Equal(2, receiver.VideoFrames);
        Assert.Contains("2 frame(s) before the first keyframe", _log.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_frame_split_over_packets_is_one_access_unit()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();

        // FU-A: the unit header says "fragment", the next byte carries start/end and the real type.
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 1000, marker: false, 0x7C, 0x85, 1, 2));
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 1000, marker: false, 0x7C, 0x05, 3, 4));
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 1000, marker: true, 0x7C, 0x45, 5, 6));

        AccessUnit unit = Assert.Single(_video);
        Assert.True(unit.IsKeyframe);
        Assert.Equal([0x65, 1, 2, 3, 4, 5, 6], NalUnits.Split(unit.Data)[^1].ToArray());
    }

    [Fact]
    public void A_frame_that_never_gets_its_marker_is_thrown_away_when_the_timestamp_moves_on()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();
        receiver.Receive(VideoData, Frame(1000, Idr));

        receiver.Receive(VideoData, Rtp(VideoPayloadType, 4600, marker: false, NonIdr));
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 8200, marker: true, [0x41, 0x77]));

        Assert.Equal(1, receiver.AbandonedFrames);
        Assert.Equal(2, _video.Count);
        Assert.Equal([0x41, 0x77], NalUnits.Split(_video[1].Data)[0].ToArray());
        Assert.Contains("WARN", _log.ToString(), StringComparison.Ordinal);
        Assert.Contains("without the marker", _log.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, _pool.Outstanding);
    }

    [Fact]
    public void A_camera_that_never_sets_the_marker_cannot_grow_the_frame_past_the_cap()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();
        byte[] piece = [0x41, .. new byte[998]];
        int mostHeld = 0;

        for (int i = 0; i < 100; i++)
        {
            receiver.Receive(VideoData, Rtp(VideoPayloadType, 1000, marker: false, piece));
            mostHeld = Math.Max(mostHeld, _pool.OutstandingBytes);
        }

        // A hundred packets of a kilobyte, and never more than the cap of four held at once.
        Assert.InRange(receiver.AbandonedFrames, 20, 25);
        Assert.InRange(mostHeld, 1, MaxFrameBytes + 100);
        Assert.Empty(_video);
        Assert.Contains("larger than 4000 bytes", _log.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_fragment_that_never_ends_cannot_grow_past_the_cap_either()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 1000, marker: false, [0x7C, 0x85, .. new byte[900]]));

        for (int i = 0; i < 50; i++)
        {
            receiver.Receive(VideoData, Rtp(VideoPayloadType, 1000, marker: false, [0x7C, 0x05, .. new byte[900]]));
        }

        // The start and four more pass the cap and are thrown away; after that nothing has a start.
        Assert.Equal(1, receiver.AbandonedFrames);
        Assert.Equal(46, receiver.OrphanFragments);
        Assert.Equal(0, receiver.OpenFragmentBytes);
        Assert.Empty(_video);
    }

    [Fact]
    public void An_h264_aggregation_packet_whose_unit_overruns_is_dropped_with_the_frame_in_progress()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();
        _pool.FillWith = 0xEE; // what another camera's video would have left in the pool

        receiver.Receive(VideoData, Rtp(VideoPayloadType, 1000, marker: false, Sps));
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 1000, marker: true, 24, 0, 3, 0x68, 0xCE, 0x01, 0, 200, 0x65, 1));
        receiver.Receive(VideoData, Frame(4600, Idr));

        AccessUnit unit = Assert.Single(_video);
        Assert.Equal([7, 8, 5], NalTypes(unit));
        Assert.DoesNotContain((byte)0xEE, unit.Data.ToArray());
        Assert.Equal(1, receiver.AbandonedFrames);
        Assert.Equal(0, _pool.Outstanding);
    }

    [Fact]
    public void An_h265_aggregation_packet_whose_unit_overruns_is_dropped_with_the_frame_in_progress()
    {
        using RtspMediaReceiver receiver = NewReceiver(VideoCodec.H265);
        receiver.Start();
        _pool.FillWith = 0xEE;
        byte[] vps = [0x40, 0x01, 0x0C];
        byte[] sps = [0x42, 0x01, 0x01];
        byte[] pps = [0x44, 0x01, 0xC1];
        byte[] idr = [0x26, 0x01, 0xAF];

        // Type 48 with a first unit that fits and a second that claims 300 bytes.
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 1000, marker: true, 0x60, 0x01, 0, 3, 0x40, 0x01, 0x0C, 1, 44, 0x26, 0x01));
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 4600, marker: true, [0x60, 0x01, 0, 3, .. vps, 0, 3, .. sps, 0, 3, .. pps, 0, 3, .. idr]));

        AccessUnit unit = Assert.Single(_video);
        Assert.True(unit.IsKeyframe);
        Assert.Equal(4, NalUnits.Split(unit.Data).Count);
        Assert.DoesNotContain((byte)0xEE, unit.Data.ToArray());
        Assert.Equal(1, receiver.AbandonedFrames);
    }

    [Fact]
    public void Only_completed_video_frames_feed_the_watchdog()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();
        receiver.Receive(VideoData, Frame(1000, Idr));

        for (int i = 1; i <= 24; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(250));
            receiver.Receive(AudioData, Rtp(AudioPayloadType, (uint)(i * 2000), marker: false, new byte[160]));
            receiver.Receive(VideoControl, SenderReport(1000));
            receiver.Receive(AudioControl, SenderReport(1000));
            receiver.Receive(VideoData, Rtp(VideoPayloadType + 1, 1000, marker: true, Idr)); // not this track's payload type
            receiver.Receive(VideoData, [1, 2, 3]); // not RTP at all
            receiver.Receive(9, Frame(1000, Idr)); // a channel nobody set up
            receiver.Receive(VideoData, Rtp(VideoPayloadType, 4600, marker: false, 24, 0, 99, 1)); // malformed video
        }

        Assert.Equal(24, _audio.Count);
        Assert.Equal(TimeSpan.FromSeconds(6), _watchdog.Silence);

        receiver.Receive(VideoData, Frame(8200, NonIdr));
        Assert.Equal(TimeSpan.Zero, _watchdog.Silence);
    }

    [Fact]
    public async Task Audio_and_sender_reports_without_video_still_trip_the_watchdog()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();
        receiver.Receive(VideoData, Frame(1000, Idr));
        Task<RtspEndReason> watching = _watchdog.WaitAsync(() => true, CancellationToken.None);

        uint audioTime = 0;
        while (!watching.IsCompleted)
        {
            Task<TimeSpan> nextDelay = _time.NextDelayAsync();
            if (await Task.WhenAny(nextDelay, watching) == watching)
            {
                break;
            }

            receiver.Receive(AudioData, Rtp(AudioPayloadType, audioTime += 2000, marker: false, new byte[160]));
            receiver.Receive(AudioControl, SenderReport(audioTime));
            _time.Advance(await nextDelay);
        }

        Assert.Equal(RtspEndReason.Timeout, await watching.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(Start + Silence, _time.GetUtcNow());
    }

    [Fact]
    public void A_video_sink_that_throws_ends_the_session_naming_the_sink()
    {
        int calls = 0;
        using RtspMediaReceiver receiver = NewReceiver(callbacks: new RtspStreamCallbacks
        {
            Video = _ =>
            {
                calls++;
                throw new InvalidOperationException("the recorder is full");
            },
        });
        receiver.Start();

        receiver.Receive(VideoData, Frame(1000, Idr));
        receiver.Receive(VideoData, Frame(4600, NonIdr));

        (RtspEndReason reason, string detail) = Assert.Single(_ended);
        Assert.Equal(RtspEndReason.SinkFailed, reason);
        Assert.Contains("Video", detail, StringComparison.Ordinal);
        Assert.Equal(1, calls);
        Assert.Contains("FAIL", _log.ToString(), StringComparison.Ordinal);
        Assert.Contains("the recorder is full", _log.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("malformed", _log.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_tracks_sink_that_throws_ends_the_session_before_any_frame()
    {
        int frames = 0;
        using RtspMediaReceiver receiver = NewReceiver(callbacks: new RtspStreamCallbacks
        {
            Tracks = _ => throw new ArgumentException("no such codec"),
            Video = _ => frames++,
        });

        bool started = receiver.Start();
        receiver.Receive(VideoData, Frame(1000, Idr));

        Assert.False(started);
        (RtspEndReason reason, string detail) = Assert.Single(_ended);
        Assert.Equal(RtspEndReason.SinkFailed, reason);
        Assert.Contains("Tracks", detail, StringComparison.Ordinal);
        Assert.Equal(0, frames);
        Assert.Contains("no such codec", _log.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void An_audio_or_sender_report_sink_that_throws_ends_the_session_too()
    {
        using RtspMediaReceiver audioFails = NewReceiver(callbacks: new RtspStreamCallbacks { Audio = _ => throw new ArgumentOutOfRangeException("frame") });
        audioFails.Start();
        audioFails.Receive(AudioData, Rtp(AudioPayloadType, 0, marker: false, new byte[160]));

        using RtspMediaReceiver reportFails = NewReceiver(callbacks: new RtspStreamCallbacks { SenderReport = _ => throw new NotSupportedException() });
        reportFails.Start();
        reportFails.Receive(VideoControl, SenderReport(1000));

        Assert.Equal([RtspEndReason.SinkFailed, RtspEndReason.SinkFailed], _ended.Select(end => end.Reason));
        Assert.Contains("Audio", _ended[0].Detail, StringComparison.Ordinal);
        Assert.Contains("SenderReport", _ended[1].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_sender_report_is_passed_on_and_asks_for_a_receiver_report_on_its_channel()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();

        receiver.Receive(VideoControl, SenderReport(123_456));
        receiver.Receive(AudioControl, SenderReport(777));

        Assert.Equal(
            [new RtcpSenderReport(RtspTrackKind.Video, Start, 123_456), new RtcpSenderReport(RtspTrackKind.Audio, Start, 777)],
            _reports);
        Assert.Equal([VideoControl, AudioControl], _reportsWanted);
    }

    [Fact]
    public void A_goodbye_ends_the_session_as_closed_by_camera()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();

        receiver.Receive(VideoControl, [0x81, 203, 0, 1, 0x11, 0x22, 0x33, 0x44]);

        Assert.Equal(RtspEndReason.ClosedByCamera, Assert.Single(_ended).Reason);
    }

    [Fact]
    public void G711_packets_are_delivered_as_they_are_on_the_audio_timeline()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();
        byte[] samples = [.. Enumerable.Range(0, 160).Select(i => (byte)i)];

        receiver.Receive(AudioData, Rtp(AudioPayloadType, 5000, marker: false, samples));
        receiver.Receive(AudioData, Rtp(AudioPayloadType, 5160, marker: false, samples));

        Assert.Equal(2, _audio.Count);
        Assert.Equal(("PCMA", 8000), (_audio[0].Codec, _audio[0].ClockRate));
        Assert.Equal(samples, _audio[0].Data.ToArray());
        Assert.Equal(TimeSpan.FromMilliseconds(20), _audio[1].Time.Since(_audio[0].Time));
    }

    [Fact]
    public void Every_aac_frame_of_a_packet_is_delivered_a_frame_length_apart()
    {
        using RtspMediaReceiver receiver = NewReceiver(audioCodec: "AAC");
        receiver.Start();

        // Two frames of three bytes: 32 bits of headers, sizes in the top 13 bits of each.
        receiver.Receive(AudioData, Rtp(AudioPayloadType, 0, marker: true, 0, 32, 0, 24, 0, 24, 1, 2, 3, 4, 5, 6));

        Assert.Equal([[1, 2, 3], [4, 5, 6]], _audio.Select(frame => frame.Data.ToArray()));
        Assert.Equal(TimeSpan.FromMilliseconds(64), _audio[1].Time.Since(_audio[0].Time));
    }

    [Fact]
    public void Channels_the_camera_chose_itself_are_used()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.SetChannels(RtspTrackKind.Video, 4, 5);
        receiver.Start();

        receiver.Receive(VideoData, Frame(1000, Idr));
        receiver.Receive(4, Frame(4600, Idr));
        receiver.Receive(5, SenderReport(1));

        Assert.Single(_video);
        Assert.Equal([5], _reportsWanted);
    }

    [Fact]
    public void Dropping_the_audio_track_leaves_video_alone()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.DropAudio();
        receiver.Start();

        receiver.Receive(AudioData, Rtp(AudioPayloadType, 0, marker: false, new byte[160]));
        receiver.Receive(VideoData, Frame(1000, Idr));

        Assert.Null(receiver.Audio);
        Assert.Empty(_audio);
        Assert.Equal(["tracks H264/none", "keyframe"], _events);
    }

    [Fact]
    public void A_frame_in_progress_gives_its_pooled_buffers_back_when_the_session_ends()
    {
        RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 1000, marker: false, Sps));
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 1000, marker: false, Pps));
        Assert.Equal(2, _pool.Outstanding);

        receiver.Dispose();

        Assert.Equal(0, _pool.Outstanding);
    }

    [Fact]
    public void Completed_frames_give_their_pooled_buffers_back()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();

        for (uint i = 0; i < 50; i++)
        {
            receiver.Receive(VideoData, Frame(1000 + (i * 3600), i % 25 == 0 ? Idr : NonIdr));
        }

        Assert.Equal(50, _video.Count);
        Assert.Equal(0, _pool.Outstanding);
    }

    [Theory]
    [InlineData(VideoCodec.H264)]
    [InlineData(VideoCodec.H265)]
    public void Random_bytes_on_every_channel_never_throw_and_never_blame_a_sink(VideoCodec codec)
    {
        using RtspMediaReceiver receiver = NewReceiver(codec, audioCodec: "AAC");
        receiver.Start();
        var random = new Random(20261012);

        for (int i = 0; i < 20_000; i++)
        {
            byte[] packet = new byte[random.Next(0, 80)];
            random.NextBytes(packet);
            if (packet.Length >= 2 && i % 2 == 0)
            {
                // Half of them look enough like this session's RTP to reach the depacketizers.
                packet[0] = 0x80;
                packet[1] = (byte)((random.Next(2) * 0x80) | (i % 4 == 0 ? VideoPayloadType : AudioPayloadType));
            }

            receiver.Receive(random.Next(0, 5), packet);
        }

        Assert.DoesNotContain(_ended, end => end.Reason == RtspEndReason.SinkFailed);
    }

    /// <summary>A pool that knows what is still rented, and can pre-fill buffers the way a used pool would.</summary>
    private sealed class CountingPool : MemoryPool<byte>
    {
        private int _outstanding;
        private int _outstandingBytes;

        public int Outstanding => _outstanding;

        public int OutstandingBytes => _outstandingBytes;

        /// <summary>The largest buffer ever asked for: what the largest unit the library handed over needed.</summary>
        public int LargestRent { get; private set; }

        public byte FillWith { get; set; }

        public override int MaxBufferSize => int.MaxValue;

        public override IMemoryOwner<byte> Rent(int minBufferSize = -1)
        {
            int size = Math.Max(minBufferSize, 1);
            LargestRent = Math.Max(LargestRent, size);
            byte[] buffer = new byte[size];
            Array.Fill(buffer, FillWith);
            Interlocked.Increment(ref _outstanding);
            Interlocked.Add(ref _outstandingBytes, size);
            return new Owner(this, buffer);
        }

        protected override void Dispose(bool disposing)
        {
        }

        private sealed class Owner(CountingPool pool, byte[] buffer) : IMemoryOwner<byte>
        {
            private bool _returned;

            public Memory<byte> Memory => buffer;

            public void Dispose()
            {
                if (!_returned)
                {
                    _returned = true;
                    Interlocked.Decrement(ref pool._outstanding);
                    Interlocked.Add(ref pool._outstandingBytes, -buffer.Length);
                }
            }
        }
    }
}
