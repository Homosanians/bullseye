using Bullseye.Media.Audio;

namespace Bullseye.Tests.Unit.Audio;

public class ResamplerTests
{
    [Theory]
    [InlineData(8000, 48000, 1000)]
    [InlineData(8000, 16000, 1000)]
    [InlineData(48000, 8000, 1000)]
    [InlineData(44100, 48000, 440)]
    public void The_resampler_keeps_a_tone_and_its_phase_across_calls(int from, int to, double frequency)
    {
        short[] input = AudioRig.Tone(from, frequency, from, 10000);

        short[] whole = Run(new Resampler(from, to), input, [input.Length]);
        short[] pieces = Run(new Resampler(from, to), input, [1, 7, 159, 2, 480, 3]);

        // Fed in pieces, the stream comes out sample for sample as fed whole.
        Assert.Equal(whole, pieces);

        // Half a second in, well past the filter's start, over a whole number of the tone's cycles.
        int cycle = (int)Math.Round(to / frequency);
        int length = to / 4 / cycle * cycle;
        ReadOnlySpan<short> steady = whole.AsSpan(to / 2, length);
        double level = 10 * Math.Log10(Goertzel.Power(steady, to, frequency) / (10000.0 * 10000 / 2));
        Assert.True(Math.Abs(level) < 0.5, $"The tone is {level:F2} dB from its level.");
        Assert.True(AudioRig.SignalToNoise(steady, to, frequency) > 40, $"SNR {AudioRig.SignalToNoise(steady, to, frequency):F1} dB");
    }

    [Fact]
    public void Going_down_drops_a_tone_above_the_new_nyquist_frequency()
    {
        // 6 kHz at 48 kHz would fold to 2 kHz at 8 kHz without the low-pass.
        short[] input = AudioRig.Tone(48000, 6000, 48000, 10000);

        short[] output = Run(new Resampler(48000, 8000), input, [input.Length]);

        ReadOnlySpan<short> steady = output.AsSpan(4000, 2000);
        double folded = 10 * Math.Log10(Math.Max(Goertzel.Power(steady, 8000, 2000), 1e-9) / (10000.0 * 10000 / 2));
        Assert.True(folded < -40, $"The folded tone is at {folded:F1} dB.");
    }

    [Fact]
    public void An_output_shorter_than_the_input_gives_is_refused()
    {
        var resampler = new Resampler(8000, 48000);

        Assert.Throws<ArgumentException>(() => resampler.Process(new short[160], new short[100]));
    }

    private static short[] Run(Resampler resampler, short[] input, int[] lengths)
    {
        var output = new List<short>();
        short[] buffer = new short[resampler.MaxOutputFor(lengths.Max())];
        int offset = 0;
        for (int i = 0; offset < input.Length; i++)
        {
            int length = Math.Min(lengths[i % lengths.Length], input.Length - offset);
            int written = resampler.Process(input.AsSpan(offset, length), buffer);
            Assert.True(written <= resampler.MaxOutputFor(length));
            output.AddRange(buffer.AsSpan(0, written));
            offset += length;
        }

        return [.. output];
    }
}
