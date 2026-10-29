namespace Bullseye.Media.Audio;

/// <summary>
/// Encoded frames of silence, to fill a hole in a stream's audio without an encoder: decoders play them as zeros.
/// </summary>
public static class SilentFrames
{
    /// <summary>The global gain the silent channels carry; with no scale-factor bands it scales nothing.</summary>
    private const int GlobalGain = 100;

    private static readonly ReadOnlyMemory<byte> AacMono = BuildAac(1);
    private static readonly ReadOnlyMemory<byte> AacStereo = BuildAac(2);

    /// <summary>
    /// One AAC-LC raw data block (1,024 samples, no ADTS header) of silence for 1 or 2 channels: a single-channel or a
    /// channel-pair element whose channels code no spectral band (max_sfb 0), then the end element. Any sample rate.
    /// </summary>
    public static ReadOnlyMemory<byte> AacLc(int channels) => channels switch
    {
        1 => AacMono,
        2 => AacStereo,
        _ => throw new ArgumentOutOfRangeException(nameof(channels), channels, "The silent AAC frame is for 1 or 2 channels."),
    };

    /// <summary>
    /// <paramref name="samples"/> G.711 code words of silence: <c>0xD5</c> for <c>PCMA</c>,
    /// <c>0xFF</c> for <c>PCMU</c>.
    /// </summary>
    public static ReadOnlyMemory<byte> G711(string codec, int samples)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(samples);
        byte zero = global::Bullseye.Media.Audio.G711.Zero(codec);
        byte[] frame = new byte[samples];
        Array.Fill(frame, zero);
        return frame;
    }

    private static byte[] BuildAac(int channels)
    {
        // ISO/IEC 14496-3, raw_data_block: SCE (id 0) or CPE (id 1), instance tag 0, then ID_END (7), byte aligned.
        var writer = new BitWriter(stackalloc byte[16]);
        writer.Write(channels == 1 ? 0 : 1, 3);
        writer.Write(0, 4);
        if (channels == 2)
        {
            writer.Write(0, 1); // common_window: each channel has its own ics_info
        }

        for (int channel = 0; channel < channels; channel++)
        {
            // individual_channel_stream: global_gain, then ics_info for one long window with no bands, so no section,
            // scale-factor or spectral data follows; no pulse, TNS or gain-control data.
            writer.Write(GlobalGain, 8);
            writer.Write(0, 1); // ics_reserved_bit
            writer.Write(0, 2); // window_sequence: ONLY_LONG_SEQUENCE
            writer.Write(0, 1); // window_shape: sine
            writer.Write(0, 6); // max_sfb
            writer.Write(0, 1); // predictor_data_present
            writer.Write(0, 1); // pulse_data_present
            writer.Write(0, 1); // tns_data_present
            writer.Write(0, 1); // gain_control_data_present
        }

        writer.Write(7, 3);
        return writer.Written.ToArray();
    }

    private ref struct BitWriter(Span<byte> buffer)
    {
        private readonly Span<byte> buffer = buffer;
        private int bitCount;

        public readonly ReadOnlySpan<byte> Written => buffer[..((bitCount + 7) / 8)];

        public void Write(int value, int width)
        {
            for (int bit = width - 1; bit >= 0; bit--)
            {
                if (((value >> bit) & 1) != 0)
                {
                    buffer[bitCount / 8] |= (byte)(0x80 >> (bitCount % 8));
                }

                bitCount++;
            }
        }
    }
}
