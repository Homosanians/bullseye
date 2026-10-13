using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using static Bullseye.Tests.Unit.Ingest.VideoPayloads;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>
/// What the receiver does with the video its depacketizer gives it or throws away: the
/// wait for a keyframe, the counters, and a log that a broken camera cannot flood. The
/// packet formats themselves are tested on the depacketizers.
/// </summary>
public sealed partial class RtspMediaReceiverTests
{
    private string[] LogLines() => _log.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public void A_stream_that_sends_no_keyframe_does_not_feed_the_watchdog()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();

        for (uint i = 0; i < 100; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(40));
            receiver.Receive(VideoData, Frame(1000 + (i * 3600), NonIdr));
        }

        // Frames arrive, but nothing can be delivered: to the watchdog that is silence, so the
        // session ends with a timeout and the stream is connected to again.
        Assert.Empty(_video);
        Assert.Equal(100, receiver.FramesBeforeKeyframe);
        Assert.Equal(TimeSpan.FromSeconds(4), _watchdog.Silence);

        receiver.Receive(VideoData, Frame(400_000, Idr));
        Assert.Equal(TimeSpan.Zero, _watchdog.Silence);
    }

    [Fact]
    public async Task The_frame_count_can_be_read_from_another_thread_while_frames_arrive()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();
        receiver.Receive(VideoData, Frame(1000, Idr));
        using var stop = new CancellationTokenSource();
        long last = 0;
        bool wentBack = false;
        Task reading = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                long now = receiver.VideoFrames;
                wentBack |= now < last;
                last = now;
            }
        });

        for (uint i = 1; i <= 20_000; i++)
        {
            receiver.Receive(VideoData, Frame(1000 + (i * 3600), NonIdr));
        }

        await stop.CancelAsync();
        await reading;

        Assert.False(wentBack);
        Assert.Equal(20_001, receiver.VideoFrames);
    }

    [Fact]
    public void Ending_before_a_keyframe_came_is_not_for_the_receiver_to_judge()
    {
        // Whether that deserves a warning depends on why the session ended, which the session knows.
        RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();
        receiver.Receive(VideoData, Frame(1000, NonIdr));

        receiver.Dispose();

        Assert.Equal(1, receiver.FramesBeforeKeyframe);
        Assert.DoesNotContain("WARN", _log.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void Frames_split_into_fragments_come_out_whole_one_after_the_other(VideoCodec codec)
    {
        using RtspMediaReceiver receiver = NewReceiver(codec);
        receiver.Start();
        receiver.Receive(VideoData, Frame(1000, Nal(codec, KeySlice(codec), 0xAF)));

        for (uint i = 1; i <= 50; i++)
        {
            uint timestamp = 1000 + (i * 3600);
            receiver.Receive(VideoData, Rtp(VideoPayloadType, timestamp, marker: false, Fragment(codec, StartBit, Slice, 0xE0, (byte)i, 1)));
            receiver.Receive(VideoData, Rtp(VideoPayloadType, timestamp, marker: false, Fragment(codec, 0, Slice, 2, 3)));
            receiver.Receive(VideoData, Rtp(VideoPayloadType, timestamp, marker: true, Fragment(codec, EndBit, Slice, 4, (byte)i)));
        }

        Assert.Equal(51, _video.Count);
        for (int i = 1; i <= 50; i++)
        {
            Assert.Equal([Nal(codec, Slice, 0xE0, (byte)i, 1, 2, 3, 4, (byte)i)], NalUnits.Split(_video[i].Data).Select(nal => nal.ToArray()));
        }

        Assert.Equal(0, receiver.DiscardedFrames);
        Assert.Equal(0, receiver.HeldFrameBytes);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void Fragments_with_no_start_cost_their_own_frame_and_no_other(VideoCodec codec)
    {
        using RtspMediaReceiver receiver = NewReceiver(codec);
        receiver.Start();
        receiver.Receive(VideoData, Frame(1000, Nal(codec, KeySlice(codec), 0xAF)));
        byte[] filler = new byte[900];

        for (uint i = 1; i <= 40; i++)
        {
            // A middle and an end with the marker, neither with a start; then an ordinary frame.
            receiver.Receive(VideoData, Rtp(VideoPayloadType, 1000 + (i * 10_800), marker: true, Fragment(codec, 0, Slice, filler)));
            receiver.Receive(VideoData, Rtp(VideoPayloadType, 4600 + (i * 10_800), marker: true, Fragment(codec, EndBit, Slice, filler)));
            receiver.Receive(VideoData, Frame(8200 + (i * 10_800), Nal(codec, Slice, 0xE0, (byte)i)));
        }

        Assert.Equal(41, _video.Count);
        Assert.All(_video.Skip(1), unit => Assert.Single(NalUnits.Split(unit.Data)));
        Assert.Equal(80, receiver.OrphanFragments);
        Assert.Equal(80, receiver.DiscardedFrames);
        Assert.Equal(0, receiver.HeldFrameBytes);
        Assert.InRange(receiver.MostHeldFrameBytes, 1, 8);
    }

    [Fact]
    public void A_lost_packet_costs_one_frame_and_the_session_goes_on()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();
        receiver.Receive(VideoData, Frame(1000, Idr));

        receiver.Receive(VideoData, Rtp(VideoPayloadType, 4600, marker: false, Fragment(VideoCodec.H264, StartBit, Slice, 1)));
        LoseVideoPacket();
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 4600, marker: true, Fragment(VideoCodec.H264, EndBit, Slice, 3)));
        receiver.Receive(VideoData, Frame(8200, NonIdr));

        Assert.Equal(2, _video.Count);
        Assert.Equal([NonIdr], NalUnits.Split(_video[1].Data).Select(nal => nal.ToArray()));
        Assert.Equal(1, receiver.DiscardedFrames);
        Assert.Empty(_ended);
        Assert.Contains("a packet of it was lost", Assert.Single(LogLines(), line => line.Contains("WARN", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)] // undefined
    [InlineData(25)] // STAP-B
    [InlineData(26)] // MTAP16
    [InlineData(27)] // MTAP24
    [InlineData(29)] // FU-B
    [InlineData(30)]
    public void A_packet_of_a_kind_the_driver_does_not_read_costs_its_frame_and_says_so_once(int nalType)
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();
        receiver.Receive(VideoData, Frame(1000, Idr));

        for (uint i = 1; i <= 20; i++)
        {
            receiver.Receive(VideoData, Rtp(VideoPayloadType, 1000 + (i * 7200), marker: true, (byte)nalType, 0x85, 2, 3));
            receiver.Receive(VideoData, Frame(4600 + (i * 7200), NonIdr));
        }

        Assert.Equal(21, _video.Count);
        Assert.Equal(20, receiver.DiscardedFrames);
        Assert.Equal(Idr.Length, receiver.MostHeldFrameBytes);
        Assert.Contains("of a kind the driver does not read", Assert.Single(LogLines(), line => line.Contains("WARN", StringComparison.Ordinal) && line.Contains("Threw away", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public void A_camera_that_sends_nothing_but_broken_video_cannot_flood_the_log()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();

        for (uint i = 0; i < 600; i++)
        {
            receiver.Receive(VideoData, Rtp(VideoPayloadType, i * 3600, marker: true, Fragment(VideoCodec.H264, EndBit, Slice, 1)));
            receiver.Receive(VideoData, [0x9F, 0x60, 0, 1, 0, 0, 0, 2, 1, 2, 3, 4, 9, 9]);
        }

        // The first frame thrown away is a warning, then every 250th: three for six hundred.
        string[] lines = LogLines();
        Assert.Equal(600, receiver.DiscardedFrames);
        Assert.Equal(3, lines.Count(line => line.Contains("WARN", StringComparison.Ordinal)));
        Assert.Contains("500 so far", lines.Last(line => line.Contains("WARN", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.InRange(lines.Length, 3, 12);
    }

    [Fact]
    public void What_was_dropped_is_summed_up_in_one_line_when_the_session_ends()
    {
        RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();
        receiver.Receive(VideoData, Frame(1000, Idr));
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 4600, marker: true, 0x7D, 0x85)); // FU-B
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 8200, marker: true, 0x18, 0, 9, 1)); // STAP-A that overruns
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 11_800, marker: true, 0x7C, 0x45, 1)); // an end with no start
        LoseVideoPacket();
        receiver.Receive(VideoData, Frame(15_400, NonIdr));

        receiver.Dispose();
        receiver.Dispose();

        string summary = Assert.Single(LogLines(), line => line.Contains("thrown away", StringComparison.Ordinal) && line.Contains("DBUG", StringComparison.Ordinal));
        Assert.Contains("3 frame(s)", summary, StringComparison.Ordinal);
        Assert.Contains("1 malformed", summary, StringComparison.Ordinal);
        Assert.Contains("1 of a kind not read", summary, StringComparison.Ordinal);
        Assert.Contains("1 fragment(s) without a start", summary, StringComparison.Ordinal);
        Assert.Contains("1 gap(s)", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void A_session_without_anything_dropped_ends_without_a_summary()
    {
        RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();
        receiver.Receive(VideoData, Frame(1000, Idr));

        receiver.Dispose();

        Assert.DoesNotContain("thrown away", _log.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(new byte[] { 0x9F, 0x60, 0, 1, 0, 0, 0, 2, 1, 2, 3, 4, 9, 9 })] // fifteen sources and an extension in 14 bytes
    [InlineData(new byte[] { 0x90, 0x60, 0, 1, 0, 0, 0, 2, 1, 2, 3, 4, 0xBE, 0xDE, 0xFF, 0xFF, 1, 2, 3, 4 })] // an extension longer than the packet
    [InlineData(new byte[] { 0xA0, 0x60, 0, 1, 0, 0, 0, 2, 1, 2, 3, 4, 0x65, 9, 200 })] // more padding than packet
    public void A_packet_whose_header_does_not_fit_it_is_dropped_before_it_is_read_as_video(byte[] packet)
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();
        receiver.Receive(VideoData, Frame(1000, Idr));

        receiver.Receive(VideoData, packet);
        receiver.Receive(VideoData, Frame(4600, NonIdr));

        Assert.Equal(2, _video.Count);
        Assert.Equal(0, receiver.DiscardedFrames);
        Assert.Contains("malformed video RTP packet", _log.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_frame_stuffed_with_the_smallest_parameter_sets_is_not_delivered_and_later_keyframes_stay_small(VideoCodec codec)
    {
        using RtspMediaReceiver receiver = NewReceiver(codec);
        receiver.Start();
        byte[] key = Nal(codec, KeySlice(codec), 0xAF);
        byte[] smallest = codec == VideoCodec.H264 ? [0x67] : [0x42, 0x01];
        receiver.Receive(VideoData, Frame(1000, key));
        int ordinary = _video[0].Data.Length;

        // More sets than any stream has, well under the byte cap, then the keyframe they came for.
        for (int i = 0; i < 1200; i++)
        {
            receiver.Receive(VideoData, Rtp(VideoPayloadType, 4600, marker: false, smallest));
        }

        receiver.Receive(VideoData, Frame(4600, key));
        receiver.Receive(VideoData, Frame(8200, key));

        Assert.Equal(2, _video.Count);
        Assert.Equal(ordinary, _video[1].Data.Length);
        Assert.Equal(1, receiver.DiscardedFrames);
        Assert.Contains("more parameter sets", Assert.Single(LogLines(), line => line.Contains("Threw away", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public void A_packet_of_nothing_but_padding_does_not_cost_the_frame_in_progress()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();
        byte[] padding = Rtp(VideoPayloadType, 1000, marker: false, 0, 0, 0, 4);
        padding[0] |= 0x20; // the padding bit: the last byte counts the bytes that are no payload

        receiver.Receive(VideoData, Rtp(VideoPayloadType, 1000, marker: false, Fragment(VideoCodec.H264, StartBit, 5, 0x88)));
        receiver.Receive(VideoData, padding);
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 1000, marker: true, Fragment(VideoCodec.H264, EndBit, 5, 0x84)));

        Assert.Equal([Sps, Pps, [0x65, 0x88, 0x84]], NalUnits.Split(Assert.Single(_video).Data).Select(nal => nal.ToArray()));
        Assert.Equal(0, receiver.DiscardedFrames);
        Assert.DoesNotContain("malformed", _log.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_stream_described_with_decoding_order_numbers_is_warned_about_once_when_it_starts()
    {
        using RtspMediaReceiver receiver = NewReceiver(VideoCodec.H265, decodingOrderNumbers: true);

        receiver.Start();
        receiver.Start();

        // The numbers are stepped over, not used: units that came out of decoding order stay so.
        string warning = Assert.Single(LogLines(), line => line.Contains("sprop-max-don-diff", StringComparison.Ordinal));
        Assert.Contains("WARN", warning, StringComparison.Ordinal);
        Assert.Contains("not supported", warning, StringComparison.Ordinal);
        Assert.Equal(["tracks H265/PCMA"], _events);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_stream_without_decoding_order_numbers_starts_without_that_warning(VideoCodec codec)
    {
        using RtspMediaReceiver receiver = NewReceiver(codec);

        receiver.Start();

        Assert.DoesNotContain("sprop-max-don-diff", _log.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("WARN", _log.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_keyframe_that_names_parameter_sets_the_camera_never_sent_is_not_delivered_and_says_so()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();

        // An IDR slice that begins its picture and uses picture parameter set 5; the camera described number 0.
        receiver.Receive(VideoData, Frame(1000, 0x65, 0x88, 0x30));
        receiver.Receive(VideoData, Frame(4600, NonIdr));
        receiver.Receive(VideoData, Frame(8200, Idr));

        // Video still begins with a keyframe that can be decoded: the frame between is dropped as before one.
        AccessUnit unit = Assert.Single(_video);
        Assert.True(unit.IsKeyframe);
        Assert.Equal(1, receiver.DiscardedFrames);
        Assert.Equal(0, receiver.OutOfChainFrames);
        Assert.Equal(1, receiver.FramesBeforeKeyframe);
        Assert.Contains("parameter sets are not known", Assert.Single(LogLines(), line => line.Contains("Threw away", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public void The_warning_for_an_unresolved_keyframe_names_the_picture_set_it_looked_for()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();

        // An IDR slice that uses picture parameter set 5; the camera described number 0.
        receiver.Receive(VideoData, Frame(1000, 0x65, 0x88, 0x30));

        string warning = Assert.Single(LogLines(), line => line.Contains("Threw away", StringComparison.Ordinal));
        Assert.Contains("WARN", warning, StringComparison.Ordinal);
        Assert.Contains("picture parameter set 5 is not known", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void The_warning_for_an_unresolved_keyframe_names_the_sequence_set_when_that_is_the_missing_link()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();

        // Picture parameter set 1, which names sequence parameter set 4; the camera described number 0 of each.
        // Then an IDR slice that uses picture parameter set 1.
        receiver.Receive(VideoData, Frame(1000, 0x68, 0x45, 0x80));
        receiver.Receive(VideoData, Frame(1000, 0x65, 0x88, 0x50));

        string warning = Assert.Single(LogLines(), line => line.Contains("Threw away", StringComparison.Ordinal));
        Assert.Contains("sequence parameter set 4, named by picture parameter set 1, is not known", warning, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_stream_with_one_picture_set_for_keyframes_and_another_for_the_rest_is_received_whole(VideoCodec codec)
    {
        using RtspMediaReceiver receiver = NewReceiver(codec);
        receiver.Start();

        // The camera described picture set 0; number 1 comes in the stream, on the same sequence set.
        receiver.Receive(VideoData, Frame(1000, SliceFixtures.Pps(codec, 1, 0)));
        receiver.Receive(VideoData, Frame(1000, SliceFixtures.KeySlice(codec, 0)));
        receiver.Receive(VideoData, Frame(4600, SliceFixtures.DeltaSlice(codec, 1)));
        receiver.Receive(VideoData, Frame(8200, SliceFixtures.DeltaSlice(codec, 1)));

        Assert.Equal(["tracks " + codec + "/PCMA", "keyframe", "frame", "frame"], _events);
        Assert.Equal(0, receiver.DiscardedFrames);
        Assert.DoesNotContain("WARN", _log.ToString(), StringComparison.Ordinal);
        Assert.Contains(SliceFixtures.Pps(codec, 1, 0), NalUnits.Split(_video[0].Data).Select(nal => nal.ToArray()));
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_group_with_a_slice_that_names_an_unknown_picture_set_is_given_up_with_a_warning_that_names_the_stream_and_the_sets(VideoCodec codec)
    {
        using RtspMediaReceiver receiver = NewReceiver(codec);
        var options = new RtspStreamOptions { CameraId = "gate", Role = StreamRole.Main, Address = new Uri("rtsp://camera.test:8554/stream1") };
        using IDisposable? scope = _logger!.BeginScope(RtspStreamReceiver.LogScope(options));
        receiver.Start();

        // The camera described picture set 0; number 1 comes in the stream, on the same sequence
        // set. Number 5 is never sent.
        receiver.Receive(VideoData, Frame(1000, SliceFixtures.Pps(codec, 1, 0)));
        receiver.Receive(VideoData, Frame(1000, SliceFixtures.KeySlice(codec, 0)));
        receiver.Receive(VideoData, Frame(4600, SliceFixtures.DeltaSlice(codec, 1)));
        receiver.Receive(VideoData, Frame(8200, SliceFixtures.DeltaSlice(codec, 5)));
        receiver.Receive(VideoData, Frame(11_800, SliceFixtures.DeltaSlice(codec, 0)));
        _time.Advance(TimeSpan.FromSeconds(1));
        receiver.Receive(VideoData, Frame(91_000, SliceFixtures.KeySlice(codec, 0)));
        receiver.Receive(VideoData, Frame(94_600, SliceFixtures.DeltaSlice(codec, 1)));

        Assert.Equal(["tracks " + codec + "/PCMA", "keyframe", "frame", "keyframe", "frame"], _events);
        Assert.Equal(2, receiver.OutOfChainFrames);
        Assert.Equal(2, receiver.DiscardedFrames);
        string warning = Assert.Single(LogLines(), line => line.Contains("WARN", StringComparison.Ordinal));

        // The stream in the text of the line and in its scope, the set named, and the sets the group has.
        Assert.Contains("the video of gate/main", warning, StringComparison.Ordinal);
        Assert.Contains("a slice names picture parameter set 5", warning, StringComparison.Ordinal);
        Assert.Contains("(0, 1, on sequence parameter set 0)", warning, StringComparison.Ordinal);
        Assert.EndsWith("{Camera=gate, Stream=main}", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void A_group_given_up_is_warned_about_also_after_other_frames_were_thrown_away()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();
        receiver.Receive(VideoData, Frame(1000, SliceFixtures.KeySlice(VideoCodec.H264, 0)));

        // Two frames lost to a packet of a kind that is not read: the first is a line, the second is not.
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 4600, marker: true, 0x7D, 0x85));
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 8200, marker: true, 0x7D, 0x85));
        receiver.Receive(VideoData, Frame(11_800, SliceFixtures.DeltaSlice(VideoCodec.H264, 2)));

        string[] warnings = [.. LogLines().Where(line => line.Contains("WARN", StringComparison.Ordinal))];
        Assert.Equal(2, warnings.Length);
        Assert.Contains("of a kind the driver does not read", warnings[0], StringComparison.Ordinal);
        Assert.Contains("a slice names picture parameter set 2", warnings[1], StringComparison.Ordinal);
        Assert.Equal(3, receiver.DiscardedFrames);
    }

    [Fact]
    public void A_camera_that_names_an_unknown_picture_set_in_every_group_cannot_flood_the_log()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();

        for (uint group = 0; group < 600; group++)
        {
            uint at = group * 90_000;
            _time.Advance(TimeSpan.FromSeconds(group == 0 ? 0 : 1));
            receiver.Receive(VideoData, Frame(at, SliceFixtures.KeySlice(VideoCodec.H264, 0)));
            receiver.Receive(VideoData, Frame(at + 3600, SliceFixtures.DeltaSlice(VideoCodec.H264, 2)));
            receiver.Receive(VideoData, Frame(at + 7200, SliceFixtures.DeltaSlice(VideoCodec.H264, 2)));
        }

        // The first group given up is a warning, then every 250th: three for six hundred, whatever
        // the number of frames that went with them.
        string[] warnings = [.. LogLines().Where(line => line.Contains("WARN", StringComparison.Ordinal))];
        Assert.Equal(600, _video.Count);
        Assert.Equal(1200, receiver.OutOfChainFrames);
        Assert.Equal(3, warnings.Length);
        Assert.All(warnings, line => Assert.Contains("a slice names picture parameter set 2", line, StringComparison.Ordinal));
        Assert.Contains("500 such group(s)", warnings[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void Frames_behind_a_first_keyframe_that_was_thrown_away_for_its_picture_sets_are_still_frames_before_a_keyframe()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();

        // The session's first keyframe has a second slice that names picture set 5, which nobody
        // sent. No group was delivered yet, so the frames behind it are what they were: frames
        // before a keyframe, which the session reports when no keyframe ever comes.
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 1000, marker: false, SliceFixtures.KeySlice(VideoCodec.H264, 0)));
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 1000, marker: true, SliceFixtures.KeySlice(VideoCodec.H264, 5, first: false)));
        receiver.Receive(VideoData, Frame(4600, SliceFixtures.DeltaSlice(VideoCodec.H264, 0)));
        receiver.Receive(VideoData, Frame(8200, SliceFixtures.DeltaSlice(VideoCodec.H264, 0)));

        Assert.Empty(_video);
        Assert.Equal(2, receiver.FramesBeforeKeyframe);
        Assert.Equal(1, receiver.OutOfChainFrames);
        Assert.Equal(1, receiver.DiscardedFrames);
        Assert.Contains("a slice names picture parameter set 5", Assert.Single(LogLines(), line => line.Contains("WARN", StringComparison.Ordinal)), StringComparison.Ordinal);
    }
}
