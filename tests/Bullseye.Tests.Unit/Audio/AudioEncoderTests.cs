using System.Buffers.Binary;
using Bullseye.Media.Audio;
using Concentus;

namespace Bullseye.Tests.Unit.Audio;

/// <summary>The Opus encoder Task 1 picked (Phase 1e, Task 8): Concentus, 20 ms frames, timed at 48 kHz.</summary>
public class AudioEncoderTests
{
    private static readonly int[] Pieces = [160, 100, 220, 37, 123];

    [Fact]
    public void The_encoder_turns_a_second_of_tone_into_frames_that_cover_the_second()
    {
        using var encoder = new OpusEncoderAdapter(8000, 1);
        short[] tone = AudioRig.Tone(8000, 1000, 8000, 8000);

        // In uneven pieces, as camera packets come: the encoder keeps what is short of a frame.
        var frames = new List<EncodedAudio>();
        int at = 0;
        foreach (int length in Enumerable.Repeat(Pieces, 30).SelectMany(lengths => lengths))
        {
            int take = Math.Min(length, tone.Length - at);
            frames.AddRange(encoder.Encode(tone.AsSpan(at, take)));
            at += take;
            if (at == tone.Length)
            {
                break;
            }
        }

        Assert.Equal(("opus", 48000, 1, 960), (encoder.Codec, encoder.SampleRate, encoder.Channels, encoder.FrameSamples));
        Assert.Equal(50, frames.Count);
        Assert.Equal(48000, frames.Sum(frame => frame.Samples));
        Assert.All(frames, frame => Assert.InRange(frame.Data.Length, 1, 1275));
        Assert.Empty(encoder.Flush());
    }

    [Fact]
    public void The_samples_short_of_a_frame_are_padded_out_by_a_flush()
    {
        using var encoder = new OpusEncoderAdapter(16000, 1);
        Assert.Empty(encoder.Encode(new short[100]));
        EncodedAudio last = Assert.Single(encoder.Flush());
        Assert.Equal(960, last.Samples);
        Assert.Empty(encoder.Flush());
    }

    [Fact]
    public void The_sample_entry_is_an_opus_head_whose_pre_skip_is_the_look_ahead_at_48_khz()
    {
        using var encoder = new OpusEncoderAdapter(8000, 2);
        ReadOnlySpan<byte> head = encoder.SampleEntryConfiguration.Span;

        Assert.Equal(19, head.Length);
        Assert.True(head.StartsWith("OpusHead"u8));
        Assert.Equal(2, head[9]);
        Assert.InRange(BinaryPrimitives.ReadUInt16LittleEndian(head[10..]), 1, 960);
        Assert.Equal(8000u, BinaryPrimitives.ReadUInt32LittleEndian(head[12..]));
        Assert.Equal(0, head[18]);
    }

    [Theory]
    [InlineData(11025)]
    [InlineData(44100)]
    public void A_rate_opus_does_not_encode_from_is_refused(int rate) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new OpusEncoderAdapter(rate, 1));

    [Fact]
    public void Decoded_frames_hold_the_tone()
    {
        using var encoder = new OpusEncoderAdapter(8000, 1);
        short[] tone = AudioRig.Tone(8000, 1000, 8000, 8000);
        IReadOnlyList<EncodedAudio> frames = encoder.Encode(tone);
        short[] pcm = Decode(frames);

        // The last half second, past the encoder's start.
        Assert.True(AudioRig.SignalToNoise(pcm.AsSpan(pcm.Length / 2), 48000, 1000) > 15, "The tone did not survive the encoder.");
    }

    /// <summary>Opus frames decoded at 48 kHz, mono, with Concentus.</summary>
    internal static short[] Decode(IEnumerable<EncodedAudio> frames) => Decode(frames.Select(frame => frame.Data));

    internal static short[] Decode(IEnumerable<ReadOnlyMemory<byte>> packets)
    {
        IOpusDecoder decoder = OpusCodecFactory.CreateDecoder(48000, 1);
        var pcm = new List<short>();
        short[] frame = new short[5760];
        foreach (ReadOnlyMemory<byte> packet in packets)
        {
            int samples = decoder.Decode(packet.Span, frame, frame.Length, false);
            pcm.AddRange(frame.AsSpan(0, samples));
        }

        (decoder as IDisposable)?.Dispose();
        return [.. pcm];
    }
}
