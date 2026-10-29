using Bullseye.Media.Audio;

namespace Bullseye.Tests.Unit.Audio;

public class G711Tests
{
    // The decoded levels at the segment edges: G.711's tables 1 and 2, scaled from 13 and 14 bits to 16.
    [Theory]
    [InlineData(AudioCodecs.Pcma, 0xD5, 8)] // segment 0, step 0: the zero code
    [InlineData(AudioCodecs.Pcma, 0x55, -8)]
    [InlineData(AudioCodecs.Pcma, 0xDA, 248)] // segment 0, step 15
    [InlineData(AudioCodecs.Pcma, 0xC5, 264)] // segment 1, step 0
    [InlineData(AudioCodecs.Pcma, 0xF5, 528)] // segment 2, step 0
    [InlineData(AudioCodecs.Pcma, 0xA5, 16896)] // segment 7, step 0
    [InlineData(AudioCodecs.Pcma, 0xAA, 32256)] // segment 7, step 15: the top
    [InlineData(AudioCodecs.Pcma, 0x2A, -32256)]
    [InlineData(AudioCodecs.Pcmu, 0xFF, 0)] // segment 0, step 0: the zero code
    [InlineData(AudioCodecs.Pcmu, 0x7F, 0)]
    [InlineData(AudioCodecs.Pcmu, 0xF0, 120)] // segment 0, step 15
    [InlineData(AudioCodecs.Pcmu, 0xEF, 132)] // segment 1, step 0
    [InlineData(AudioCodecs.Pcmu, 0xE0, 372)] // segment 1, step 15
    [InlineData(AudioCodecs.Pcmu, 0x8F, 16764)] // segment 7, step 0
    [InlineData(AudioCodecs.Pcmu, 0x80, 32124)] // segment 7, step 15: the top
    [InlineData(AudioCodecs.Pcmu, 0x00, -32124)]
    public void A_law_and_mu_law_decode_the_itu_reference_values(string codec, byte code, short expected)
    {
        Assert.Equal(expected, codec == AudioCodecs.Pcma ? G711.DecodeALaw(code) : G711.DecodeMuLaw(code));
    }

    [Theory]
    [InlineData(AudioCodecs.Pcma)]
    [InlineData(AudioCodecs.Pcmu)]
    public void Encoding_then_decoding_g711_stays_within_one_step(string codec)
    {
        // The step around a sample is the gap between the two decoded levels either side of it.
        short[] codes = new short[256];
        byte[] all = Enumerable.Range(0, 256).Select(code => (byte)code).ToArray();
        G711.Decode(codec, all, codes);
        int[] levels = codes.Select(level => (int)level).Distinct().Order().ToArray();

        short[] samples = Enumerable.Range(short.MinValue, 65536).Select(sample => (short)sample).ToArray();
        byte[] encoded = new byte[samples.Length];
        short[] decoded = new short[samples.Length];
        G711.Encode(codec, samples, encoded);
        G711.Decode(codec, encoded, decoded);

        for (int i = 0; i < samples.Length; i++)
        {
            int above = Array.FindIndex(levels, level => level >= samples[i]);
            int index = above == -1 ? levels.Length - 1 : Math.Max(above, 1);
            int step = levels[index] - levels[index - 1];
            Assert.True(Math.Abs(decoded[i] - samples[i]) <= step, $"{codec} {samples[i]} came back as {decoded[i]}, more than the step of {step}.");
        }
    }

    [Theory]
    [InlineData(AudioCodecs.Pcma, 0xD5)]
    [InlineData(AudioCodecs.Pcmu, 0xFF)]
    public void A_zero_sample_encodes_as_the_codec_zero_code(string codec, byte zero)
    {
        Assert.Equal(zero, G711.Zero(codec));
        Assert.Equal(zero, codec == AudioCodecs.Pcma ? G711.EncodeALaw(0) : G711.EncodeMuLaw(0));
    }

    [Fact]
    public void An_unknown_codec_is_refused()
    {
        Assert.Throws<ArgumentException>(() => G711.Decode("AAC", new byte[1], new short[1]));
    }

    [FfmpegOnPathTheory]
    [InlineData(AudioCodecs.Pcma, "alaw")]
    [InlineData(AudioCodecs.Pcmu, "mulaw")]
    public void Every_g711_code_decodes_as_ffmpeg_decodes_it(string codec, string format)
    {
        byte[] all = Enumerable.Range(0, 256).Select(code => (byte)code).ToArray();
        short[] ours = new short[256];
        G711.Decode(codec, all, ours);

        short[] theirs = AudioRig.DecodeWithFfmpeg(all, "-f", format, "-ar", "8000", "-ac", "1");

        Assert.Equal(theirs, ours);
    }
}
