using Bullseye.Media.Audio;

namespace Bullseye.Tests.Unit.Audio;

public class GoertzelTests
{
    [Fact]
    public void The_power_of_a_tone_at_its_frequency_is_its_mean_square()
    {
        short[] pcm = AudioRig.Tone(8000, 1000, 800, 8000, phase: 0.3);

        Assert.Equal(8000.0 * 8000 / 2, Goertzel.Power(pcm, 8000, 1000), 8000.0 * 8000 / 2 * 0.001);
    }

    [Fact]
    public void A_tone_has_almost_no_power_at_another_frequency()
    {
        short[] pcm = AudioRig.Tone(8000, 1000, 800, 8000);

        Assert.True(Goertzel.Power(pcm, 8000, 2000) < 8000.0 * 8000 / 2 * 1e-6);
    }
}
