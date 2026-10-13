using System.Diagnostics;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using static Bullseye.Tests.Unit.Ingest.VideoPayloads;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>
/// No NAL unit may hold 00 00 00, 00 00 01 or 00 00 02 (H.264 7.4.1, H.265 7.4.2). The frame
/// builder puts start codes between the units and copies them as they are, so a unit that
/// holds one would be split there in other places than the camera cut it. The depacketizer
/// throws the access unit of such a unit away. 00 00 03, the sequence an encoder puts in to
/// avoid the others, passes. Zero bytes at the end of a unit are padding, which a byte stream
/// may have there and some packetizers leave on the unit: they are cut off, not refused.
/// </summary>
public sealed class VideoDepacketizerStartCodeTests
{
    private const int EightMebibytes = 8 * 1024 * 1024;

    public static TheoryData<VideoCodec, int, string> EveryForbiddenSequenceAtEveryPlace
    {
        get
        {
            var data = new TheoryData<VideoCodec, int, string>();
            foreach (VideoCodec codec in (VideoCodec[])[VideoCodec.H264, VideoCodec.H265])
            {
                for (int third = 0; third <= 2; third++)
                {
                    foreach (string place in (string[])["start", "middle", "end"])
                    {
                        // Three zero bytes at the end of a unit are padding, and have tests of their own.
                        if (third != 0 || place != "end")
                        {
                            data.Add(codec, third, place);
                        }
                    }
                }
            }

            return data;
        }
    }

    public static TheoryData<VideoCodec, int, int> EveryForbiddenSequenceAtEveryJoin
    {
        get
        {
            var data = new TheoryData<VideoCodec, int, int>();
            foreach (VideoCodec codec in (VideoCodec[])[VideoCodec.H264, VideoCodec.H265])
            {
                for (int third = 0; third <= 2; third++)
                {
                    // How many bytes of the sequence the earlier fragment ends with.
                    data.Add(codec, third, 1);
                    data.Add(codec, third, 2);
                }
            }

            return data;
        }
    }

    /// <summary>The data of a slice, behind its header, with three bytes at one place in it.</summary>
    private static byte[] DataWith(byte[] sequence, string place) => place switch
    {
        "start" => [.. sequence, 0x91, 0x92, 0x93],
        "middle" => [0x91, 0x92, .. sequence, 0x93, 0x94],
        _ => [0x91, 0x92, 0x93, .. sequence],
    };

    /// <summary>A run that has delivered one frame, so that the next need not begin a picture.</summary>
    private static DepacketizerRun BegunRun(VideoCodec codec, int cap = 4000, bool decodingOrderNumbers = false)
    {
        var run = new DepacketizerRun(codec, cap, decodingOrderNumbers);
        byte[] first = decodingOrderNumbers ? [0x02, 0x01, 0x00, 0x07, 0x80] : Nal(codec, Slice, 0x80);
        run.Push(1000, marker: true, first);
        Assert.Single(run.Delivered);
        return run;
    }

    private static void AssertThrownAway(DepacketizerRun run, int units = 1)
    {
        Assert.Single(run.Delivered);
        Assert.Equal(1, run.Depacketizer.DiscardedAccessUnits);
        Assert.Equal(AccessUnitDiscard.StartCodeInUnit, run.Depacketizer.LastDiscard);
        Assert.Equal(units, run.Depacketizer.StartCodeUnits);
        Assert.Equal(0, run.Depacketizer.MalformedPackets);
        Assert.Equal(0, run.Depacketizer.HeldBytes);

        // The access unit after it is taken again.
        byte[] next = Nal(run.Codec, Slice, 0x80, 0x55);
        run.Push(90_000, marker: true, next);
        Assert.Equal([next], run.Delivered[^1].Units);
    }

    [Theory]
    [MemberData(nameof(EveryForbiddenSequenceAtEveryPlace))]
    public void A_unit_in_a_packet_of_its_own_that_holds_a_forbidden_sequence_costs_its_access_unit(VideoCodec codec, int third, string place)
    {
        DepacketizerRun run = BegunRun(codec);

        run.Push(4600, marker: false, Nal(codec, Slice, 0x80, 0x11));
        run.Push(4600, marker: true, Nal(codec, Slice, DataWith([0, 0, (byte)third], place)));

        AssertThrownAway(run);
    }

    [Theory]
    [MemberData(nameof(EveryForbiddenSequenceAtEveryPlace))]
    public void A_unit_in_an_aggregation_packet_that_holds_a_forbidden_sequence_costs_its_access_unit(VideoCodec codec, int third, string place)
    {
        DepacketizerRun run = BegunRun(codec);
        byte[] good = Nal(codec, Slice, 0x80, 0x11);

        run.Push(4600, marker: true, Aggregate(codec, good, Nal(codec, Slice, DataWith([0, 0, (byte)third], place)), good));

        AssertThrownAway(run);
    }

    [Theory]
    [MemberData(nameof(EveryForbiddenSequenceAtEveryPlace))]
    public void A_fragment_that_holds_a_forbidden_sequence_costs_its_access_unit(VideoCodec codec, int third, string place)
    {
        DepacketizerRun run = BegunRun(codec);
        byte[] bad = DataWith([0, 0, (byte)third], "middle");
        byte[] good = [0xA1, 0xA2, 0xA3];

        // The sequence within the start fragment, a middle one, or the end fragment.
        run.Push(4600, marker: false, Fragment(codec, StartBit, Slice, place == "start" ? bad : good));
        run.Push(4600, marker: false, Fragment(codec, 0, Slice, place == "middle" ? bad : good));
        run.Push(4600, marker: true, Fragment(codec, EndBit, Slice, place == "end" ? bad : good));

        AssertThrownAway(run);
    }

    [Theory]
    [MemberData(nameof(EveryForbiddenSequenceAtEveryJoin))]
    public void A_forbidden_sequence_that_only_comes_about_where_two_fragments_are_joined_costs_the_access_unit(VideoCodec codec, int third, int before)
    {
        DepacketizerRun run = BegunRun(codec);
        byte[] sequence = [0, 0, (byte)third];

        // Neither fragment holds the sequence: the first ends with one or two bytes of it.
        run.Push(4600, marker: false, Fragment(codec, StartBit, Slice, [0x91, 0x92, .. sequence[..before]]));
        run.Push(4600, marker: true, Fragment(codec, EndBit, Slice, [.. sequence[before..], 0x93]));

        AssertThrownAway(run);
    }

    [Theory]
    [InlineData(VideoCodec.H264, 0)]
    [InlineData(VideoCodec.H264, 1)]
    [InlineData(VideoCodec.H264, 2)]
    [InlineData(VideoCodec.H265, 0)]
    [InlineData(VideoCodec.H265, 1)]
    [InlineData(VideoCodec.H265, 2)]
    public void A_forbidden_sequence_spread_over_three_fragments_of_one_byte_costs_the_access_unit(VideoCodec codec, int third)
    {
        DepacketizerRun run = BegunRun(codec);

        run.Push(4600, marker: false, Fragment(codec, StartBit, Slice, 0x91));
        run.Push(4600, marker: false, Fragment(codec, 0, Slice, 0x00));
        run.Push(4600, marker: false, Fragment(codec, 0, Slice, 0x00));
        run.Push(4600, marker: false, Fragment(codec, 0, Slice, (byte)third));
        run.Push(4600, marker: true, Fragment(codec, EndBit, Slice, 0x93));

        AssertThrownAway(run);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void The_emulation_prevention_sequence_passes_wherever_it_stands(VideoCodec codec)
    {
        DepacketizerRun run = BegunRun(codec);
        byte[] whole = Nal(codec, Slice, 0x80, 0, 0, 3, 0, 0, 3, 1, 0, 0, 3, 2, 0, 0, 3, 3, 0x77, 0, 0, 3);
        byte[] fragmented = Nal(codec, Slice, 0x80, 0x91, 0, 0, 3, 0, 0, 3, 1, 0x93, 0, 0, 3);

        run.Push(4600, marker: true, whole);
        run.Push(8200, marker: true, Aggregate(codec, whole, whole));

        // Cut inside every 00 00 03: after the first zero, after the second, and after the 03.
        run.Push(11_800, marker: false, Fragment(codec, StartBit, Slice, 0x80, 0x91, 0));
        run.Push(11_800, marker: false, Fragment(codec, 0, Slice, 0, 3, 0, 0));
        run.Push(11_800, marker: false, Fragment(codec, 0, Slice, 3, 1, 0x93, 0, 0));
        run.Push(11_800, marker: true, Fragment(codec, EndBit, Slice, 3));

        Assert.Equal(0, run.Depacketizer.DiscardedAccessUnits);
        Assert.Equal(0, run.Depacketizer.StartCodeUnits);
        Assert.Equal([[whole], [whole, whole], [fragmented]], run.Delivered.Skip(1).Select(unit => unit.Units));
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void Zero_bytes_that_never_come_to_three_in_a_unit_pass(VideoCodec codec)
    {
        DepacketizerRun run = BegunRun(codec);
        byte[] unit = Nal(codec, Slice, 0x80, 0, 1, 0, 2, 0, 0x91, 0, 0, 4, 0, 0, 0xFF, 0, 0x7F);

        run.Push(4600, marker: true, unit);

        Assert.Equal([unit], run.Delivered[^1].Units);
        Assert.Equal(0, run.Depacketizer.DiscardedAccessUnits);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void Two_units_are_not_read_as_one_where_they_meet(VideoCodec codec)
    {
        DepacketizerRun run = BegunRun(codec);

        // The first ends with two zero bytes; the second begins with a header of 01 (H.264: a slice
        // of no importance) or 00 01 (H.265: a slice of type 0). Each unit is clean in itself, and
        // the zero bytes are padding of the first.
        byte[] padded = Nal(codec, Slice, 0x80, 0x91, 0, 0);
        byte[] first = padded[..^2];
        byte[] second = codec == VideoCodec.H264 ? [0x01, 0x80, 0x92] : [0x00, 0x01, 0x80, 0x92];

        run.Push(4600, marker: true, Aggregate(codec, padded, second));
        run.Push(8200, marker: false, padded);
        run.Push(8200, marker: true, second);

        Assert.Equal(0, run.Depacketizer.DiscardedAccessUnits);
        Assert.Equal([[first, second], [first, second]], run.Delivered.Skip(1).Select(unit => unit.Units));
    }

    [Theory]
    [InlineData(VideoCodec.H264, 1)]
    [InlineData(VideoCodec.H264, 2)]
    [InlineData(VideoCodec.H264, 5000)]
    [InlineData(VideoCodec.H265, 1)]
    [InlineData(VideoCodec.H265, 2)]
    [InlineData(VideoCodec.H265, 5000)]
    public void Zero_bytes_at_the_end_of_a_unit_are_padding_and_are_cut_off(VideoCodec codec, int zeros)
    {
        // The cap is 4000 bytes: the padding of a whole unit is cut off before it is counted against it.
        DepacketizerRun run = BegunRun(codec);
        byte[] unit = Nal(codec, Slice, 0x80, 0x91, 0, 0x92);
        byte[] padded = [.. unit, .. new byte[zeros]];

        run.Push(4600, marker: true, padded);
        run.Push(8200, marker: true, Aggregate(codec, padded, padded));
        run.Push(11_800, marker: false, Fragment(codec, StartBit, Slice, 0x80, 0x91));
        run.Push(11_800, marker: true, Fragment(codec, EndBit, Slice, [0, 0x92, .. new byte[Math.Min(zeros, 3000)]]));

        Assert.Equal([[unit], [unit, unit], [unit]], run.Delivered.Skip(1).Select(delivered => delivered.Units));
        Assert.Equal(0, run.Depacketizer.DiscardedAccessUnits);
        Assert.Equal(0, run.Depacketizer.StartCodeUnits);
        Assert.Equal(0, run.Depacketizer.HeldBytes);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void Padding_that_comes_in_several_fragments_is_cut_off_when_the_unit_is_whole(VideoCodec codec)
    {
        DepacketizerRun run = BegunRun(codec);

        // Zero bytes at the end of a middle fragment may be data or padding; the last fragment tells.
        run.Push(4600, marker: false, Fragment(codec, StartBit, Slice, 0x80, 0x91, 0, 0));
        run.Push(4600, marker: false, Fragment(codec, 0, Slice, 0x03, 0x92, 0, 0));
        run.Push(4600, marker: false, Fragment(codec, 0, Slice, 0, 0));
        run.Push(4600, marker: true, Fragment(codec, EndBit, Slice, 0));

        Assert.Equal([Nal(codec, Slice, 0x80, 0x91, 0, 0, 0x03, 0x92)], run.Delivered[^1].Units);
        Assert.Equal(0, run.Depacketizer.DiscardedAccessUnits);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void Zero_bytes_inside_what_is_left_still_cost_the_access_unit(VideoCodec codec)
    {
        DepacketizerRun run = BegunRun(codec);

        run.Push(4600, marker: true, Nal(codec, Slice, 0x80, 0, 0, 0, 0x91, 0, 0, 0, 0));

        AssertThrownAway(run);
    }

    [Theory]
    [MemberData(nameof(BothCodecs), MemberType = typeof(VideoPayloads))]
    public void A_fragmented_unit_of_nothing_but_padding_behind_its_header_is_its_header(VideoCodec codec)
    {
        DepacketizerRun run = BegunRun(codec);

        run.Push(4600, marker: false, Fragment(codec, StartBit, Slice, 0, 0));
        run.Push(4600, marker: true, Fragment(codec, EndBit, Slice, 0, 0, 0));

        // The header a fragmented unit is given is never zero, so the unit is never empty.
        Assert.Equal([Nal(codec, Slice)], run.Delivered[^1].Units);
        Assert.Equal(0, run.Depacketizer.DiscardedAccessUnits);
    }

    [Theory]
    [InlineData(VideoCodec.H264, false, AccessUnitDiscard.UnsupportedPacket)]
    [InlineData(VideoCodec.H264, true, AccessUnitDiscard.MalformedPacket)]
    [InlineData(VideoCodec.H265, false, AccessUnitDiscard.MalformedPacket)]
    [InlineData(VideoCodec.H265, true, AccessUnitDiscard.MalformedPacket)]
    public void A_unit_of_nothing_but_zero_bytes_costs_its_access_unit(VideoCodec codec, bool aggregated, AccessUnitDiscard reason)
    {
        // Such a unit has no header that could be one: H.264 type 0, H.265 temporal id 0. That is
        // found before anything is cut off: in H.264 a packet of its own with type 0 is of a kind
        // that is not read, everywhere else it is malformed.
        DepacketizerRun run = BegunRun(codec);
        byte[] zeros = [0, 0, 0, 0];

        run.Push(4600, marker: true, aggregated ? Aggregate(codec, Nal(codec, Slice, 0x80), zeros) : zeros);

        Assert.Single(run.Delivered);
        Assert.Equal(1, run.Depacketizer.DiscardedAccessUnits);
        Assert.Equal(reason, run.Depacketizer.LastDiscard);
        Assert.Equal(0, run.Depacketizer.StartCodeUnits);
    }

    [Fact]
    public void A_decoding_order_number_is_not_part_of_the_unit_that_is_looked_at()
    {
        DepacketizerRun run = BegunRun(VideoCodec.H265, decodingOrderNumbers: true);

        // Header, the order number 0, then data that begins with 01: in the packet that reads 00 00 01.
        run.Push(4600, marker: true, 0x02, 0x01, 0x00, 0x00, 0x01, 0x80);
        run.Push(8200, marker: true, 0x02, 0x01, 0x12, 0x34, 0x80, 0x00, 0x00, 0x01);

        Assert.Equal([[0x02, 0x01, 0x01, 0x80]], run.Delivered[^1].Units);
        Assert.Equal(2, run.Delivered.Count);
        Assert.Equal(AccessUnitDiscard.StartCodeInUnit, run.Depacketizer.LastDiscard);
    }

    [Theory]
    [InlineData(VideoCodec.H264, true)]
    [InlineData(VideoCodec.H264, false)]
    [InlineData(VideoCodec.H265, true)]
    [InlineData(VideoCodec.H265, false)]
    public void A_hostile_unit_of_eight_mebibytes_is_looked_through_in_bounded_time(VideoCodec codec, bool forbidden)
    {
        // The worst there is for the search: nothing but 00 00 03, so every pair of zeros has to be
        // looked at and none settles it. In packets of the size a camera sends, so that a search
        // that began anew at the start of the unit with every fragment would not finish in time.
        const int FragmentBytes = 1401;
        var run = new DepacketizerRun(codec, cap: EightMebibytes + 4096) { MeasureOnly = true };
        run.Push(1000, marker: true, Nal(codec, Slice, 0x80));
        byte[] piece = new byte[FragmentBytes];
        for (int i = 2; i < piece.Length; i += 3)
        {
            piece[i] = 3;
        }

        byte[] last = [.. piece];
        last[^1] = (byte)(forbidden ? 1 : 3);
        int pieces = EightMebibytes / FragmentBytes;
        byte[] start = Fragment(codec, StartBit, Slice, [0x80, .. piece]);
        byte[] middle = Fragment(codec, 0, Slice, piece);
        byte[] end = Fragment(codec, EndBit, Slice, last);

        var watch = Stopwatch.StartNew();
        run.Push(4600, marker: false, start);
        for (int i = 2; i < pieces; i++)
        {
            run.Push(4600, marker: false, middle);
        }

        run.Push(4600, marker: true, end);
        watch.Stop();

        Assert.Equal(forbidden ? 1 : 0, run.Depacketizer.StartCodeUnits);
        Assert.Equal(forbidden ? 1 : 0, run.Depacketizer.DiscardedAccessUnits);
        Assert.Equal(forbidden ? 1 : 2, run.Depacketizer.CompletedAccessUnits);
        Assert.InRange(run.MostHeld, EightMebibytes - (2 * FragmentBytes), EightMebibytes + 4096);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(2));
    }
}
