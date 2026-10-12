using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using static Bullseye.Tests.Unit.Ingest.VideoPayloads;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>
/// What a loss just before an access unit costs. The lost packets may have been whole
/// access units, or the beginning of this one; the first slice says which: it must be the
/// first slice of its picture, or the access unit has lost its beginning.
/// </summary>
public sealed class VideoDepacketizerLossTests
{
    /// <summary>The top bit of the byte after the unit header: this slice begins its picture.</summary>
    private const byte First = 0x80;

    public static TheoryData<VideoCodec, bool> BothCodecsAndBothEndings => new()
    {
        { VideoCodec.H264, true },
        { VideoCodec.H264, false },
        { VideoCodec.H265, true },
        { VideoCodec.H265, false },
    };

    /// <summary>A parameter set, a message and a delimiter: units that may stand before the first slice.</summary>
    private static byte[][] BeforeTheSlices(VideoCodec codec) =>
        codec == VideoCodec.H264
            ? [Nal(codec, 9, 0xF0), Nal(codec, 7, 1, 2), Nal(codec, 8, 3), Nal(codec, 6, 5)]
            : [Nal(codec, 35, 0x50), Nal(codec, 32, 1), Nal(codec, 33, 2), Nal(codec, 34, 3), Nal(codec, 39, 5)];

    [Theory]
    [MemberData(nameof(BothCodecsAndBothEndings))]
    public void A_keyframe_that_lost_its_first_slice_is_not_delivered(VideoCodec codec, bool markers)
    {
        var run = new DepacketizerRun(codec);
        byte[] before = Nal(codec, Slice, First, 1);
        byte[] after = Nal(codec, Slice, First, 9);
        int key = KeySlice(codec);

        run.Push(1000, markers, before);
        run.Lose(); // the first slice of the keyframe
        run.Push(4600, marker: false, Nal(codec, key, 0x20, 2));
        run.Push(4600, markers, Nal(codec, key, 0x10, 3));
        run.Push(8200, markers, after);
        run.Push(11_800, markers, after);

        // Two of three slices are no keyframe. Without markers the frame before the loss goes too:
        // nothing says that it had ended.
        Assert.DoesNotContain(4600u, run.Delivered.Select(unit => unit.Timestamp));
        Assert.Equal(markers ? [1000u, 8200u, 11_800u] : [8200u], run.Delivered.Select(unit => unit.Timestamp));
        Assert.Equal(markers ? 1 : 2, run.Depacketizer.DiscardedAccessUnits);
        Assert.Equal(AccessUnitDiscard.PacketLoss, run.Depacketizer.LastDiscard);
        Assert.Equal(1, run.Depacketizer.IgnoredPackets);
    }

    [Theory]
    [MemberData(nameof(BothCodecsAndBothEndings))]
    public void A_keyframe_whose_first_slice_follows_the_loss_is_delivered(VideoCodec codec, bool markers)
    {
        var run = new DepacketizerRun(codec);
        int key = KeySlice(codec);
        byte[][] keyframe = [Nal(codec, key, First, 1), Nal(codec, key, 0x20, 2), Nal(codec, key, 0x10, 3)];

        run.Push(1000, markers, Nal(codec, Slice, First, 1));
        run.Lose(3); // whole frames
        run.Push(8200, marker: false, keyframe[0]);
        run.Push(8200, marker: false, keyframe[1]);
        run.Push(8200, markers, keyframe[2]);
        run.Push(11_800, markers, Nal(codec, Slice, First, 9));

        Assert.Equal(keyframe, run.Delivered.Single(unit => unit.Timestamp == 8200).Units);
        Assert.Equal(markers ? 0 : 1, run.Depacketizer.DiscardedAccessUnits);
    }

    [Theory]
    [MemberData(nameof(BothCodecsAndBothEndings))]
    public void Units_that_are_no_slices_may_stand_before_the_first_slice_after_a_loss(VideoCodec codec, bool markers)
    {
        var whole = new DepacketizerRun(codec);
        var beheaded = new DepacketizerRun(codec);
        byte[][] others = BeforeTheSlices(codec);
        int key = KeySlice(codec);

        foreach ((DepacketizerRun run, byte firstByte) in new[] { (whole, First), (beheaded, (byte)0x20) })
        {
            run.Push(1000, markers, Nal(codec, Slice, First, 1));
            run.Lose();
            foreach (byte[] other in others)
            {
                run.Push(4600, marker: false, other);
            }

            run.Push(4600, marker: false, Nal(codec, key, firstByte, 2));
            run.Push(4600, markers, Nal(codec, key, 0x10, 3));
            run.Push(8200, markers, Nal(codec, Slice, First, 9));
            run.Push(11_800, markers, Nal(codec, Slice, First, 9));
        }

        Assert.Equal(
            [.. others, Nal(codec, key, First, 2), Nal(codec, key, 0x10, 3)],
            whole.Delivered.Single(unit => unit.Timestamp == 4600).Units);

        // Parameter sets came, the slice after them is not the first of its picture: the first one was lost.
        Assert.DoesNotContain(4600u, beheaded.Delivered.Select(unit => unit.Timestamp));
        Assert.Contains(8200u, beheaded.Delivered.Select(unit => unit.Timestamp));
        Assert.Equal(AccessUnitDiscard.PacketLoss, beheaded.Depacketizer.LastDiscard);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void An_aggregation_packet_after_a_loss_is_judged_by_its_first_slice(VideoCodec codec)
    {
        var whole = new DepacketizerRun(codec);
        var beheaded = new DepacketizerRun(codec);
        byte[][] others = BeforeTheSlices(codec);
        int key = KeySlice(codec);

        foreach ((DepacketizerRun run, byte firstByte) in new[] { (whole, First), (beheaded, (byte)0x20) })
        {
            run.Push(1000, marker: true, Nal(codec, Slice, First, 1));
            run.Lose();
            run.Push(4600, marker: true, Aggregate(codec, [.. others, Nal(codec, key, firstByte, 2), Nal(codec, key, 0x10, 3)]));
        }

        Assert.Equal(2, whole.Delivered.Count);
        Assert.Single(beheaded.Delivered);
        Assert.Equal(0, beheaded.Depacketizer.HeldBytes);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_fragmented_slice_after_a_loss_is_judged_as_soon_as_its_first_byte_is_there(VideoCodec codec)
    {
        var whole = new DepacketizerRun(codec);
        var beheaded = new DepacketizerRun(codec);
        var wholeLate = new DepacketizerRun(codec);
        var beheadedLate = new DepacketizerRun(codec);
        int key = KeySlice(codec);

        foreach ((DepacketizerRun run, byte firstByte, bool emptyStart) in new[]
        {
            (whole, First, false), (beheaded, (byte)0x20, false), (wholeLate, First, true), (beheadedLate, (byte)0x20, true),
        })
        {
            run.Push(1000, marker: true, Nal(codec, Slice, First, 1));
            run.Lose();

            // The start fragment brings the slice's first byte, or nothing but the unit's header.
            run.Push(4600, marker: false, emptyStart ? Fragment(codec, StartBit, key) : Fragment(codec, StartBit, key, firstByte));
            run.Push(4600, marker: false, emptyStart ? Fragment(codec, 0, key, firstByte, 2) : Fragment(codec, 0, key, 2));
            Assert.Equal(firstByte == First ? Nal(codec, key).Length + 2 : 0, run.Depacketizer.HeldBytes);
            run.Push(4600, marker: true, Fragment(codec, EndBit, key, 3));
        }

        Assert.All([whole, wholeLate], run => Assert.Equal([Nal(codec, key, First, 2, 3)], run.Delivered[1].Units));
        Assert.All([beheaded, beheadedLate], run =>
        {
            Assert.Single(run.Delivered);
            Assert.Equal(1, run.Depacketizer.DiscardedAccessUnits);
            Assert.Equal(AccessUnitDiscard.PacketLoss, run.Depacketizer.LastDiscard);
        });
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_slice_too_short_to_say_where_it_begins_is_not_taken_for_a_first_slice(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec);

        run.Push(1000, marker: true, Nal(codec, Slice, First, 1));
        run.Lose();
        run.Push(4600, marker: true, Nal(codec, KeySlice(codec)));
        run.Push(8200, marker: true, Nal(codec, KeySlice(codec)));

        // Only the one after the loss is held to it.
        Assert.Equal([1000u, 8200u], run.Delivered.Select(unit => unit.Timestamp));
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void Without_a_loss_before_it_an_access_unit_is_not_asked_for_its_first_slice(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec);

        run.Push(1000, marker: true, Nal(codec, Slice, First, 1));
        run.Push(4600, marker: false, Nal(codec, Slice, 0x20, 2));
        run.Push(8200, marker: true, Nal(codec, Slice, 0x20, 3));

        // The bit is read to tell a lost beginning from lost whole frames, not to check the camera:
        // after the first access unit of the session, one that follows in order is taken as it comes.
        Assert.Equal(3, run.Delivered.Count);
        Assert.Equal(0, run.Depacketizer.DiscardedAccessUnits);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void An_h264_data_partition_without_the_partition_that_begins_the_slice_is_no_first_slice(int type)
    {
        var run = new DepacketizerRun(VideoCodec.H264);

        run.Push(1000, marker: true, Nal(VideoCodec.H264, Slice, First, 1));
        run.Lose();
        run.Push(4600, marker: true, Nal(VideoCodec.H264, type, First, 2));

        // Partitions B and C begin with the number of their slice, not with where it starts.
        Assert.Single(run.Delivered);
        Assert.Equal(AccessUnitDiscard.PacketLoss, run.Depacketizer.LastDiscard);
    }

    [Fact]
    public void With_decoding_order_numbers_the_first_slice_is_read_behind_the_number()
    {
        var whole = new DepacketizerRun(VideoCodec.H265, decodingOrderNumbers: true);
        var beheaded = new DepacketizerRun(VideoCodec.H265, decodingOrderNumbers: true);

        foreach ((DepacketizerRun run, byte firstByte) in new[] { (whole, First), (beheaded, (byte)0x20) })
        {
            // Header, two bytes of order number (the first with its top bit set, to be told apart), data.
            run.Push(1000, marker: true, [0x02, 0x01, 0x00, 0x00, First, 1]);
            run.Lose();
            run.Push(4600, marker: true, [0x26, 0x01, (byte)(firstByte ^ First), 0x07, firstByte, 2]);
        }

        Assert.Equal([0x26, 0x01, First, 2], whole.Delivered[1].Units[0]);
        Assert.Single(beheaded.Delivered);
    }

    [Theory]
    [MemberData(nameof(BothCodecsAndBothEndings))]
    public void A_camera_that_renumbers_in_the_middle_of_a_frame_gets_none_of_that_frame_delivered(VideoCodec codec, bool markers)
    {
        var run = new DepacketizerRun(codec) { Sequence = 5000 };
        run.Push(1000, markers, Nal(codec, Slice, First, 1));

        // Twenty slices under numbers that look late. Fifteen are dropped as late; the sixteenth is
        // followed, but it is the sixteenth slice of its frame. Each says it begins a picture, so
        // that nothing but the renumbering can be held against them.
        run.Sequence = 100;
        for (int i = 0; i < 20; i++)
        {
            run.Push(4600, markers && i == 19, Nal(codec, Slice, First, (byte)i));
        }

        run.Push(8200, markers, Nal(codec, Slice, First, 8));
        run.Push(11_800, markers, Nal(codec, Slice, First, 9));

        Assert.DoesNotContain(4600u, run.Delivered.Select(unit => unit.Timestamp));
        Assert.Contains(8200u, run.Delivered.Select(unit => unit.Timestamp));
        Assert.Equal(15, run.Depacketizer.LatePackets);
        Assert.Equal(1, run.Depacketizer.SequenceGaps);
        Assert.Equal(5, run.Depacketizer.IgnoredPackets);
        Assert.Equal(AccessUnitDiscard.PacketLoss, run.Depacketizer.LastDiscard);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_packet_that_comes_seventeen_times_is_one_access_unit(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec);
        byte[] unit = Nal(codec, KeySlice(codec), First, 1);

        for (int i = 0; i < 17; i++)
        {
            run.PushAs(7, 1000, marker: true, unit);
        }

        // The sixteenth copy is taken for a new numbering, and what it opens is not trusted.
        Assert.Single(run.Delivered);
        Assert.Equal(1, run.Depacketizer.CompletedAccessUnits);

        for (int i = 0; i < 40; i++)
        {
            run.PushAs(7, 1000, marker: true, unit);
        }

        Assert.Single(run.Delivered);

        run.PushAs(8, 4600, marker: true, unit);
        Assert.Equal([1000u, 4600u], run.Delivered.Select(delivered => delivered.Timestamp));
    }

    [Theory]
    [MemberData(nameof(BothCodecsAndBothEndings))]
    public void A_session_that_begins_in_the_middle_of_a_frame_does_not_get_that_frame_delivered(VideoCodec codec, bool markers)
    {
        var run = new DepacketizerRun(codec);
        int key = KeySlice(codec);

        // The camera was already sending: the first packets here are the end of a keyframe.
        run.Push(1000, marker: false, Nal(codec, key, 0x20, 2));
        run.Push(1000, markers, Nal(codec, key, 0x10, 3));
        run.Push(4600, markers, Nal(codec, Slice, First, 4));
        run.Push(8200, markers, Nal(codec, Slice, 0x20, 5));
        run.Push(11_800, markers, Nal(codec, Slice, First, 6));

        // Only the first access unit is asked: the one after it began in order.
        Assert.Equal(markers ? [4600u, 8200u, 11_800u] : [4600u, 8200u], run.Delivered.Select(unit => unit.Timestamp));
        Assert.Equal(1, run.Depacketizer.DiscardedAccessUnits);
        Assert.Equal(AccessUnitDiscard.StartedInTheMiddle, run.Depacketizer.LastDiscard);
        Assert.Equal(1, run.Depacketizer.IgnoredPackets);
        Assert.Equal(0, run.Depacketizer.SequenceGaps);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void The_first_frame_of_a_session_may_begin_with_units_that_are_no_slices(VideoCodec codec)
    {
        var whole = new DepacketizerRun(codec);
        var beheaded = new DepacketizerRun(codec);
        byte[][] others = BeforeTheSlices(codec);
        int key = KeySlice(codec);

        foreach ((DepacketizerRun run, byte firstByte) in new[] { (whole, First), (beheaded, (byte)0x20) })
        {
            // Padding before anything else does not use up the question.
            run.Push(500, marker: true);
            foreach (byte[] other in others)
            {
                run.Push(1000, marker: false, other);
            }

            run.Push(1000, marker: true, Nal(codec, key, firstByte, 2));
        }

        Assert.Equal([.. others, Nal(codec, key, First, 2)], Assert.Single(whole.Delivered).Units);
        Assert.Empty(beheaded.Delivered);
        Assert.Equal(AccessUnitDiscard.StartedInTheMiddle, beheaded.Depacketizer.LastDiscard);
    }
}
