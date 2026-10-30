using System.Reflection;
using Bullseye.Media.Audio;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Recording;

namespace Bullseye.Tests.Unit.Audio;

/// <summary>
/// Pins the silent frame each of the three places that make silence chose for a codec, rate and channel count, from
/// before that choice was made in one place: the recording's fill, the pass-through pipe and the silent view of a
/// recorded segment.
/// </summary>
public class SilenceCharacterizationTests
{
    public static TheoryData<string, int, int, int, byte[]> Frames => new()
    {
        // codec, rate, channels, samples a frame, the frame
        { "PCMA", 8000, 1, 160, Filled(160, 0xD5) },
        { "PCMU", 8000, 1, 160, Filled(160, 0xFF) },
        { "PCMA", 16000, 2, 320, Filled(640, 0xD5) },
        { "PCMU", 8000, 0, 160, Filled(160, 0xFF) },
        { "G726-16", 8000, 1, 160, SilentFrames.G726(2, 160).ToArray() },
        { "G726-24", 8000, 1, 160, SilentFrames.G726(3, 160).ToArray() },
        { "G726-32", 8000, 1, 160, SilentFrames.G726(4, 160).ToArray() },
        { "G726-40", 8000, 1, 160, SilentFrames.G726(5, 160).ToArray() },
        { "AAC", 16000, 1, 1024, SilentFrames.AacLc(1).ToArray() },
        { "AAC", 16000, 2, 1024, SilentFrames.AacLc(2).ToArray() },
        { "AAC", 16000, 0, 1024, SilentFrames.AacLc(1).ToArray() },
        { "OPUS", 48000, 1, 960, [0xF8, 0xFF, 0xFE] },
        { "OPUS", 48000, 2, 960, [0xFC, 0xFF, 0xFE] },
    };

    [Theory]
    [MemberData(nameof(Frames))]
    public void The_recording_fills_a_hole_with_the_codecs_frame(string codec, int rate, int channels, int samples, byte[] frame)
    {
        var fill = new AudioSilenceFill(new AudioFormat(codec, rate, channels, ReadOnlyMemory<byte>.Empty));

        Assert.Equal(samples, fill.FrameSamples);
        AudioUnit unit = Assert.Single(fill.Frames(0, (long)samples * MediaTime.ClockRate / rate, nearest: false));
        Assert.Equal(samples, unit.Samples);
        Assert.Equal(frame, unit.Data.ToArray());
    }

    [Theory]
    [InlineData("pcma", 8000, 1, 160, 0xD5)]
    [InlineData("pcmu", 8000, 1, 160, 0xFF)]
    public void The_recording_reads_a_g711_codec_without_regard_to_case(string codec, int rate, int channels, int samples, int zero)
    {
        var fill = new AudioSilenceFill(new AudioFormat(codec, rate, channels, ReadOnlyMemory<byte>.Empty));

        Assert.Equal(samples, fill.FrameSamples);
        Assert.Equal(Filled(samples, (byte)zero), Assert.Single(fill.Frames(0, (long)samples * MediaTime.ClockRate / rate, nearest: false)).Data.ToArray());
    }

    [Theory]
    [InlineData("aac", 16000, 1, 1024)]
    [InlineData("opus", 48000, 1, 960)]
    [InlineData("g726-032", 8000, 1, 160)]
    public void The_recording_reads_other_codecs_without_regard_to_case_too(string codec, int rate, int channels, int samples)
    {
        Assert.Equal(samples, new AudioSilenceFill(new AudioFormat(codec, rate, channels, ReadOnlyMemory<byte>.Empty)).FrameSamples);
    }

    [Theory]
    [InlineData("AAC", 3, "The silent AAC frame is for 1 or 2 channels.")]
    [InlineData("AAC", 6, "The silent AAC frame is for 1 or 2 channels.")]
    [InlineData("OPUS", 3, "The silent Opus packet is for 1 or 2 channels.")]
    [InlineData("OPUS", 6, "The silent Opus packet is for 1 or 2 channels.")]
    public void The_recording_refuses_aac_and_opus_beyond_stereo_as_the_frame_builders_do(string codec, int channels, string message)
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(() => new AudioSilenceFill(new AudioFormat(codec, codec == "OPUS" ? 48000 : 16000, channels, ReadOnlyMemory<byte>.Empty)));
        Assert.Equal("channels", error.ParamName);
        Assert.StartsWith(message, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("FLAC")]
    [InlineData("G726-48")]
    [InlineData("AAL2-G726-32")]
    [InlineData("")]
    public void The_recording_has_no_silence_for_another_codec(string codec)
    {
        var error = Assert.Throws<NotSupportedException>(() => new AudioSilenceFill(new AudioFormat(codec, 8000, 1, ReadOnlyMemory<byte>.Empty)));
        Assert.Equal($"There is no silent frame for {codec}.", error.Message);
    }

    [Theory]
    [MemberData(nameof(Frames))]
    public void The_pass_through_pipe_fills_with_the_codecs_frame(string codec, int rate, int channels, int samples, byte[] frame)
    {
        if (codec.StartsWith("G726", StringComparison.Ordinal))
        {
            Assert.False(PassThroughAudioPipe.CanPass(new AudioFormat(codec, rate, channels, ReadOnlyMemory<byte>.Empty)));
            return;
        }

        var pipe = new PassThroughAudioPipe(new AudioFormat(codec, rate, channels, ReadOnlyMemory<byte>.Empty));

        // Two and a half frames: a coded frame is not cut, the third G.711 one is.
        long until = ((long)samples * 5 / 2 * MediaTime.ClockRate / rate) + 1;
        IReadOnlyList<AudioUnit> units = pipe.Silence(new MediaTime(1000), new MediaTime(1000 + until));

        bool g711 = codec is "PCMA" or "PCMU";
        Assert.Equal(g711 ? 3 : 2, units.Count);
        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(samples, units[i].Samples);
            Assert.Equal(1000 + (i * (long)samples * MediaTime.ClockRate / rate), units[i].Time.Ticks);
            Assert.Equal(frame, units[i].Data.ToArray());
        }

        if (g711)
        {
            int perChannel = frame.Length / samples;
            Assert.Equal(samples / 2, units[2].Samples);
            Assert.Equal(frame.AsSpan(0, samples / 2 * perChannel).ToArray(), units[2].Data.ToArray());
        }
    }

    [Theory]
    [InlineData("AAC", 16000, 3)]
    [InlineData("AAC", 16000, 6)]
    [InlineData("OPUS", 48000, 3)]
    public void The_pass_through_pipe_makes_no_silence_for_aac_or_opus_beyond_stereo(string codec, int rate, int channels)
    {
        var pipe = new PassThroughAudioPipe(new AudioFormat(codec, rate, channels, ReadOnlyMemory<byte>.Empty));

        Assert.Empty(pipe.Silence(new MediaTime(0), new MediaTime(MediaTime.ClockRate)));
    }

    [Fact]
    public void The_pass_through_pipe_fills_g711_beyond_stereo()
    {
        var pipe = new PassThroughAudioPipe(new AudioFormat("PCMA", 8000, 3, ReadOnlyMemory<byte>.Empty));

        AudioUnit unit = Assert.Single(pipe.Silence(new MediaTime(0), new MediaTime(160 * MediaTime.ClockRate / 8000)));
        Assert.Equal(Filled(480, 0xD5), unit.Data.ToArray());
    }

    [Theory]
    [InlineData("PCMA", 40)]
    [InlineData("PCMU", 49)]
    public void The_pass_through_pipe_makes_no_g711_silence_below_50_hz(string codec, int rate)
    {
        var pipe = new PassThroughAudioPipe(new AudioFormat(codec, rate, 1, ReadOnlyMemory<byte>.Empty));

        Assert.Empty(pipe.Silence(new MediaTime(0), new MediaTime(MediaTime.ClockRate)));
    }

    [Theory]
    [InlineData("AAC", 16000, 1024)]
    [InlineData("AAC", 44100, 1024)]
    [InlineData("OPUS", 48000, 960)]
    [InlineData("PCMA", 8000, 160)]
    [InlineData("PCMU", 16000, 320)]
    [InlineData("PCMA", 44100, 882)]
    [InlineData("FLAC", 48000, 0)]
    [InlineData("aac", 16000, 0)]
    [InlineData("pcma", 8000, 0)]
    public void The_silent_view_of_a_segment_takes_the_codecs_frame_length(string codec, int rate, int samples)
    {
        Assert.Equal(samples, SilentViewFrameSamples(new AudioFormat(codec, rate, 1, ReadOnlyMemory<byte>.Empty)));
    }

    /// <summary>The frame length the silent view of a recorded segment asks its pipe for (a private choice of <see cref="SegmentViews"/>).</summary>
    private static int SilentViewFrameSamples(AudioFormat format)
    {
        MethodInfo method = typeof(SegmentViews).GetMethod("FrameSamples", BindingFlags.NonPublic | BindingFlags.Static)!;
        return (int)method.Invoke(null, [format])!;
    }

    private static byte[] Filled(int length, byte value)
    {
        byte[] bytes = new byte[length];
        Array.Fill(bytes, value);
        return bytes;
    }
}
