using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>
/// Fragments that have no start: the library appends every one of them to a buffer it
/// clears only on a start fragment, so they must never reach it.
/// </summary>
public sealed partial class RtspMediaReceiverTests
{
    private const byte StartBit = 0x80;
    private const byte EndBit = 0x40;

    public static TheoryData<VideoCodec> BothCodecs => [VideoCodec.H264, VideoCodec.H265];

    private static byte[] Fragment(VideoCodec codec, byte bits, params byte[] data) =>
        codec == VideoCodec.H264
            ? [0x7C, (byte)(bits | 0x01), .. data] // FU-A carrying a unit of type 1
            : [0x62, 0x01, (byte)(bits | 0x01), .. data]; // FU carrying a unit of type 1

    private static byte[] KeyUnit(VideoCodec codec) => codec == VideoCodec.H264 ? Idr : [0x26, 0x01, 0xAF];

    private static byte[] PlainUnit(VideoCodec codec, byte mark) => codec == VideoCodec.H264 ? [0x41, mark] : [0x02, 0x01, mark];

    private static byte[][] UnitsOf(AccessUnit unit) => [.. NalUnits.Split(unit.Data).Select(nal => nal.ToArray())];

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_continuation_fragment_before_every_frame_at_the_frames_own_timestamp_never_reaches_the_library(VideoCodec codec)
    {
        using RtspMediaReceiver receiver = NewReceiver(codec);
        receiver.Start();
        receiver.Receive(VideoData, Frame(1000, KeyUnit(codec)));
        byte[] filler = new byte[900];

        // No timestamp change is ever seen and every frame completes, so nothing but the fragment's
        // own missing start can tell that the continuation belongs to nothing.
        for (uint i = 1; i <= 300; i++)
        {
            uint timestamp = 1000 + (i * 3600);
            receiver.Receive(VideoData, Rtp(VideoPayloadType, timestamp, marker: false, Fragment(codec, 0, filler)));
            receiver.Receive(VideoData, Rtp(VideoPayloadType, timestamp, marker: true, PlainUnit(codec, (byte)i)));
        }

        // Had the 300 continuations been kept, this end fragment would hand all 270 kB over as one unit.
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 2_000_000, marker: true, Fragment(codec, EndBit, 9)));

        Assert.Equal(301, _video.Count);
        Assert.All(_video.Skip(1), unit => Assert.Single(UnitsOf(unit)));
        Assert.Equal(PlainUnit(codec, 44), UnitsOf(_video[44])[0]);
        Assert.Equal(301, receiver.OrphanFragments);
        Assert.Equal(0, receiver.AbandonedFrames);
        Assert.Equal(0, receiver.OpenFragmentBytes);
        Assert.InRange(_pool.LargestRent, 1, 64);
        Assert.Equal(0, _pool.Outstanding);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void End_fragments_with_no_start_are_dropped_instead_of_delivered_as_one_growing_unit(VideoCodec codec)
    {
        using RtspMediaReceiver receiver = NewReceiver(codec);
        receiver.Start();
        receiver.Receive(VideoData, Frame(1000, KeyUnit(codec)));
        byte[] filler = new byte[900];

        for (uint i = 1; i <= 300; i++)
        {
            receiver.Receive(VideoData, Rtp(VideoPayloadType, 1000 + (i * 3600), marker: true, Fragment(codec, EndBit, filler)));
        }

        Assert.Single(_video);
        Assert.Equal(300, receiver.OrphanFragments);
        Assert.Equal(0, receiver.OpenFragmentBytes);
        Assert.InRange(_pool.LargestRent, 1, 64);
        Assert.Equal(0, _pool.Outstanding);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void Fragmented_frames_with_start_middle_and_end_still_come_out_whole(VideoCodec codec)
    {
        using RtspMediaReceiver receiver = NewReceiver(codec);
        receiver.Start();
        receiver.Receive(VideoData, Frame(1000, KeyUnit(codec)));

        for (uint i = 1; i <= 50; i++)
        {
            uint timestamp = 1000 + (i * 3600);
            receiver.Receive(VideoData, Rtp(VideoPayloadType, timestamp, marker: false, Fragment(codec, StartBit, (byte)i, 1)));
            receiver.Receive(VideoData, Rtp(VideoPayloadType, timestamp, marker: false, Fragment(codec, 0, 2, 3)));
            receiver.Receive(VideoData, Rtp(VideoPayloadType, timestamp, marker: true, Fragment(codec, EndBit, 4, (byte)i)));
        }

        Assert.Equal(51, _video.Count);
        for (int i = 1; i <= 50; i++)
        {
            // The unit header is rebuilt from the fragment header: type 1 for both codecs here.
            byte[] expected = codec == VideoCodec.H264
                ? [0x61, (byte)i, 1, 2, 3, 4, (byte)i]
                : [0x02, 0x01, (byte)i, 1, 2, 3, 4, (byte)i];
            Assert.Equal([expected], UnitsOf(_video[i]));
        }

        Assert.Equal(0, receiver.OrphanFragments);
        Assert.Equal(0, receiver.AbandonedFrames);
        Assert.Equal(0, _pool.Outstanding);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_started_unit_that_frames_complete_around_does_not_keep_taking_fragments(VideoCodec codec)
    {
        using RtspMediaReceiver receiver = NewReceiver(codec);
        receiver.Start();
        receiver.Receive(VideoData, Frame(1000, KeyUnit(codec)));
        byte[] filler = new byte[900];

        // One real start, never ended. Each completed frame closes it, so the continuations that
        // follow are orphans: the count of an open unit is not something a frame may start over.
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 4600, marker: false, Fragment(codec, StartBit, filler)));
        long mostOpen = receiver.OpenFragmentBytes;
        for (uint i = 1; i <= 200; i++)
        {
            receiver.Receive(VideoData, Rtp(VideoPayloadType, 4600, marker: true, PlainUnit(codec, (byte)i)));
            receiver.Receive(VideoData, Rtp(VideoPayloadType, 4600, marker: false, Fragment(codec, 0, filler)));
            mostOpen = Math.Max(mostOpen, receiver.OpenFragmentBytes);
        }

        Assert.InRange(mostOpen, 900, 1000);
        Assert.Equal(200, receiver.OrphanFragments);
        Assert.Equal(201, _video.Count);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_started_unit_whose_fragments_never_end_is_cut_at_the_cap_whatever_markers_they_carry(VideoCodec codec)
    {
        using RtspMediaReceiver receiver = NewReceiver(codec);
        receiver.Start();
        byte[] filler = new byte[900];
        long mostOpen = 0;

        receiver.Receive(VideoData, Rtp(VideoPayloadType, 1000, marker: false, Fragment(codec, StartBit, filler)));
        for (uint i = 1; i <= 100; i++)
        {
            // Marked although it ends nothing: the marker may not start the count over.
            receiver.Receive(VideoData, Rtp(VideoPayloadType, 1000, marker: true, Fragment(codec, 0, filler)));
            mostOpen = Math.Max(mostOpen, receiver.OpenFragmentBytes);
        }

        // The start and three more fit under the cap of 4,000; the fourth cuts the unit, and the
        // depacketizer that held it is replaced. Everything after that has no start.
        Assert.InRange(mostOpen, 3000, MaxFrameBytes);
        Assert.Equal(1, receiver.AbandonedFrames);
        Assert.Equal(96, receiver.OrphanFragments);
        Assert.Equal(0, receiver.OpenFragmentBytes);
        Assert.Empty(_video);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_continuation_that_arrives_with_a_new_timestamp_is_not_carried_into_the_new_depacketizer(VideoCodec codec)
    {
        using RtspMediaReceiver receiver = NewReceiver(codec);
        receiver.Start();
        byte[] filler = new byte[900];

        receiver.Receive(VideoData, Rtp(VideoPayloadType, 1000, marker: false, Fragment(codec, StartBit, filler)));
        for (uint i = 1; i <= 100; i++)
        {
            receiver.Receive(VideoData, Rtp(VideoPayloadType, 1000 + (i * 3600), marker: true, Fragment(codec, 0, filler)));
        }

        // The first one throws the started unit away (a new timestamp before it ended) and is then
        // itself a fragment without a start, like all that follow.
        Assert.Equal(1, receiver.AbandonedFrames);
        Assert.Equal(100, receiver.OrphanFragments);
        Assert.Equal(0, receiver.OpenFragmentBytes);
        Assert.Empty(_video);
    }

    [Fact]
    public void The_first_orphan_is_a_warning_and_the_rest_are_not_one_each()
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();

        for (uint i = 0; i < 600; i++)
        {
            receiver.Receive(VideoData, Rtp(VideoPayloadType, i * 3600, marker: true, Fragment(VideoCodec.H264, EndBit, 1)));
        }

        string[] lines = _log.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Count(line => line.Contains("WARN", StringComparison.Ordinal)));
        Assert.Equal(600, lines.Count(line => line.Contains("DBUG", StringComparison.Ordinal) && line.Contains("fragment", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(0)] // unspecified
    [InlineData(25)] // STAP-B
    [InlineData(26)] // MTAP16
    [InlineData(27)] // MTAP24
    [InlineData(30)]
    public void A_marked_packet_the_library_ignores_leaves_nothing_in_progress(int nalType)
    {
        using RtspMediaReceiver receiver = NewReceiver();
        receiver.Start();
        receiver.Receive(VideoData, Frame(1000, Idr));

        // The library takes nothing from this packet, and on its marker hands over nothing: there is
        // no frame in progress, so the next frame is not "a new timestamp without the marker".
        receiver.Receive(VideoData, Rtp(VideoPayloadType, 4600, marker: true, (byte)nalType, 1, 2, 3));
        receiver.Receive(VideoData, Frame(8200, NonIdr));

        Assert.Equal(2, _video.Count);
        Assert.Equal(0, receiver.AbandonedFrames);
        Assert.DoesNotContain("WARN", _log.ToString(), StringComparison.Ordinal);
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
}
