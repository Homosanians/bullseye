using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Unit.Ingest;

public class AacDepacketizerTests
{
    private static byte[] Frame(int length, byte fill) => [.. Enumerable.Repeat(fill, length)];

    /// <summary>An RFC 3640 AAC-hbr payload: the header section, then the data given.</summary>
    private static byte[] Payload(int[] declaredSizes, params byte[][] data)
    {
        int headerBits = declaredSizes.Length * 16;
        var payload = new List<byte> { (byte)(headerBits >> 8), (byte)headerBits };
        foreach (int size in declaredSizes)
        {
            // 13 bits of size, 3 bits of index.
            payload.Add((byte)(size >> 5));
            payload.Add((byte)(size << 3));
        }

        foreach (byte[] part in data)
        {
            payload.AddRange(part);
        }

        return [.. payload];
    }

    private static byte[][] Read(AacDepacketizer depacketizer, byte[] payload, bool marker = true) =>
        [.. depacketizer.Read(payload, marker)];

    [Fact]
    public void A_packet_with_one_frame_gives_that_frame()
    {
        byte[] frame = Frame(257, 0xA1);

        byte[][] frames = Read(new AacDepacketizer(), Payload([257], frame));

        Assert.Equal([frame], frames);
    }

    [Fact]
    public void A_packet_with_several_frames_gives_every_frame_in_order()
    {
        byte[] first = Frame(256, 1);
        byte[] second = Frame(261, 2);
        byte[] third = Frame(241, 3);

        byte[][] frames = Read(new AacDepacketizer(), Payload([256, 261, 241], first, second, third));

        Assert.Equal([first, second, third], frames);
    }

    [Fact]
    public void A_frame_split_over_packets_is_given_once_it_is_whole()
    {
        var depacketizer = new AacDepacketizer();
        byte[] whole = [.. Frame(1000, 1), .. Frame(1000, 2), .. Frame(500, 3)];

        byte[][] afterFirst = Read(depacketizer, Payload([2500], Frame(1000, 1)), marker: false);
        byte[][] afterSecond = Read(depacketizer, Payload([2500], Frame(1000, 2)), marker: false);
        byte[][] afterLast = Read(depacketizer, Payload([2500], Frame(500, 3)), marker: true);

        Assert.Empty(afterFirst);
        Assert.Empty(afterSecond);
        Assert.Equal([whole], afterLast);
    }

    [Fact]
    public void A_split_frame_that_never_finishes_is_dropped_when_the_next_packet_starts_over()
    {
        var depacketizer = new AacDepacketizer();
        byte[] next = Frame(100, 9);
        Read(depacketizer, Payload([2500], Frame(1000, 1)), marker: false);

        byte[][] frames = Read(depacketizer, Payload([100], next));

        Assert.Equal([next], frames);
    }

    [Fact]
    public void A_split_frame_cut_short_by_the_marker_is_dropped()
    {
        var depacketizer = new AacDepacketizer();
        Read(depacketizer, Payload([2500], Frame(1000, 1)), marker: false);

        byte[][] cutShort = Read(depacketizer, Payload([2500], Frame(1000, 2)), marker: true);
        byte[][] next = Read(depacketizer, Payload([64], Frame(64, 7)));

        Assert.Empty(cutShort);
        Assert.Equal([Frame(64, 7)], next);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 0x00 })]
    [InlineData(new byte[] { 0x00, 0x00 })] // no headers
    [InlineData(new byte[] { 0x00, 0x10, 0x01 })] // one header announced, half of it there
    [InlineData(new byte[] { 0xFF, 0xF0, 0x00, 0x08, 0x01 })] // far more headers announced than bytes
    [InlineData(new byte[] { 0x00, 0x0D, 0x00, 0x08, 0x01 })] // a header length that is not whole headers
    public void A_malformed_payload_gives_nothing_and_does_not_throw(byte[] payload)
    {
        Assert.Empty(Read(new AacDepacketizer(), payload));
    }

    [Fact]
    public void Frames_that_claim_more_data_than_the_packet_holds_are_dropped()
    {
        byte[][] frames = Read(new AacDepacketizer(), Payload([100, 100], Frame(100, 1), Frame(40, 2)));

        Assert.Empty(frames);
    }

    [Fact]
    public void A_frame_of_size_zero_is_skipped()
    {
        byte[] frame = Frame(10, 4);

        byte[][] frames = Read(new AacDepacketizer(), Payload([0, 10], frame));

        Assert.Equal([frame], frames);
    }
}
