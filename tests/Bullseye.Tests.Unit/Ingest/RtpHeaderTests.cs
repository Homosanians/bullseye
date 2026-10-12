using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>The fixed RTP header of RFC 3550 and the three things that can move the payload.</summary>
public sealed class RtpHeaderTests
{
    private static readonly byte[] Plain = [0x80, 0xE0, 0x12, 0x34, 0x00, 0x01, 0x5F, 0x90, 1, 2, 3, 4];

    [Fact]
    public void The_fields_of_a_plain_packet_are_read()
    {
        bool read = RtpHeader.TryRead([.. Plain, 9, 8, 7], out RtpHeader header);

        Assert.True(read);
        Assert.Equal(96, header.PayloadType);
        Assert.True(header.Marker);
        Assert.Equal(0x1234, header.SequenceNumber);
        Assert.Equal(90_000u, header.Timestamp);
        Assert.Equal([9, 8, 7], header.Payload.ToArray());
    }

    [Fact]
    public void A_packet_with_only_its_header_has_an_empty_payload()
    {
        Assert.True(RtpHeader.TryRead(Plain, out RtpHeader header));
        Assert.True(header.Payload.IsEmpty);
    }

    [Fact]
    public void Contributing_sources_an_extension_and_padding_are_all_stepped_over()
    {
        byte[] packet =
        [
            0xB2, 0x60, 0, 1, 0, 0, 0, 2, 1, 2, 3, 4,
            0xC1, 0xC1, 0xC1, 0xC1, 0xC2, 0xC2, 0xC2, 0xC2, // two contributing sources
            0xBE, 0xDE, 0, 1, 0xE1, 0xE1, 0xE1, 0xE1, // an extension of one word
            5, 6, 7,
            0, 0, 3, // three bytes of padding, the last one says so
        ];

        Assert.True(RtpHeader.TryRead(packet, out RtpHeader header));

        Assert.False(header.Marker);
        Assert.Equal([5, 6, 7], header.Payload.ToArray());
    }

    [Theory]
    [InlineData(new byte[] { })]
    [InlineData(new byte[] { 0x80, 0x60, 0, 1, 0, 0, 0, 2, 1, 2, 3 })] // one byte short
    [InlineData(new byte[] { 0x40, 0x60, 0, 1, 0, 0, 0, 2, 1, 2, 3, 4, 9 })] // version 1
    [InlineData(new byte[] { 0x9F, 0x60, 0, 1, 0, 0, 0, 2, 1, 2, 3, 4, 9, 9 })] // 15 sources and an extension in 14 bytes
    [InlineData(new byte[] { 0x81, 0x60, 0, 1, 0, 0, 0, 2, 1, 2, 3, 4, 9, 9, 9 })] // a source cut short
    [InlineData(new byte[] { 0x90, 0x60, 0, 1, 0, 0, 0, 2, 1, 2, 3, 4, 0xBE, 0xDE, 0 })] // an extension header cut short
    [InlineData(new byte[] { 0x90, 0x60, 0, 1, 0, 0, 0, 2, 1, 2, 3, 4, 0xBE, 0xDE, 0xFF, 0xFF, 1, 2, 3, 4 })] // an extension longer than the packet
    [InlineData(new byte[] { 0xA0, 0x60, 0, 1, 0, 0, 0, 2, 1, 2, 3, 4 })] // padding with no byte to say how much
    [InlineData(new byte[] { 0xA0, 0x60, 0, 1, 0, 0, 0, 2, 1, 2, 3, 4, 9, 9, 200 })] // more padding than packet
    [InlineData(new byte[] { 0xA0, 0x60, 0, 1, 0, 0, 0, 2, 1, 2, 3, 4, 9, 9, 0 })] // padding of nothing
    public void A_header_that_does_not_fit_its_packet_is_refused(byte[] packet)
    {
        Assert.False(RtpHeader.TryRead(packet, out RtpHeader header));
        Assert.True(header.Payload.IsEmpty);
    }

    [Fact]
    public void Random_bytes_never_throw_and_a_payload_always_lies_inside_its_packet()
    {
        var random = new Random(20261012);
        byte[] buffer = new byte[96];
        int read = 0;

        for (int i = 0; i < 200_000; i++)
        {
            Span<byte> packet = buffer.AsSpan(0, random.Next(0, buffer.Length + 1));
            random.NextBytes(packet);
            if (packet.Length > 0 && i % 2 == 0)
            {
                packet[0] = (byte)(0x80 | (packet[0] & 0x3F));
            }

            if (RtpHeader.TryRead(packet, out RtpHeader header) && !header.Payload.IsEmpty)
            {
                read++;
                Assert.True(((ReadOnlySpan<byte>)packet).Overlaps(header.Payload, out int offset));
                Assert.InRange(offset, 12, packet.Length - header.Payload.Length);
            }
        }

        Assert.InRange(read, 10_000, 200_000);
    }
}
