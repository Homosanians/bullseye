using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using static Bullseye.Tests.Unit.Ingest.VideoPayloads;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>
/// What both video depacketizers promise, whatever the codec: access units come out whole
/// or not at all, and the bytes held never pass the cap. Every bound is read from the
/// depacketizer's own state after each packet.
/// </summary>
public sealed class VideoDepacketizerTests
{
    private const int Cap = 4000;

    public static TheoryData<VideoCodec, int> EachLostPacket
    {
        get
        {
            var data = new TheoryData<VideoCodec, int>();
            foreach (VideoCodec codec in new[] { VideoCodec.H264, VideoCodec.H265 })
            {
                for (int lost = 0; lost < 4; lost++)
                {
                    data.Add(codec, lost);
                }
            }

            return data;
        }
    }

    /// <summary>One unit cut into fragments of <paramref name="piece"/> bytes; the last one ends it.</summary>
    private static List<byte[]> Fragments(VideoCodec codec, int type, byte[] data, int piece)
    {
        var packets = new List<byte[]>();
        for (int at = 0; at < data.Length; at += piece)
        {
            byte bits = at == 0 ? StartBit : at + piece >= data.Length ? EndBit : (byte)0;
            packets.Add(Fragment(codec, bits, type, data[at..Math.Min(data.Length, at + piece)]));
        }

        return packets;
    }

    /// <summary>
    /// Three access units of four fragments each, the marker on every fourth packet. Each is the
    /// first slice of its picture, as a frame of one slice is, so that it stands after a loss.
    /// </summary>
    private static List<(uint Timestamp, bool Marker, byte[] Payload)> ThreeFragmentedUnits(VideoCodec codec)
    {
        var packets = new List<(uint, bool, byte[])>();
        for (int unit = 0; unit < 3; unit++)
        {
            List<byte[]> pieces = Fragments(codec, Slice, FirstSlice(400, unit), 100);
            for (int i = 0; i < pieces.Count; i++)
            {
                packets.Add(((uint)(1000 + (unit * 3600)), i == pieces.Count - 1, pieces[i]));
            }
        }

        return packets;
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_unit_in_one_packet_with_the_marker_is_one_access_unit(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec);
        byte[] unit = Nal(codec, KeySlice(codec), 0x81, 2, 3);

        run.Push(1000, marker: true, unit);

        (uint timestamp, byte[][] units) = Assert.Single(run.Delivered);
        Assert.Equal(1000u, timestamp);
        Assert.Equal([unit], units);
        Assert.Equal(0, run.Depacketizer.HeldBytes);
        Assert.Equal(1, run.Depacketizer.CompletedAccessUnits);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void An_aggregation_packet_gives_each_of_its_units(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec);
        byte[] first = Nal(codec, Slice, 0x81);
        byte[] second = Nal(codec, Slice, 2, 3);
        byte[] third = Nal(codec, KeySlice(codec), 4, 5, 6);

        run.Push(1000, marker: true, Aggregate(codec, first, second, third));

        Assert.Equal([first, second, third], Assert.Single(run.Delivered).Units);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_fragmented_unit_is_put_together_under_its_own_header(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec);

        run.Push(1000, marker: false, Fragment(codec, StartBit, KeySlice(codec), 0x81, 2));
        run.Push(1000, marker: false, Fragment(codec, 0, KeySlice(codec), 3, 4));
        run.Push(1000, marker: false, Fragment(codec, 0, KeySlice(codec)));
        run.Push(1000, marker: true, Fragment(codec, EndBit, KeySlice(codec), 5, 6));

        Assert.Equal([Nal(codec, KeySlice(codec), 0x81, 2, 3, 4, 5, 6)], Assert.Single(run.Delivered).Units);
        Assert.Equal(0, run.Depacketizer.HeldBytes);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void Units_of_every_packet_kind_are_one_access_unit_in_the_order_they_came(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec);
        byte[] alone = Nal(codec, Slice, 0x89);
        byte[] packedOne = Nal(codec, Slice, 8);
        byte[] packedTwo = Nal(codec, Slice, 7, 7);

        run.Push(1000, marker: false, alone);
        run.Push(1000, marker: false, Aggregate(codec, packedOne, packedTwo));
        run.Push(1000, marker: false, Fragment(codec, StartBit, KeySlice(codec), 0x81));
        run.Push(1000, marker: false, Fragment(codec, EndBit, KeySlice(codec), 2));
        Assert.Empty(run.Delivered);
        run.Push(1000, marker: true, alone);

        Assert.Equal([alone, packedOne, packedTwo, Nal(codec, KeySlice(codec), 0x81, 2), alone], Assert.Single(run.Delivered).Units);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_new_timestamp_completes_the_unit_when_the_marker_never_came(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec);

        run.Push(1000, marker: false, Nal(codec, Slice, 0x81));
        run.Push(1000, marker: false, Nal(codec, Slice, 2));
        Assert.Empty(run.Delivered);
        run.Push(4600, marker: false, Nal(codec, Slice, 3));
        run.Push(8200, marker: false, Nal(codec, Slice, 4));

        // Each is handed over with its own timestamp, not that of the packet that showed it was over.
        Assert.Equal([1000u, 4600u], run.Delivered.Select(unit => unit.Timestamp));
        Assert.Equal([Nal(codec, Slice, 0x81), Nal(codec, Slice, 2)], run.Delivered[0].Units);
        Assert.Equal([Nal(codec, Slice, 3)], run.Delivered[1].Units);
        Assert.Equal(0, run.Depacketizer.DiscardedAccessUnits);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void The_marker_completes_the_unit_even_when_the_next_one_has_the_same_timestamp(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec);

        run.Push(1000, marker: true, Nal(codec, Slice, 0x81));
        run.Push(1000, marker: true, Nal(codec, Slice, 2));

        Assert.Equal(2, run.Delivered.Count);
        Assert.Equal([Nal(codec, Slice, 2)], run.Delivered[1].Units);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_fragmented_unit_cut_off_by_a_new_timestamp_is_not_delivered(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec);

        run.Push(1000, marker: false, Nal(codec, Slice, 0x81));
        run.Push(1000, marker: false, Fragment(codec, StartBit, Slice, 2));
        run.Push(4600, marker: true, Nal(codec, Slice, 3));

        // The first access unit has a unit that never ended: it cannot be whole.
        Assert.Equal([Nal(codec, Slice, 3)], Assert.Single(run.Delivered).Units);
        Assert.Equal(1, run.Depacketizer.DiscardedAccessUnits);
        Assert.Equal(AccessUnitDiscard.UnfinishedFragment, run.Depacketizer.LastDiscard);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_marker_or_a_whole_unit_inside_a_fragmented_unit_costs_the_access_unit(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec);

        run.Push(1000, marker: false, Fragment(codec, StartBit, Slice, 0x81));
        run.Push(1000, marker: true, Fragment(codec, 0, Slice, 2));
        run.Push(4600, marker: false, Fragment(codec, StartBit, Slice, 3));
        run.Push(4600, marker: false, Nal(codec, Slice, 4));
        run.Push(4600, marker: true, Fragment(codec, EndBit, Slice, 5));
        run.Push(8200, marker: true, Nal(codec, Slice, 6));

        Assert.Equal([Nal(codec, Slice, 6)], Assert.Single(run.Delivered).Units);
        Assert.Equal(2, run.Depacketizer.DiscardedAccessUnits);
        Assert.Equal(0, run.Depacketizer.HeldBytes);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_fragment_of_another_type_than_the_open_unit_is_not_appended_to_it(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec);

        run.Push(1000, marker: false, Fragment(codec, StartBit, Slice, 0x81));
        run.Push(1000, marker: false, Fragment(codec, 0, KeySlice(codec), 2));
        run.Push(1000, marker: true, Fragment(codec, EndBit, Slice, 3));

        Assert.Empty(run.Delivered);
        Assert.Equal(1, run.Depacketizer.OrphanFragments);
        Assert.Equal(1, run.Depacketizer.DiscardedAccessUnits);
        Assert.Equal(1, run.Depacketizer.IgnoredPackets);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void Middle_and_end_fragments_with_no_start_are_never_held(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec);
        byte[] filler = new byte[900];
        byte[] key = Nal(codec, KeySlice(codec), 0x81);
        run.Push(1000, marker: true, key);

        for (uint i = 1; i <= 300; i++)
        {
            // A middle at the timestamp of a unit that then completes around it, and an end with the marker.
            run.Push(1000 + (i * 7200), marker: false, Fragment(codec, 0, Slice, filler));
            run.Push(1000 + (i * 7200), marker: true, Nal(codec, Slice, (byte)i));
            run.Push(4600 + (i * 7200), marker: true, Fragment(codec, EndBit, Slice, filler));
        }

        // The unit that came with an orphan in it is not whole, so it is not delivered either.
        Assert.Single(run.Delivered);
        Assert.Equal(key.Length, run.MostHeld);
        Assert.Equal(600, run.Depacketizer.OrphanFragments);
        Assert.Equal(600, run.Depacketizer.DiscardedAccessUnits);
        Assert.Equal(300, run.Depacketizer.IgnoredPackets);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void Orphan_fragments_of_one_timestamp_are_one_access_unit_thrown_away_however_many_carry_a_marker(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec);
        run.Push(1000, marker: true, Nal(codec, Slice, 0x81));

        // Each marker ends "an access unit" and the next packet begins another, but the timestamp
        // says they are all pieces of one frame.
        for (int i = 0; i < 50; i++)
        {
            run.Push(4600, marker: true, Fragment(codec, EndBit, Slice, 1));
        }

        Assert.Equal(50, run.Depacketizer.OrphanFragments);
        Assert.Equal(1, run.Depacketizer.DiscardedAccessUnits);

        for (int i = 0; i < 50; i++)
        {
            run.Push(8200, marker: i % 2 == 0, Fragment(codec, 0, Slice, 1));
        }

        Assert.Equal(76, run.Depacketizer.OrphanFragments);
        Assert.Equal(2, run.Depacketizer.DiscardedAccessUnits);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void An_access_unit_handed_over_between_two_thrown_away_keeps_them_apart_even_at_one_timestamp(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec);

        run.Push(1000, marker: true, Fragment(codec, EndBit, Slice, 1));
        run.Push(1000, marker: true, Nal(codec, Slice, 2));
        run.Push(1000, marker: true, Fragment(codec, EndBit, Slice, 3));

        Assert.Single(run.Delivered);
        Assert.Equal(2, run.Depacketizer.DiscardedAccessUnits);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_start_that_is_never_followed_by_an_end_is_cut_at_the_cap(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec, Cap);
        byte[] filler = new byte[900];

        run.Push(1000, marker: false, Fragment(codec, StartBit, Slice, [0x80, .. new byte[899]]));
        for (int i = 0; i < 2000; i++)
        {
            run.Push(1000, marker: false, Fragment(codec, 0, Slice, filler));
        }

        // The start and three more fit; the next one would pass the cap. Nothing after it has a start.
        Assert.InRange(run.MostHeld, 3600, Cap);
        Assert.InRange(run.MostCapacity, 3600, Cap);
        Assert.Equal(0, run.Depacketizer.HeldBytes);
        Assert.Equal(1, run.Depacketizer.OversizedAccessUnits);
        Assert.Equal(1, run.Depacketizer.DiscardedAccessUnits);
        Assert.Equal(AccessUnitDiscard.TooLarge, run.Depacketizer.LastDiscard);
        Assert.Equal(1996, run.Depacketizer.IgnoredPackets);

        // An end at last: there is nothing for it to end, and nothing comes out.
        run.Push(1000, marker: true, Fragment(codec, EndBit, Slice, 1));
        Assert.Empty(run.Delivered);

        run.Push(4600, marker: true, Nal(codec, Slice, 7));
        Assert.Equal([Nal(codec, Slice, 7)], Assert.Single(run.Delivered).Units);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void Whole_units_without_marker_or_new_timestamp_are_cut_at_the_cap(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec, Cap);
        byte[] unit = Nal(codec, Slice, [0x80, .. new byte[899]]);

        for (int i = 0; i < 2000; i++)
        {
            run.Push(1000, marker: false, i % 2 == 0 ? unit : Aggregate(codec, unit));
        }

        Assert.InRange(run.MostHeld, 3600, Cap);
        Assert.InRange(run.MostCapacity, 3600, Cap);
        Assert.Equal(1, run.Depacketizer.OversizedAccessUnits);
        Assert.Empty(run.Delivered);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void Repeated_starts_never_hold_more_than_one_of_them(VideoCodec codec)
    {
        var sameTimestamp = new DepacketizerRun(codec, Cap);
        var newTimestamps = new DepacketizerRun(codec, Cap);
        var marked = new DepacketizerRun(codec, Cap);
        byte[] start = Fragment(codec, StartBit, Slice, [0x80, .. new byte[899]]);

        for (uint i = 0; i < 2000; i++)
        {
            sameTimestamp.Push(1000, marker: false, start);
            newTimestamps.Push(1000 + (i * 3600), marker: false, start);
            marked.Push(1000, marker: true, start);
        }

        // A second start says the first unit never ended: the access unit is given up, not grown.
        Assert.All([sameTimestamp, newTimestamps, marked], run =>
        {
            Assert.InRange(run.MostHeld, 900, 910);
            Assert.InRange(run.MostCapacity, 900, Cap);
            Assert.Empty(run.Delivered);
        });
        // With a marker on each, they are still two thousand pieces of the one access unit their timestamp names.
        Assert.Equal(1, sameTimestamp.Depacketizer.DiscardedAccessUnits);
        Assert.Equal(1999, newTimestamps.Depacketizer.DiscardedAccessUnits);
        Assert.Equal(1, marked.Depacketizer.DiscardedAccessUnits);
        Assert.Equal(0, marked.Depacketizer.HeldBytes);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void An_access_unit_of_exactly_the_cap_passes_and_one_byte_more_does_not(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec, Cap);
        int header = codec == VideoCodec.H264 ? 1 : 2;
        byte[] fits = Nal(codec, Slice, FirstSlice(Cap - header));
        byte[] tooLong = Nal(codec, Slice, Pattern(Cap - header + 1));

        run.Push(1000, marker: true, fits);
        run.Push(4600, marker: true, tooLong);
        run.Push(8200, marker: true, fits);

        Assert.Equal(2, run.Delivered.Count);
        Assert.All(run.Delivered, unit => Assert.Equal([fits], unit.Units));
        Assert.Equal(Cap, run.LargestDelivered);
        Assert.Equal(Cap, run.MostHeld);
        Assert.Equal(1, run.Depacketizer.OversizedAccessUnits);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void An_empty_payload_is_skipped_and_costs_nothing(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec);

        // A packet of nothing but padding: between whole units, and inside a fragmented one.
        run.Push(1000, marker: false, Nal(codec, Slice, 0x81));
        run.Push(1000, marker: false);
        run.Push(1000, marker: false, Fragment(codec, StartBit, Slice, 2));
        run.Push(1000, marker: false);
        run.Push(1000, marker: true, Fragment(codec, EndBit, Slice, 3));

        Assert.Equal([Nal(codec, Slice, 0x81), Nal(codec, Slice, 2, 3)], Assert.Single(run.Delivered).Units);
        Assert.Equal(2, run.Depacketizer.EmptyPackets);
        Assert.Equal(0, run.Depacketizer.MalformedPackets);
        Assert.Equal(0, run.Depacketizer.DiscardedAccessUnits);
        Assert.Equal(0, run.Depacketizer.SequenceGaps);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void An_empty_payload_neither_begins_nor_ends_an_access_unit(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec);

        // Its marker and its timestamp are those of a packet that carries nothing of any frame.
        run.Push(500, marker: true);
        run.Push(1000, marker: false, Nal(codec, Slice, 0x81));
        run.Push(1000, marker: true);
        run.Push(4600, marker: false);
        Assert.Empty(run.Delivered);
        run.Push(1000, marker: true, Nal(codec, Slice, 2));

        Assert.Equal([Nal(codec, Slice, 0x81), Nal(codec, Slice, 2)], Assert.Single(run.Delivered).Units);
        Assert.Equal(3, run.Depacketizer.EmptyPackets);
        Assert.Equal(0, run.Depacketizer.DiscardedAccessUnits);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_loss_seen_at_an_empty_payload_is_still_a_loss(VideoCodec codec)
    {
        var inside = new DepacketizerRun(codec);
        var between = new DepacketizerRun(codec);

        inside.Push(1000, marker: false, Nal(codec, Slice, 0x80, 1));
        inside.Lose();
        inside.Push(1000, marker: false);
        inside.Push(1000, marker: true, Nal(codec, Slice, 3));

        // Between two access units the loss is held against the next one, as without the empty packet.
        between.Push(1000, marker: true, Nal(codec, Slice, 0x80, 1));
        between.Lose();
        between.Push(4600, marker: false);
        between.Push(4600, marker: true, Nal(codec, Slice, 0x20, 3));

        Assert.All([inside, between], run =>
        {
            Assert.Equal(run == inside ? 0 : 1, run.Delivered.Count);
            Assert.Equal(1, run.Depacketizer.SequenceGaps);
            Assert.Equal(1, run.Depacketizer.DiscardedAccessUnits);
            Assert.Equal(AccessUnitDiscard.PacketLoss, run.Depacketizer.LastDiscard);
        });
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void An_aggregation_packet_whose_sizes_do_not_add_up_is_dropped_before_anything_is_copied(VideoCodec codec)
    {
        byte[] good = Nal(codec, Slice, 0x81, 2, 3);
        byte[] whole = Aggregate(codec, good, good);
        byte[] empty = Aggregate(codec);
        byte[] overrun = [.. Aggregate(codec, good), 0x01, 0x2C, .. good]; // the second unit claims 300 bytes
        byte[] hugeFirst = [.. empty, 0xFF, 0xFF, .. good];
        byte[] zero = [.. Aggregate(codec, good), 0, 0, .. good];
        byte[] trailing = [.. whole, 0x00];
        byte[] sizeCut = [.. Aggregate(codec, good), 0x00];

        foreach (byte[] bad in new[] { overrun, hugeFirst, zero, trailing, empty, sizeCut })
        {
            var run = new DepacketizerRun(codec);
            run.Push(1000, marker: false, good);
            int heldBefore = run.Depacketizer.HeldBytes;

            run.Push(1000, marker: false, bad);

            // Not even the units that did fit are taken, and the units collected before go with it.
            Assert.Equal(good.Length, heldBefore);
            Assert.Equal(0, run.Depacketizer.HeldBytes);
            Assert.Equal(good.Length, run.MostHeld);
            Assert.Equal(1, run.Depacketizer.MalformedPackets);
            Assert.Equal(1, run.Depacketizer.DiscardedAccessUnits);

            run.Push(1000, marker: true, good);
            Assert.Empty(run.Delivered);
            run.Push(4600, marker: true, whole);
            Assert.Equal([good, good], Assert.Single(run.Delivered).Units);
        }
    }

    [Theory]
    [MemberData(nameof(EachLostPacket))]
    public void Losing_any_packet_of_a_fragmented_unit_costs_that_access_unit_and_no_other(VideoCodec codec, int lost)
    {
        var run = new DepacketizerRun(codec);
        List<(uint Timestamp, bool Marker, byte[] Payload)> packets = ThreeFragmentedUnits(codec);

        for (int i = 0; i < packets.Count; i++)
        {
            if (i == 4 + lost)
            {
                run.Lose();
                continue;
            }

            run.Push(packets[i].Timestamp, packets[i].Marker, packets[i].Payload);
        }

        Assert.Equal([1000u, 8200u], run.Delivered.Select(unit => unit.Timestamp));
        Assert.Equal([Nal(codec, Slice, FirstSlice(400, 0))], run.Delivered[0].Units);
        Assert.Equal([Nal(codec, Slice, FirstSlice(400, 2))], run.Delivered[1].Units);
        Assert.Equal(1, run.Depacketizer.DiscardedAccessUnits);
        Assert.Equal(1, run.Depacketizer.SequenceGaps);
        Assert.Equal(0, run.Depacketizer.HeldBytes);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void Losing_a_whole_unit_from_the_middle_of_an_access_unit_costs_that_access_unit(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec);

        run.Push(1000, marker: false, Nal(codec, Slice, 0x81));
        run.Lose();
        run.Push(1000, marker: true, Nal(codec, Slice, 3));
        run.Push(4600, marker: true, Nal(codec, Slice, 4));

        Assert.Equal([Nal(codec, Slice, 4)], Assert.Single(run.Delivered).Units);
        Assert.Equal(AccessUnitDiscard.PacketLoss, run.Depacketizer.LastDiscard);
    }

    [Theory]
    [MemberData(nameof(EachLostPacket))]
    public void Two_packets_that_changed_places_cost_one_access_unit_like_a_loss(VideoCodec codec, int swapped)
    {
        var run = new DepacketizerRun(codec);
        List<(uint Timestamp, bool Marker, byte[] Payload)> packets = ThreeFragmentedUnits(codec);
        int[] order = [.. Enumerable.Range(0, packets.Count)];

        // The last case swaps the end of the second unit with the start of the third.
        (order[4 + swapped], order[5 + swapped]) = (order[5 + swapped], order[4 + swapped]);
        foreach (int i in order)
        {
            run.PushAs((ushort)i, packets[i].Timestamp, packets[i].Marker, packets[i].Payload);
        }

        Assert.Equal([1000u, 8200u], run.Delivered.Select(unit => unit.Timestamp));
        Assert.Equal([Nal(codec, Slice, FirstSlice(400, 2))], run.Delivered[1].Units);
        Assert.Equal(1, run.Depacketizer.DiscardedAccessUnits);
        Assert.Equal(1, run.Depacketizer.LatePackets);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_packet_that_comes_twice_is_dropped_the_second_time_and_costs_nothing(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec);

        run.PushAs(7, 1000, marker: false, Fragment(codec, StartBit, Slice, 0x81));
        run.PushAs(8, 1000, marker: false, Fragment(codec, 0, Slice, 2));
        run.PushAs(8, 1000, marker: false, Fragment(codec, 0, Slice, 2));
        run.PushAs(9, 1000, marker: true, Fragment(codec, EndBit, Slice, 3));

        Assert.Equal([Nal(codec, Slice, 0x81, 2, 3)], Assert.Single(run.Delivered).Units);
        Assert.Equal(1, run.Depacketizer.LatePackets);
        Assert.Equal(0, run.Depacketizer.DiscardedAccessUnits);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void Sequence_numbers_that_wrap_at_65535_are_no_gap(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec) { Sequence = 65533 };

        foreach ((uint timestamp, int seed) in new[] { (1000u, 0), (4600u, 1) })
        {
            List<byte[]> pieces = Fragments(codec, Slice, FirstSlice(600, seed), 100);
            for (int i = 0; i < pieces.Count; i++)
            {
                run.Push(timestamp, i == pieces.Count - 1, pieces[i]);
            }
        }

        Assert.Equal(9, run.Sequence);
        Assert.Equal(2, run.Delivered.Count);
        Assert.Equal([Nal(codec, Slice, FirstSlice(600, 0))], run.Delivered[0].Units);
        Assert.Equal([Nal(codec, Slice, FirstSlice(600, 1))], run.Delivered[1].Units);
        Assert.Equal(0, run.Depacketizer.SequenceGaps);
        Assert.Equal(0, run.Depacketizer.LatePackets);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_loss_across_the_wrap_is_still_a_loss(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec) { Sequence = 65534 };

        run.Push(1000, marker: false, Fragment(codec, StartBit, Slice, 0x81)); // 65534
        run.Lose(2); // 65535 and 0
        run.Push(1000, marker: true, Fragment(codec, EndBit, Slice, 3)); // 1
        run.Push(4600, marker: true, Nal(codec, Slice, 4));

        Assert.Equal([Nal(codec, Slice, 4)], Assert.Single(run.Delivered).Units);
        Assert.Equal(1, run.Depacketizer.SequenceGaps);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_camera_that_starts_its_numbering_over_is_followed_again_after_a_few_packets(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec) { Sequence = 5000 };
        run.Push(1000, marker: true, Nal(codec, Slice, 0x81));

        // Lower numbers look like packets that came late. A long run of them is a new numbering.
        run.Sequence = 100;
        for (uint i = 1; i <= 40; i++)
        {
            run.Push(1000 + (i * 3600), marker: true, Nal(codec, Slice, 0x80, (byte)i));
        }

        // Fifteen are dropped as late. The sixteenth is followed, but not delivered: nothing says
        // that it begins its frame. From the one after it on, every frame arrives.
        Assert.Equal(15, run.Depacketizer.LatePackets);
        Assert.Equal(1, run.Depacketizer.IgnoredPackets);
        Assert.Equal(1 + 24, run.Delivered.Count);
        Assert.Equal([Nal(codec, Slice, 0x80, 17)], run.Delivered[1].Units);
        Assert.Equal([Nal(codec, Slice, 0x80, 40)], run.Delivered[^1].Units);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_loss_between_access_units_does_not_cost_the_one_that_follows(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec);

        run.Push(1000, marker: true, Nal(codec, Slice, 0x81));
        run.Lose(3);
        run.Push(8200, marker: true, Nal(codec, KeySlice(codec), 0x80, 2));

        // What was lost may have been whole frames. A keyframe that follows them and has its first slice
        // is too precious to drop on a guess.
        Assert.Equal(2, run.Delivered.Count);
        Assert.Equal(1, run.Depacketizer.SequenceGaps);
        Assert.Equal(0, run.Depacketizer.DiscardedAccessUnits);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_six_megabyte_keyframe_in_fragments_arrives_byte_for_byte_under_an_eight_megabyte_cap(VideoCodec codec)
    {
        const int EightMegabytes = 8 * 1024 * 1024;
        var run = new DepacketizerRun(codec, EightMegabytes);
        byte[] picture = FirstSlice(6 * 1024 * 1024);
        byte[] parameters = Nal(codec, codec == VideoCodec.H264 ? 7 : 33, 1, 2, 3);
        List<byte[]> pieces = Fragments(codec, KeySlice(codec), picture, 1400);

        run.Push(90_000, marker: false, parameters);
        for (int i = 0; i < pieces.Count; i++)
        {
            run.Push(90_000, i == pieces.Count - 1, pieces[i]);
        }

        (uint timestamp, byte[][] units) = Assert.Single(run.Delivered);
        Assert.Equal(90_000u, timestamp);
        Assert.Equal(2, units.Length);
        Assert.Equal(parameters, units[0]);
        Assert.True(units[1].AsSpan().SequenceEqual(Nal(codec, KeySlice(codec), picture)));
        Assert.InRange(run.MostHeld, picture.Length, EightMegabytes);
        Assert.InRange(run.MostCapacity, picture.Length, EightMegabytes);
        Assert.Equal(0, run.Depacketizer.DiscardedAccessUnits);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_six_megabyte_keyframe_is_thrown_away_cleanly_under_a_four_megabyte_cap(VideoCodec codec)
    {
        const int FourMegabytes = 4 * 1024 * 1024;
        var run = new DepacketizerRun(codec, FourMegabytes);
        List<byte[]> pieces = Fragments(codec, KeySlice(codec), FirstSlice(6 * 1024 * 1024), 1400);

        for (int i = 0; i < pieces.Count; i++)
        {
            run.Push(90_000, i == pieces.Count - 1, pieces[i]);
        }

        Assert.Empty(run.Delivered);
        Assert.InRange(run.MostHeld, FourMegabytes - 1500, FourMegabytes);
        Assert.InRange(run.MostCapacity, FourMegabytes - 1500, FourMegabytes);
        Assert.Equal(0, run.Depacketizer.HeldBytes);
        Assert.Equal(1, run.Depacketizer.OversizedAccessUnits);
        Assert.Equal(1, run.Depacketizer.DiscardedAccessUnits);

        // The next frame is whole again, with nothing of the discarded one in it.
        byte[] next = Pattern(5000, 77);
        List<byte[]> nextPieces = Fragments(codec, Slice, next, 1400);
        for (int i = 0; i < nextPieces.Count; i++)
        {
            run.Push(93_600, i == nextPieces.Count - 1, nextPieces[i]);
        }

        Assert.Equal([Nal(codec, Slice, next)], Assert.Single(run.Delivered).Units);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void Nothing_of_an_earlier_unit_shows_in_a_later_one_although_the_buffer_is_used_again(VideoCodec codec)
    {
        var run = new DepacketizerRun(codec);
        byte[] loud = [.. Enumerable.Repeat((byte)0xEE, 3000)];

        // Delivered, discarded for size, and discarded for a malformed packet: each leaves 0xEE in the buffer.
        run.Push(1000, marker: true, Nal(codec, Slice, loud));
        run.Push(4600, marker: false, Nal(codec, Slice, loud));
        run.Push(4600, marker: true, Nal(codec, Slice, loud));
        run.Push(8200, marker: false, Nal(codec, Slice, loud));
        run.Push(8200, marker: true, [.. Aggregate(codec, Nal(codec, Slice, 0x81)), 0x0B, 0xB8]);

        run.Push(11_800, marker: false, Nal(codec, Slice, 0x81, 2, 3));
        run.Push(11_800, marker: false, Aggregate(codec, Nal(codec, Slice, 4), Nal(codec, Slice, 5, 6)));
        run.Push(11_800, marker: false, Fragment(codec, StartBit, Slice, 7));
        run.Push(11_800, marker: true, Fragment(codec, EndBit, Slice, 8, 9));

        Assert.Equal(2, run.Delivered.Count);
        Assert.Equal(
            [Nal(codec, Slice, 0x81, 2, 3), Nal(codec, Slice, 4), Nal(codec, Slice, 5, 6), Nal(codec, Slice, 7, 8, 9)],
            run.Delivered[1].Units);
        Assert.DoesNotContain((byte)0xEE, run.Delivered[1].Units.SelectMany(unit => unit));
        Assert.Equal(2, run.Depacketizer.DiscardedAccessUnits);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_receiver_of_units_that_throws_does_not_leave_the_unit_held(VideoCodec codec)
    {
        int calls = 0;
        VideoDepacketizer depacketizer = VideoDepacketizer.Create(codec, false, Cap, (_, _) =>
        {
            if (++calls == 1)
            {
                throw new InvalidOperationException("the consumer failed");
            }
        });

        Assert.Throws<InvalidOperationException>(() => depacketizer.Push(1, 1000, true, Nal(codec, Slice, 0x81, 2, 3)));
        Assert.Equal(0, depacketizer.HeldBytes);

        depacketizer.Push(2, 4600, true, Nal(codec, Slice, 4));
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData(VideoCodec.H264, false)]
    [InlineData(VideoCodec.H264, true)]
    [InlineData(VideoCodec.H265, false)]
    [InlineData(VideoCodec.H265, true)]
    public void A_receiver_that_throws_when_a_new_timestamp_hands_over_costs_the_access_unit_that_packet_began(VideoCodec codec, bool markerOnIt)
    {
        int calls = 0;
        var delivered = new List<(uint Timestamp, int Units)>();
        VideoDepacketizer depacketizer = VideoDepacketizer.Create(codec, false, Cap, (units, timestamp) =>
        {
            if (++calls == 1)
            {
                throw new InvalidOperationException("the consumer failed");
            }

            delivered.Add((timestamp, units.Count));
        });

        // The packet that shows the first access unit is over is the first of the next one. The
        // receiver throws before it is taken, so the access unit it began has lost its beginning.
        depacketizer.Push(1, 1000, false, Nal(codec, Slice, 0x81));
        Assert.Throws<InvalidOperationException>(() => depacketizer.Push(2, 4600, markerOnIt, Nal(codec, Slice, 2)));
        Assert.Equal(1, depacketizer.IgnoredPackets);
        Assert.Equal(1, depacketizer.DiscardedAccessUnits);
        Assert.Equal(AccessUnitDiscard.ReceiverFailed, depacketizer.LastDiscard);

        ushort next = 3;
        if (!markerOnIt)
        {
            depacketizer.Push(next++, 4600, true, Nal(codec, Slice, 3));
        }

        depacketizer.Push(next, 8200, true, Nal(codec, Slice, 4));

        Assert.Equal([(8200u, 1)], delivered);
        Assert.Equal(markerOnIt ? 1 : 2, depacketizer.IgnoredPackets);
        Assert.Equal(1, depacketizer.DiscardedAccessUnits);
        Assert.Equal(0, depacketizer.HeldBytes);
    }

    [Fact]
    public void The_cap_must_be_positive_and_the_receiver_of_units_given()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => VideoDepacketizer.Create(VideoCodec.H264, false, 0, (_, _) => { }));
        Assert.Throws<ArgumentOutOfRangeException>(() => VideoDepacketizer.Create(VideoCodec.H265, false, -5, (_, _) => { }));
        Assert.Throws<ArgumentNullException>(() => VideoDepacketizer.Create(VideoCodec.H264, false, 100, null!));
    }

    [Theory]
    [InlineData(VideoCodec.H264, false)]
    [InlineData(VideoCodec.H265, false)]
    [InlineData(VideoCodec.H265, true)]
    public void Three_hundred_thousand_made_up_payloads_never_throw_and_never_pass_the_cap(VideoCodec codec, bool decodingOrderNumbers)
    {
        const int FuzzCap = 600;
        var run = new DepacketizerRun(codec, FuzzCap, decodingOrderNumbers) { MeasureOnly = true };
        var random = new Random(20261012);
        byte[] buffer = new byte[400];
        ushort sequence = 0;
        uint timestamp = 0;
        VideoDepacketizer depacketizer = run.Depacketizer;

        for (int i = 0; i < 300_000; i++)
        {
            Span<byte> payload = buffer.AsSpan(0, random.Next(0, random.Next(4) == 0 ? 400 : 40));
            random.NextBytes(payload);
            Shape(codec, payload, random);

            // Mostly in order and within one timestamp, as a stream is; sometimes neither.
            sequence = random.Next(50) == 0 ? (ushort)random.Next(65536) : (ushort)(sequence + 1);
            if (random.Next(8) == 0)
            {
                timestamp += (uint)random.Next(1, 9000);
            }

            run.PushAs(sequence, timestamp, random.Next(10) == 0, payload);

            if (depacketizer.HeldBytes > FuzzCap || depacketizer.BufferCapacity > FuzzCap)
            {
                Assert.Fail($"packet {i}: {depacketizer.HeldBytes} bytes held in a buffer of {depacketizer.BufferCapacity}");
            }
        }

        Assert.InRange(run.LargestDelivered, 1, FuzzCap);
        Assert.InRange(run.MostHeld, FuzzCap / 2, FuzzCap);

        // The made-up packets did reach every path, not only the first check.
        Assert.True(depacketizer.CompletedAccessUnits > 1000, $"completed {depacketizer.CompletedAccessUnits}");
        Assert.True(depacketizer.OversizedAccessUnits > 10, $"oversized {depacketizer.OversizedAccessUnits}");
        Assert.True(depacketizer.MalformedPackets > 1000, $"malformed {depacketizer.MalformedPackets}");
        Assert.True(depacketizer.UnsupportedPackets > 1000, $"unsupported {depacketizer.UnsupportedPackets}");
        Assert.True(depacketizer.OrphanFragments > 1000, $"orphans {depacketizer.OrphanFragments}");
        Assert.True(depacketizer.SequenceGaps > 1000, $"gaps {depacketizer.SequenceGaps}");
        Assert.True(depacketizer.LatePackets > 100, $"late {depacketizer.LatePackets}");
    }

    /// <summary>Makes most random payloads look like a packet of some kind, so they get past the first byte.</summary>
    private static void Shape(VideoCodec codec, Span<byte> payload, Random random)
    {
        int kind = random.Next(10);
        if (payload.Length < 4 || kind == 0)
        {
            return; // as random as it came
        }

        int header = codec == VideoCodec.H264 ? 1 : 2;
        int sliceType = random.Next(3) == 0 ? KeySlice(codec) : Slice;
        if (kind <= 3)
        {
            Nal(codec, sliceType).CopyTo(payload);
        }
        else if (kind <= 7)
        {
            // A fragment: start, middle or end, now and then both at once or of an odd type.
            byte bits = random.Next(12) switch { < 4 => StartBit, < 9 => 0, < 11 => EndBit, _ => StartBit | EndBit };
            Fragment(codec, bits, random.Next(30) == 0 ? random.Next(64) : sliceType).CopyTo(payload);
        }
        else if (kind == 8)
        {
            // An aggregation packet whose sizes are right about half of the time.
            Aggregate(codec).CopyTo(payload);
            int at = header;
            while (at + 2 + header <= payload.Length)
            {
                int size = random.Next(2) == 0 ? payload.Length - at - 2 : random.Next(0, 40);
                payload[at] = (byte)(size >> 8);
                payload[at + 1] = (byte)size;
                if (random.Next(6) != 0)
                {
                    Nal(codec, sliceType).CopyTo(payload[(at + 2)..]);
                }

                at += 2 + size;
            }
        }
        else
        {
            // A packet type the driver does not read, now and then with the forbidden bit.
            int[] types = codec == VideoCodec.H264 ? [0, 25, 26, 27, 29, 30, 31] : [50, 51, 63];
            int type = types[random.Next(types.Length)];
            payload[0] = codec == VideoCodec.H264 ? (byte)(0x60 | type) : (byte)(type << 1);
            if (codec == VideoCodec.H265)
            {
                payload[1] = 0x01;
            }

            if (random.Next(4) == 0)
            {
                payload[0] |= 0x80;
            }
        }
    }
}
