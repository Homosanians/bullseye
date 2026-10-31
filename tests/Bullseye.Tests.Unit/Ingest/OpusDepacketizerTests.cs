using System.Buffers.Binary;
using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Unit.Ingest;

public class OpusDepacketizerTests
{
    /// <summary>A TOC byte: configuration (0 to 31), stereo flag, frame count code (0 to 3).</summary>
    private static byte Toc(int configuration, int code) => (byte)((configuration << 3) | code);

    [Theory]
    [InlineData(1, 0, 960)] // SILK 20 ms, one frame
    [InlineData(3, 0, 2880)] // SILK 60 ms
    [InlineData(13, 0, 960)] // hybrid 20 ms
    [InlineData(16, 0, 120)] // CELT 2.5 ms
    [InlineData(31, 0, 960)] // CELT 20 ms
    [InlineData(31, 1, 1920)] // two frames of the same size
    [InlineData(31, 2, 1920)] // two frames of different sizes
    public void A_packet_is_as_long_as_its_toc_says(int configuration, int code, int samples)
    {
        byte[] packet = [Toc(configuration, code), 1, 2, 3, 4];

        Assert.Equal(samples, OpusDepacketizer.SamplesIn(packet));
        Assert.Equal(packet, OpusDepacketizer.Read(packet));
    }

    [Fact]
    public void A_code_3_packet_takes_its_frame_count_from_its_second_byte()
    {
        // CELT 20 ms, three frames: 60 ms.
        byte[] packet = [Toc(31, 3), 3, 0, 0];

        Assert.Equal(2880, OpusDepacketizer.SamplesIn(packet));
    }

    [Theory]
    [InlineData(new byte[0])] // empty
    [InlineData(new byte[] { (31 << 3) | 3 })] // code 3 without its count byte
    [InlineData(new byte[] { (31 << 3) | 3, 0 })] // no frames
    [InlineData(new byte[] { (3 << 3) | 3, 3 })] // three frames of 60 ms: more than 120 ms
    public void A_packet_that_cannot_be_is_dropped(byte[] packet)
    {
        Assert.Equal(0, OpusDepacketizer.SamplesIn(packet));
        Assert.Null(OpusDepacketizer.Read(packet));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void The_head_is_an_rfc_7845_identification_header_with_the_channels(int channels)
    {
        byte[] head = OpusDepacketizer.Head(channels);

        Assert.Equal(19, head.Length);
        Assert.Equal("OpusHead"u8.ToArray(), head[..8]);
        Assert.Equal(1, head[8]);
        Assert.Equal(channels, head[9]);
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(10)));
        Assert.Equal(48000u, BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(12)));
        Assert.Equal(0, head[18]);
    }
}
