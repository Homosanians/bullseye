using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>The H.265 payload format of RFC 7798, byte by byte, with and without decoding order numbers.</summary>
public sealed class H265DepacketizerTests
{
    private static readonly byte[] Vps = [0x40, 0x01, 0x0C];
    private static readonly byte[] Sps = [0x42, 0x01, 0x01];
    private static readonly byte[] Pps = [0x44, 0x01, 0xC1];
    private static readonly byte[] Idr = [0x26, 0x01, 0xAF];

    private static DepacketizerRun NewRun(bool decodingOrderNumbers = false, int cap = 4000) =>
        new(VideoCodec.H265, cap, decodingOrderNumbers);

    [Fact]
    public void Every_single_unit_type_from_0_to_47_is_taken_as_it_is()
    {
        for (int type = 0; type <= 47; type++)
        {
            DepacketizerRun run = NewRun();
            byte[] unit = [(byte)(type << 1), 0x01, 0xAA];

            run.Push(1000, marker: true, unit);

            Assert.Equal([unit], Assert.Single(run.Delivered).Units);
        }
    }

    [Fact]
    public void An_aggregation_packet_gives_the_parameter_sets_and_the_picture()
    {
        DepacketizerRun run = NewRun();

        run.Push(1000, marker: true, [0x60, 0x01, 0, 3, .. Vps, 0, 3, .. Sps, 0, 3, .. Pps, 0, 3, .. Idr]);

        Assert.Equal([Vps, Sps, Pps, Idr], Assert.Single(run.Delivered).Units);
    }

    [Fact]
    public void A_fragmented_unit_keeps_the_layer_and_temporal_bits_of_the_packet_header()
    {
        DepacketizerRun run = NewRun();

        // Payload header 0x63 0x0A: type 49, layer 33, temporal id 1. Fragment header: type 19.
        run.Push(1000, marker: false, 0x63, 0x0A, 0x93, 0x81, 2);
        run.Push(1000, marker: false, 0x63, 0x0A, 0x13, 3);
        run.Push(1000, marker: true, 0x63, 0x0A, 0x53, 4);

        Assert.Equal([[0x27, 0x0A, 0x81, 2, 3, 4]], Assert.Single(run.Delivered).Units);
    }

    [Fact]
    public void With_decoding_order_numbers_they_are_read_past_in_every_packet_kind()
    {
        DepacketizerRun run = NewRun(decodingOrderNumbers: true);

        // Single: header, 16-bit number, data. Aggregation: 16 bits before the first unit, 8 before each later one.
        run.Push(1000, marker: false, 0x40, 0x01, 0x00, 0x07, 0x0C);
        run.Push(1000, marker: false, [0x60, 0x01, 0x00, 0x08, 0, 3, .. Sps, 0x00, 0, 3, .. Pps]);

        // Fragments: the number is in the start fragment only.
        run.Push(1000, marker: false, 0x62, 0x01, 0x93, 0x00, 0x0A, 0xAF);
        run.Push(1000, marker: false, 0x62, 0x01, 0x13, 0x01);
        run.Push(1000, marker: true, 0x62, 0x01, 0x53, 0x02);

        Assert.Equal([Vps, Sps, Pps, [0x26, 0x01, 0xAF, 0x01, 0x02]], Assert.Single(run.Delivered).Units);
    }

    [Theory]
    [InlineData(new byte[] { 0x40, 0x01, 0x00 })] // a single unit cut inside its number
    [InlineData(new byte[] { 0x60, 0x01, 0x00, 0x08, 0, 3, 0x42, 0x01, 0x01, 0, 3, 0x44, 0x01, 0xC1 })] // the second unit has no number
    [InlineData(new byte[] { 0x60, 0x01, 0x00 })] // an aggregation packet cut inside its first number
    [InlineData(new byte[] { 0x62, 0x01, 0x93, 0x00 })] // a start fragment cut inside its number
    public void With_decoding_order_numbers_a_packet_too_short_for_them_is_malformed(byte[] payload)
    {
        DepacketizerRun run = NewRun(decodingOrderNumbers: true);

        run.Push(1000, marker: true, payload);

        Assert.Empty(run.Delivered);
        Assert.Equal(0, run.Depacketizer.HeldBytes);
        Assert.Equal(1, run.Depacketizer.MalformedPackets);
    }

    [Theory]
    [InlineData(50)] // PACI
    [InlineData(51)]
    [InlineData(63)]
    public void Packet_types_no_camera_here_sends_are_dropped_and_counted_and_never_held(int type)
    {
        DepacketizerRun run = NewRun();
        run.Push(1000, marker: false, Vps);

        run.Push(1000, marker: false, [(byte)(type << 1), 0x01, 0x93, .. new byte[500]]);

        Assert.Equal(0, run.Depacketizer.HeldBytes);
        Assert.Equal(1, run.Depacketizer.UnsupportedPackets);
        Assert.Equal(AccessUnitDiscard.UnsupportedPacket, run.Depacketizer.LastDiscard);

        run.Push(1000, marker: true, Idr);
        run.Push(4600, marker: true, Idr);
        Assert.Equal([Idr], Assert.Single(run.Delivered).Units);
        Assert.Equal(Vps.Length, run.MostHeld);
    }

    [Fact]
    public void The_start_fragment_with_the_forbidden_bit_cannot_open_a_unit_for_the_fragments_after_it()
    {
        DepacketizerRun run = NewRun(cap: 4000);
        byte[] middle = [0x62, 0x01, 0x13, .. new byte[900]];

        for (uint i = 0; i < 2000; i++)
        {
            run.Push(1000 + (i * 7200), marker: true, 0xE2, 0x01, 0x93);
            run.Push(4600 + (i * 7200), marker: false, middle);
        }

        // The end that made the library hand over 1.8 MB as one unit.
        run.Push(20_000_000, marker: true, 0x62, 0x01, 0x53, 1);

        Assert.Empty(run.Delivered);
        Assert.Equal(0, run.MostHeld);
        Assert.Equal(0, run.MostCapacity);
        Assert.Equal(2000, run.Depacketizer.MalformedPackets);
        Assert.Equal(2001, run.Depacketizer.OrphanFragments);
        Assert.Equal(4001, run.Depacketizer.DiscardedAccessUnits);
    }

    [Fact]
    public void The_same_attack_within_one_timestamp_holds_nothing_either()
    {
        DepacketizerRun run = NewRun(cap: 4000);
        byte[] middle = [0x62, 0x01, 0x13, .. new byte[900]];

        for (int i = 0; i < 2000; i++)
        {
            run.Push(1000, marker: true, 0xE2, 0x01, 0x93);
            run.Push(1000, marker: false, middle);
        }

        run.Push(1000, marker: true, 0x62, 0x01, 0x53, 1);

        Assert.Empty(run.Delivered);
        Assert.Equal(0, run.MostHeld);
        Assert.Equal(0, run.Depacketizer.CompletedAccessUnits);

        // The first start is refused for what it is; every later one falls into the unit its orphan broke.
        // All of it came under one timestamp, so it is one access unit that was thrown away, not 2001.
        Assert.Equal(1, run.Depacketizer.DiscardedAccessUnits);
        Assert.Equal(2000, run.Depacketizer.IgnoredPackets);
    }

    [Theory]
    [InlineData(new byte[] { 0xA6, 0x01, 0xAF })] // a single unit
    [InlineData(new byte[] { 0xE0, 0x01, 0, 3, 0x26, 0x01, 0xAF })] // an aggregation packet
    [InlineData(new byte[] { 0xE2, 0x01, 0x93, 1 })] // a start fragment
    [InlineData(new byte[] { 0x60, 0x01, 0, 3, 0xA6, 0x01, 0xAF })] // a unit inside an aggregation packet
    public void A_packet_with_the_forbidden_bit_is_dropped_and_counted(byte[] payload)
    {
        DepacketizerRun run = NewRun();

        run.Push(1000, marker: true, payload);
        run.Push(4600, marker: true, Idr);

        Assert.Equal([Idr], Assert.Single(run.Delivered).Units);
        Assert.Equal(1, run.Depacketizer.MalformedPackets);
        Assert.Equal(Idr.Length, run.MostHeld);
    }

    [Theory]
    [InlineData(new byte[] { 0x26 })] // half a header
    [InlineData(new byte[] { 0x26, 0x00, 0xAF })] // a temporal id that does not exist
    [InlineData(new byte[] { 0x62, 0x01 })] // a fragment without its header
    [InlineData(new byte[] { 0x62, 0x01, 0xD3, 1 })] // start and end at once
    [InlineData(new byte[] { 0x62, 0x01, 0xB1, 1 })] // a fragment of a fragment
    [InlineData(new byte[] { 0x62, 0x01, 0xB0, 1 })] // a fragment of an aggregation packet
    [InlineData(new byte[] { 0x60, 0x01 })] // an aggregation packet with nothing in it
    [InlineData(new byte[] { 0x60, 0x01, 0, 1, 0x26 })] // a unit shorter than its header
    [InlineData(new byte[] { 0x60, 0x01, 0, 4, 0x62, 0x01, 0x93, 1 })] // a fragment inside an aggregation packet
    [InlineData(new byte[] { 0x60, 0x01, 0, 3, 0x26, 0x00, 0xAF })] // a temporal id that does not exist, inside
    public void A_packet_the_format_does_not_allow_is_malformed(byte[] payload)
    {
        DepacketizerRun run = NewRun();

        run.Push(1000, marker: true, payload);
        run.Push(4600, marker: true, Idr);

        Assert.Equal([Idr], Assert.Single(run.Delivered).Units);
        Assert.Equal(1, run.Depacketizer.MalformedPackets);
        Assert.Equal(1, run.Depacketizer.DiscardedAccessUnits);
    }

    [Fact]
    public void No_delivered_unit_begins_like_a_start_code()
    {
        DepacketizerRun run = NewRun();

        // 00 00 is a header with a temporal id that does not exist; the access unit builder would read a start code.
        run.Push(1000, marker: true, 0x00, 0x00, 0x01, 0x26, 0x01);
        run.Push(4600, marker: true, 0x62, 0x00, 0x80, 0x01, 0x26);
        run.Push(8200, marker: true, 0x60, 0x01, 0, 5, 0x00, 0x00, 0x00, 0x01, 0x26);

        Assert.Empty(run.Delivered);
        Assert.Equal(3, run.Depacketizer.DiscardedAccessUnits);
    }

    [Fact]
    public void A_unit_whose_first_piece_comes_as_a_single_unit_packet_is_carried_on_by_its_fragments()
    {
        DepacketizerRun run = NewRun();

        // Some cameras send the beginning of a long unit as a single unit packet, with the unit's own header,
        // and only the rest as fragments, none of them marked as the start.
        run.Push(1000, marker: false, Vps);
        run.Push(1000, marker: false, 0x26, 0x01, 0xAF);
        run.Push(1000, marker: false, 0x62, 0x01, 0x13, 0x01);
        run.Push(1000, marker: true, 0x62, 0x01, 0x53, 0x02);

        Assert.Equal([Vps, [0x26, 0x01, 0xAF, 0x01, 0x02]], Assert.Single(run.Delivered).Units);
        Assert.Equal(0, run.Depacketizer.OrphanFragments);
    }

    [Fact]
    public void A_fragment_after_a_single_unit_of_another_type_still_belongs_to_nothing()
    {
        DepacketizerRun run = NewRun();

        run.Push(1000, marker: false, 0x26, 0x01, 0xAF);
        run.Push(1000, marker: true, 0x62, 0x01, 0x41, 0x02);

        Assert.Empty(run.Delivered);
        Assert.Equal(1, run.Depacketizer.OrphanFragments);
    }

    [Fact]
    public void A_fragment_with_a_packet_between_it_and_the_single_unit_still_belongs_to_nothing()
    {
        DepacketizerRun run = NewRun();

        run.Push(1000, marker: false, 0x26, 0x01, 0xAF);
        run.Push(1000, marker: false, 0x4E, 0x01, 0x05);
        run.Push(1000, marker: true, 0x62, 0x01, 0x53, 0x02);

        Assert.Empty(run.Delivered);
        Assert.Equal(1, run.Depacketizer.OrphanFragments);
    }

    [Fact]
    public void The_first_fragment_without_a_start_is_described_by_its_header_bytes_and_those_of_the_packet_before_it()
    {
        DepacketizerRun run = NewRun();

        run.Push(1000, marker: false, Sps);
        run.Push(1000, marker: false, 0x62, 0x01, 0x01, 0x07, 0x08);
        run.Push(2000, marker: false, Pps);
        run.Push(2000, marker: true, 0x62, 0x01, 0x41, 0x09);

        Assert.Equal("62 01 01 after 42 01 01", run.Depacketizer.FirstOrphanHeaders);
    }

    [Fact]
    public void A_first_piece_that_ends_in_zero_bytes_keeps_them_when_its_fragments_carry_it_on()
    {
        DepacketizerRun run = NewRun();

        // The zeros end the packet, not the unit: with the 0x03 that follows they are an emulation prevention sequence.
        run.Push(1000, marker: false, 0x26, 0x01, 0xAF, 0x00, 0x00);
        run.Push(1000, marker: false, 0x62, 0x01, 0x13, 0x03, 0x01);
        run.Push(1000, marker: true, 0x62, 0x01, 0x53, 0x02);

        Assert.Equal([[0x26, 0x01, 0xAF, 0x00, 0x00, 0x03, 0x01, 0x02]], Assert.Single(run.Delivered).Units);
    }

    [Fact]
    public void A_fragment_after_lost_packets_does_not_carry_on_the_single_unit_before_them()
    {
        DepacketizerRun run = NewRun();

        run.Push(1000, marker: false, 0x26, 0x01, 0xAF);
        run.Sequence++;
        run.Push(1000, marker: true, 0x62, 0x01, 0x53, 0x02);

        Assert.Empty(run.Delivered);
        Assert.Equal(0, run.Depacketizer.SingleUnitsCarriedOn);
    }

    [Fact]
    public void With_decoding_order_numbers_a_first_piece_in_a_single_unit_packet_is_carried_on_too()
    {
        DepacketizerRun run = NewRun(decodingOrderNumbers: true);

        // The number follows the header of the single unit packet; fragments without a start carry none.
        run.Push(1000, marker: false, 0x26, 0x01, 0x00, 0x05, 0xAF, 0x00);
        run.Push(1000, marker: false, 0x62, 0x01, 0x13, 0x03, 0x01);
        run.Push(1000, marker: true, 0x62, 0x01, 0x53, 0x02);

        Assert.Equal([[0x26, 0x01, 0xAF, 0x00, 0x03, 0x01, 0x02]], Assert.Single(run.Delivered).Units);
    }

    [Theory]
    [InlineData(19)] // a keyframe: 0x26 in the later fragments
    [InlineData(1)] // a picture after it: 0x02
    [InlineData(31)] // the last slice type: 0x3E, past the types a unit may have
    public void Later_fragments_that_give_the_type_shifted_as_in_a_unit_header_carry_on_the_open_unit(int type)
    {
        DepacketizerRun run = NewRun();
        byte shifted = (byte)(type << 1);

        // Some cameras write the type of the middle and end fragments one bit up, where a unit header has it.
        run.Push(1000, marker: false, 0x62, 0x01, (byte)(0x80 | type), 0x81);
        run.Push(1000, marker: false, 0x62, 0x01, shifted, 0x01);
        run.Push(1000, marker: true, 0x62, 0x01, (byte)(0x40 | shifted), 0x02);

        Assert.Equal([[(byte)(type << 1), 0x01, 0x81, 0x01, 0x02]], Assert.Single(run.Delivered).Units);
        Assert.Equal(0, run.Depacketizer.OrphanFragments);
    }

    [Fact]
    public void A_later_fragment_of_another_type_still_belongs_to_nothing()
    {
        DepacketizerRun run = NewRun();

        run.Push(1000, marker: false, 0x62, 0x01, 0x93, 0x81);
        run.Push(1000, marker: true, 0x62, 0x01, 0x41, 0x02);

        Assert.Empty(run.Delivered);
        Assert.Equal(1, run.Depacketizer.OrphanFragments);
    }
}
