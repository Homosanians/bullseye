using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Unit.Ingest;

public class G726DepacketizerTests
{
    [Theory]
    [InlineData("G726-16", 2)]
    [InlineData("G726-24", 3)]
    [InlineData("G726-32", 4)]
    [InlineData("g726-40", 5)]
    [InlineData("G726-48", 0)]
    [InlineData("AAL2-G726-32", 0)]
    [InlineData("PCMA", 0)]
    public void The_bits_per_sample_follow_from_the_bit_rate(string codec, int bits)
    {
        Assert.Equal(bits, G726Names.Parse(codec));
    }

    [Theory]
    [InlineData(2, 40, 160)] // 20 ms at 16 kbit/s
    [InlineData(3, 60, 160)] // 20 ms at 24 kbit/s
    [InlineData(4, 80, 160)] // 20 ms at 32 kbit/s
    [InlineData(5, 100, 160)] // 20 ms at 40 kbit/s
    [InlineData(4, 1, 2)]
    public void A_packet_holds_eight_bits_a_byte_of_code_words(int bits, int bytes, int samples)
    {
        byte[] payload = [.. Enumerable.Range(0, bytes).Select(i => (byte)i)];

        Assert.Equal(samples, G726Depacketizer.SamplesIn(bits, bytes));
        Assert.Equal(payload, G726Depacketizer.Read(bits, payload));
    }

    [Theory]
    [InlineData(3, 4)] // 24 kbit/s comes in groups of 3 bytes
    [InlineData(5, 7)] // 40 kbit/s in groups of 5
    [InlineData(4, 0)]
    public void A_packet_that_is_not_whole_code_words_is_dropped(int bits, int bytes)
    {
        Assert.Equal(0, G726Depacketizer.SamplesIn(bits, bytes));
        Assert.Null(G726Depacketizer.Read(bits, new byte[bytes]));
    }
}
