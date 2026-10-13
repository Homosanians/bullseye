using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>The H.264 payload format of RFC 6184, byte by byte.</summary>
public sealed class H264DepacketizerTests
{
    private static readonly byte[] Sps = [0x67, 0x42, 0x00, 0x0A];
    private static readonly byte[] Pps = [0x68, 0xCE, 0x01];
    private static readonly byte[] Idr = [0x65, 0x88, 0x84, 0x21];

    private static DepacketizerRun NewRun(int cap = 4000) => new(VideoCodec.H264, cap);

    [Fact]
    public void Every_single_unit_type_from_1_to_23_is_taken_as_it_is()
    {
        for (int type = 1; type <= 23; type++)
        {
            DepacketizerRun run = NewRun();
            byte[] first = [0x41, 0x80];
            byte[] unit = [(byte)(0x40 | type), 0xAA, 0xBB];

            // Behind the first slice of the picture, which a session's first access unit must have:
            // types 3 and 4 are pieces of a slice that cannot begin one.
            run.Push(1000, marker: false, first);
            run.Push(1000, marker: true, unit);

            Assert.Equal([first, unit], Assert.Single(run.Delivered).Units);
        }
    }

    [Fact]
    public void A_stap_a_packet_gives_the_parameter_sets_and_the_picture()
    {
        DepacketizerRun run = NewRun();

        run.Push(1000, marker: true, [0x18, 0, 4, .. Sps, 0, 3, .. Pps, 0, 4, .. Idr]);

        Assert.Equal([Sps, Pps, Idr], Assert.Single(run.Delivered).Units);
    }

    [Fact]
    public void An_fu_a_unit_gets_its_importance_from_the_indicator_and_its_type_from_the_header()
    {
        DepacketizerRun run = NewRun();

        // Indicator 0x5C: importance 2, type 28. Header: start or end, and type 5.
        run.Push(1000, marker: false, 0x5C, 0x85, 0x81, 2);
        run.Push(1000, marker: false, 0x5C, 0x05, 3);
        run.Push(1000, marker: true, 0x5C, 0x45, 4);

        Assert.Equal([[0x45, 0x81, 2, 3, 4]], Assert.Single(run.Delivered).Units);
    }

    [Theory]
    [InlineData(25)] // STAP-B
    [InlineData(26)] // MTAP16
    [InlineData(27)] // MTAP24
    [InlineData(29)] // FU-B
    [InlineData(0)]
    [InlineData(30)]
    [InlineData(31)]
    public void Packet_types_no_camera_here_sends_are_dropped_and_counted_and_never_held(int type)
    {
        DepacketizerRun run = NewRun();
        run.Push(1000, marker: false, Sps);

        // Shaped like a start fragment, the worst it could be taken for.
        run.Push(1000, marker: false, [(byte)(0x60 | type), 0x85, 0, 0, .. new byte[500]]);

        Assert.Equal(0, run.Depacketizer.HeldBytes);
        Assert.Equal(1, run.Depacketizer.UnsupportedPackets);
        Assert.Equal(1, run.Depacketizer.DiscardedAccessUnits);
        Assert.Equal(AccessUnitDiscard.UnsupportedPacket, run.Depacketizer.LastDiscard);

        run.Push(1000, marker: true, Idr);
        run.Push(4600, marker: true, Idr);
        Assert.Equal([Idr], Assert.Single(run.Delivered).Units);
        Assert.Equal(Sps.Length, run.MostHeld);
    }

    [Fact]
    public void The_fu_b_start_the_library_ignored_cannot_open_a_unit_for_the_fragments_after_it()
    {
        DepacketizerRun run = NewRun(4000);
        byte[] middle = [0x7C, 0x05, .. new byte[900]];

        for (uint i = 0; i < 2000; i++)
        {
            run.Push(1000 + (i * 7200), marker: true, 0x7D, 0x85);
            run.Push(4600 + (i * 7200), marker: false, middle);
        }

        // The end that made the library hand over 1.8 MB as one unit.
        run.Push(20_000_000, marker: true, 0x7C, 0x45, 1);

        Assert.Empty(run.Delivered);
        Assert.Equal(0, run.MostHeld);
        Assert.Equal(0, run.MostCapacity);
        Assert.Equal(2000, run.Depacketizer.UnsupportedPackets);
        Assert.Equal(2001, run.Depacketizer.OrphanFragments);
        Assert.Equal(4001, run.Depacketizer.DiscardedAccessUnits);
    }

    [Fact]
    public void The_same_attack_within_one_timestamp_holds_nothing_either()
    {
        DepacketizerRun run = NewRun(4000);
        byte[] middle = [0x7C, 0x05, .. new byte[900]];

        for (int i = 0; i < 2000; i++)
        {
            run.Push(1000, marker: true, 0x7D, 0x85);
            run.Push(1000, marker: false, middle);
        }

        run.Push(1000, marker: true, 0x7C, 0x45, 1);

        Assert.Empty(run.Delivered);
        Assert.Equal(0, run.MostHeld);
        Assert.Equal(0, run.Depacketizer.CompletedAccessUnits);

        // The first start is refused for what it is; every later one falls into the unit its orphan broke.
        // All of it came under one timestamp, so it is one access unit that was thrown away, not 2001.
        Assert.Equal(1, run.Depacketizer.DiscardedAccessUnits);
        Assert.Equal(2000, run.Depacketizer.IgnoredPackets);
    }

    [Theory]
    [InlineData(new byte[] { 0xE5, 1, 2 })] // a single unit
    [InlineData(new byte[] { 0x98, 0, 2, 0x65, 1 })] // STAP-A
    [InlineData(new byte[] { 0xFC, 0x85, 1 })] // FU-A start
    [InlineData(new byte[] { 0x18, 0, 2, 0xE5, 1 })] // a unit inside a STAP-A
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
    [InlineData(new byte[] { 0x7C })] // FU-A without its header
    [InlineData(new byte[] { 0x7C, 0xC5, 1 })] // start and end at once
    [InlineData(new byte[] { 0x7C, 0x9C, 1 })] // a fragment of a fragment
    [InlineData(new byte[] { 0x7C, 0x98, 1 })] // a fragment of an aggregation packet
    [InlineData(new byte[] { 0x7C, 0x80, 1 })] // a fragment of type 0
    [InlineData(new byte[] { 0x18 })] // STAP-A with nothing in it
    [InlineData(new byte[] { 0x18, 0, 3, 0x7C, 0x85, 1 })] // a fragment inside a STAP-A
    [InlineData(new byte[] { 0x18, 0, 3, 0x18, 0, 0 })] // a STAP-A inside a STAP-A
    [InlineData(new byte[] { 0x18, 0, 2, 0x00, 0x01 })] // a unit of type 0 inside a STAP-A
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

        // Type 0 is not a unit; taken as one, the access unit builder would read 00 00 01 as a start code.
        run.Push(1000, marker: true, 0x00, 0x00, 0x01, 0x65);
        run.Push(4600, marker: true, 0x7C, 0x80, 0x00, 0x01, 0x65);
        run.Push(8200, marker: true, 0x18, 0, 4, 0x00, 0x00, 0x01, 0x65);

        Assert.Empty(run.Delivered);
        Assert.Equal(3, run.Depacketizer.DiscardedAccessUnits);
    }
}
