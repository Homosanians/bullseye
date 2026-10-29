using Bullseye.Media.Audio;

namespace Bullseye.Tests.Unit.Audio;

public class AudioCodecsTests
{
    private static readonly HashSet<string> PlaysAacAndOpus = new(StringComparer.Ordinal) { AudioCodecs.Aac, AudioCodecs.Opus };

    [Fact]
    public void Target_for_aac_on_a_browser_that_plays_aac_is_pass()
    {
        Assert.Equal(AudioCodecs.Aac, AudioCodecs.TargetFor(AudioCodecs.Aac, PlaysAacAndOpus, AudioCodecs.Opus));
    }

    [Theory]
    [InlineData(AudioCodecs.Pcma)]
    [InlineData(AudioCodecs.Pcmu)]
    [InlineData("G726-32")]
    public void Target_for_pcma_is_the_transcode_target(string cameraCodec)
    {
        Assert.Equal(AudioCodecs.Opus, AudioCodecs.TargetFor(cameraCodec, PlaysAacAndOpus, AudioCodecs.Opus));
    }

    [Fact]
    public void Target_for_a_codec_the_browser_plays_under_another_case_is_pass()
    {
        Assert.Equal("aac", AudioCodecs.TargetFor("aac", PlaysAacAndOpus, AudioCodecs.Opus));
    }

    [Fact]
    public void Target_for_aac_on_a_browser_that_plays_only_opus_is_the_transcode_target()
    {
        Assert.Equal(AudioCodecs.Opus, AudioCodecs.TargetFor(AudioCodecs.Aac, new HashSet<string> { AudioCodecs.Opus }, AudioCodecs.Opus));
    }
}
