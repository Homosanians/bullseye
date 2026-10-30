using System.Buffers.Binary;
using Bullseye.Media.Host.Talk;

namespace Bullseye.Tests.Unit.Host;

/// <summary>What a browser sends on the talk socket in the talk tests: 20 ms frames of a 1 kHz tone, 16 kHz mono 16-bit little-endian PCM.</summary>
internal static class TalkTone
{
    /// <summary>The tone's amplitude; its 1 kHz power is half its square.</summary>
    public const double Amplitude = 8000;

    /// <summary>The power a speaker should hear, within a fifth either way.</summary>
    public const double Power = Amplitude * Amplitude / 2;

    /// <summary><paramref name="count"/> frames of the tone, in order.</summary>
    public static IReadOnlyList<byte[]> Frames(int count)
    {
        var frames = new List<byte[]>(count);
        for (int frame = 0; frame < count; frame++)
        {
            byte[] pcm = new byte[TalkEncoder.FrameBytes];
            for (int i = 0; i < TalkEncoder.FrameSamples; i++)
            {
                int sample = (frame * TalkEncoder.FrameSamples) + i;
                BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(2 * i), (short)Math.Round(Amplitude * Math.Sin(2 * Math.PI * 1000 * sample / TalkEncoder.InputRate)));
            }

            frames.Add(pcm);
        }

        return frames;
    }
}
