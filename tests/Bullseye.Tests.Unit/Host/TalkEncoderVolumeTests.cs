using System.Buffers.Binary;
using Bullseye.Media.Host.Talk;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// <c>audio.talk_volume</c> in the encoder: the voice scaled to the camera's speaker, and the loudest peaks softened. L16 at 16 kHz is
/// used to read the samples as they leave, with no resampling and no G.711 steps in the way.
/// </summary>
public sealed class TalkEncoderVolumeTests
{
    [Theory]
    [InlineData(100, 8000)]
    [InlineData(50, 4000)]
    [InlineData(25, 2000)]
    public void A_quiet_voice_is_scaled_by_the_volume(double volume, int expected)
    {
        short[] samples = EncodeConstant(8000, volume);

        Assert.All(samples, sample => Assert.InRange(sample, expected - 1, expected + 1));
    }

    [Fact]
    public void Without_a_volume_the_voice_is_sent_as_captured()
    {
        var encoder = new TalkEncoder("L16", TalkEncoder.InputRate);

        Assert.All(Decode(encoder.Encode(Frame(-12000)))[1..], sample => Assert.Equal(-12000, sample));
    }

    [Theory]
    [InlineData(20000)]
    [InlineData(32767)]
    [InlineData(-32768)]
    public void A_peak_above_half_scale_is_softened_and_keeps_its_sign(int input)
    {
        short output = EncodeConstant((short)input, 100)[0];

        Assert.Equal(Math.Sign(input), Math.Sign(output));
        Assert.InRange(Math.Abs((int)output), TalkEncoder.PeakKnee + 1, Math.Abs(input) - 1);
    }

    [Fact]
    public void Louder_peaks_stay_louder_after_softening()
    {
        short[] levels = [.. new short[] { 16000, 20000, 26000, 32767 }.Select(input => EncodeConstant(input, 100)[0])];

        Assert.Equal(levels.Order(), levels);
        Assert.Equal(levels.Length, levels.Distinct().Count());
    }

    [Fact]
    public void Half_volume_never_reaches_the_knee_so_a_full_scale_voice_is_only_halved()
    {
        short output = EncodeConstant(32767, 50)[0];

        Assert.InRange(output, 16382, 16384);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    [InlineData(double.NaN)]
    public void A_volume_outside_1_to_100_is_refused(double volume) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new TalkEncoder("PCMA", 8000, volume));

    /// <summary>One frame of <paramref name="value"/>, past the first output sample (the frame before's last, silence).</summary>
    private static short[] EncodeConstant(short value, double volume) =>
        Decode(new TalkEncoder("L16", TalkEncoder.InputRate, volume).Encode(Frame(value)))[1..];

    private static byte[] Frame(short value)
    {
        byte[] pcm = new byte[TalkEncoder.FrameBytes];
        for (int i = 0; i < TalkEncoder.FrameSamples; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(2 * i), value);
        }

        return pcm;
    }

    private static short[] Decode(byte[] l16)
    {
        short[] samples = new short[l16.Length / 2];
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = BinaryPrimitives.ReadInt16BigEndian(l16.AsSpan(2 * i));
        }

        return samples;
    }
}
