using Bullseye.Media.Audio;

namespace Bullseye.Tests.Unit.Audio;

public class SilentFramesTests
{
    [FfmpegOnPathTheory]
    [InlineData(1, 16000)]
    [InlineData(2, 48000)]
    public void The_aac_silent_frame_decodes_to_silence(int channels, int sampleRate)
    {
        const int Frames = 20;
        byte[] frame = SilentFrames.AacLc(channels).ToArray();
        byte[] stream = new byte[Frames * (7 + frame.Length)];
        for (int i = 0; i < Frames; i++)
        {
            int offset = i * (7 + frame.Length);
            WriteAdtsHeader(stream.AsSpan(offset, 7), frame.Length, sampleRate, channels);
            frame.CopyTo(stream, offset + 7);
        }

        short[] pcm = AudioRig.DecodeWithFfmpeg(stream, "-f", "aac");

        Assert.Equal(Frames * 1024, pcm.Length);
        Assert.All(pcm, sample => Assert.Equal(0, sample));
    }

    [Fact]
    public void The_aac_silent_frame_is_for_one_or_two_channels()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SilentFrames.AacLc(3));
    }

    [FfmpegOnPathTheory]
    [InlineData(AudioCodecs.Pcma, "alaw")]
    [InlineData(AudioCodecs.Pcmu, "mulaw")]
    public void The_g711_silent_frame_decodes_to_silence(string codec, string format)
    {
        byte[] frame = SilentFrames.G711(codec, 160).ToArray();

        short[] pcm = AudioRig.DecodeWithFfmpeg(frame, "-f", format, "-ar", "8000", "-ac", "1");

        // A-law has no zero level: its zero code is the smallest step, +8 of 32,768.
        Assert.Equal(160, pcm.Length);
        Assert.All(pcm, sample => Assert.InRange(sample, 0, 8));
    }

    /// <summary>An ADTS header (ISO/IEC 14496-3, 1.A.2.2) for one AAC-LC raw data block, without CRC.</summary>
    private static void WriteAdtsHeader(Span<byte> header, int payloadLength, int sampleRate, int channels)
    {
        int frequencyIndex = Array.IndexOf([96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350], sampleRate);
        int length = payloadLength + 7;
        header[0] = 0xFF;
        header[1] = 0xF1; // MPEG-4, layer 0, no CRC
        header[2] = (byte)((1 << 6) | (frequencyIndex << 2) | (channels >> 2)); // profile LC (object type 2, minus 1)
        header[3] = (byte)(((channels & 3) << 6) | (length >> 11));
        header[4] = (byte)((length >> 3) & 0xFF);
        header[5] = (byte)(((length & 7) << 5) | 0x1F); // buffer fullness 0x7FF: variable rate
        header[6] = 0xFC; // one raw data block
    }
}
