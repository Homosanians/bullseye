using System.Buffers.Binary;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// Takes Opus packets out of RTP payloads as RFC 7587 sends them: one Opus packet per RTP packet, nothing
/// around it, at an RTP clock of 48 kHz whatever rate the camera encoded at. An Opus packet may hold up to
/// 120 ms of audio in several frames; its first byte (the TOC, RFC 6716 section 3.1) says how many samples.
/// </summary>
public static class OpusDepacketizer
{
    /// <summary>The RTP clock rate and decoded sample rate of every Opus stream (RFC 7587).</summary>
    public const int SampleRate = 48000;

    /// <summary>The most audio one Opus packet may hold: 120 ms at 48 kHz (RFC 6716 section 3.2.5).</summary>
    public const int MaxPacketSamples = 5760;

    private const int HeadLength = 19;

    /// <summary>
    /// Returns the packet a payload holds, or null when its TOC does not describe a packet that can be: empty,
    /// a frame count of zero, or more than 120 ms. Never throws.
    /// </summary>
    public static byte[]? Read(ReadOnlySpan<byte> payload) => SamplesIn(payload) > 0 ? payload.ToArray() : null;

    /// <summary>How many samples at 48 kHz an Opus packet holds, from its TOC byte; 0 for one that cannot be.</summary>
    public static int SamplesIn(ReadOnlySpan<byte> packet)
    {
        if (packet.IsEmpty)
        {
            return 0;
        }

        byte toc = packet[0];
        int frames;
        switch (toc & 0x3)
        {
            case 0:
                frames = 1;
                break;
            case 1:
            case 2:
                frames = 2;
                break;
            default:
                // Code 3: the frame count is in the low six bits of the second byte.
                if (packet.Length < 2)
                {
                    return 0;
                }

                frames = packet[1] & 0x3F;
                break;
        }

        int samples = frames * FrameSamples(toc >> 3);
        return samples is > 0 and <= MaxPacketSamples ? samples : 0;
    }

    /// <summary>
    /// The Opus identification header (RFC 7845 section 5.1) for a stream received over RTP, which carries
    /// none: version 1, the channel count, a pre-skip of 0 (the stream is joined where it is, so there is no
    /// encoder start to skip), an input rate of 48 kHz, no gain and channel mapping family 0 (one or two channels).
    /// </summary>
    public static byte[] Head(int channels)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(channels, 2);
        var head = new byte[HeadLength];
        "OpusHead"u8.CopyTo(head);
        head[8] = 1;
        head[9] = (byte)channels;
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(10), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(12), SampleRate);
        BinaryPrimitives.WriteInt16LittleEndian(head.AsSpan(16), 0);
        head[18] = 0;
        return head;
    }

    /// <summary>The length of one frame at 48 kHz for a TOC configuration (RFC 6716 table 2).</summary>
    private static int FrameSamples(int configuration) => configuration switch
    {
        // SILK only: 10, 20, 40 and 60 ms.
        < 12 => (configuration % 4) switch { 0 => 480, 1 => 960, 2 => 1920, _ => 2880 },

        // Hybrid: 10 and 20 ms.
        < 16 => configuration % 2 == 0 ? 480 : 960,

        // CELT only: 2.5, 5, 10 and 20 ms.
        _ => (configuration % 4) switch { 0 => 120, 1 => 240, 2 => 480, _ => 960 },
    };
}
