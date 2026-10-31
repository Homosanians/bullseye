using Bullseye.Media.Audio;

namespace Bullseye.Tests.Unit.Audio;

/// <summary>
/// The decoder against tones made by another implementation: CameraSim's ffmpeg encoded one second of 1 kHz at 8 kHz
/// (amplitude 1/8 of full scale) at each rate, packed as RFC 3551 (<c>g726le</c>). Audio/Fixtures/README.md has the command.
/// </summary>
public class G726DecoderTests
{
    private const int Rate = 8000;
    private const double Frequency = 1000;

    /// <summary>lavfi's sine: 1/8 of full scale.</summary>
    private const double SourceAmplitude = 32767 / 8.0;

    /// <summary>The first 100 ms, while the step size adapts, are left out of the measurements.</summary>
    private const int Settle = 800;

    [Fact]
    public void A_g726_32_tone_from_ffmpeg_decodes_to_the_same_tone()
    {
        short[] pcm = DecodeFixture(4);
        ReadOnlySpan<short> steady = pcm.AsSpan(Settle);

        Assert.Equal(Rate, pcm.Length);
        Assert.True(AudioRig.SignalToNoise(steady, Rate, Frequency) > 20, Describe(steady));
        AssertSourceLevel(steady);
    }

    [Theory]
    // A few dB under what this decoder measures (19.4, 26.5 and 36.0 dB). ffmpeg's encoder departs from the
    // Recommendation in two places: its step size floors (YL + DIF·AL) >> 6, and at 40 kbit/s its zero predictor leaks
    // by 2^-8, not 2^-9. With those two changes this decoder gives ffmpeg's own decode exactly, at every rate. The first
    // costs a dB or two here; the second makes ffmpeg's 40 kbit/s stream drift from any decoder that follows the
    // Recommendation (17 dB, 4.6 dB loud), so that fixture only checks the 5-bit packing, in the test below.
    [InlineData(2, 16)]
    [InlineData(3, 23)]
    [InlineData(4, 32)]
    public void A_g726_tone_from_ffmpeg_decodes_to_the_same_tone_at_each_rate(int bits, double leastSignalToNoise)
    {
        short[] pcm = DecodeFixture(bits);
        ReadOnlySpan<short> steady = pcm.AsSpan(Settle);

        Assert.Equal(Rate, pcm.Length);
        Assert.True(AudioRig.SignalToNoise(steady, Rate, Frequency) > leastSignalToNoise, Describe(steady));
        AssertSourceLevel(steady);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Decoding_in_pieces_gives_the_samples_of_decoding_whole(int bits)
    {
        byte[] packed = File.ReadAllBytes(Fixture(bits));
        short[] whole = DecodeFixture(bits);

        // Odd lengths cut the 3- and 5-bit code words in the middle.
        var decoder = new G726Decoder(bits);
        short[] pieces = new short[whole.Length];
        int offset = 0;
        int written = 0;
        int[] lengths = [1, 7, 2, 159, 13, 1];
        for (int i = 0; offset < packed.Length; i++)
        {
            int length = Math.Min(lengths[i % lengths.Length], packed.Length - offset);
            written += decoder.Decode(packed.AsSpan(offset, length), pieces.AsSpan(written));
            offset += length;
        }

        Assert.Equal(whole.Length, written);
        Assert.Equal(whole, pieces);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    public void Code_words_of_other_than_2_to_5_bits_are_refused(int bits)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new G726Decoder(bits));
    }

    private static string Fixture(int bits) => AudioRig.Fixture($"tone-1khz-{bits * 8}.g726");

    private static short[] DecodeFixture(int bits)
    {
        byte[] packed = File.ReadAllBytes(Fixture(bits));
        var decoder = new G726Decoder(bits);
        short[] pcm = new short[decoder.SamplesFor(packed.Length)];
        int written = decoder.Decode(packed, pcm);
        return pcm[..written];
    }

    private static void AssertSourceLevel(ReadOnlySpan<short> steady)
    {
        double level = 10 * Math.Log10(Goertzel.Power(steady, Rate, Frequency) / (SourceAmplitude * SourceAmplitude / 2));
        Assert.True(Math.Abs(level) < 1, $"The tone is {level:F2} dB from the source's level.");
    }

    private static string Describe(ReadOnlySpan<short> steady) =>
        $"SNR {AudioRig.SignalToNoise(steady, Rate, Frequency):F2} dB";
}
