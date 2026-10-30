using Bullseye.Media.Domain;

namespace Bullseye.Media.Audio;

/// <summary>One encoded frame of silence and the samples it lasts.</summary>
public readonly record struct SilentFrame(int Samples, ReadOnlyMemory<byte> Data);

/// <summary>
/// Encoded frames of silence, to fill a hole in a stream's audio without an encoder: decoders play them as zeros.
/// </summary>
public static class SilentFrames
{
    /// <summary>The samples one silent AAC-LC frame lasts.</summary>
    public const int AacSamples = 1024;

    /// <summary>The samples one silent G.726 frame lasts: 20 ms at 8 kHz, a whole number of octets at every rate.</summary>
    public const int G726Samples = 160;

    /// <summary>
    /// The samples one silent frame of a codec lasts (D9), the codec named as <see cref="AudioFormat.Codec"/> names it and
    /// compared exactly: AAC-LC's <see cref="AacSamples"/>, Opus's <see cref="OpusSamples"/> (20 ms at 48 kHz), 20 ms of
    /// G.711 at <paramref name="sampleRate"/>, G.726's <see cref="G726Samples"/>; 0 for any other codec. A G.726 rate is
    /// read as <see cref="G726Names.Parse"/> reads it.
    /// </summary>
    public static int SamplesOf(string codec, int sampleRate) => codec switch
    {
        AudioCodecs.Aac => AacSamples,
        AudioCodecs.Opus => OpusSamples,
        AudioCodecs.Pcma or AudioCodecs.Pcmu => Math.Max(0, sampleRate / 50),
        _ when G726Names.Parse(codec) > 0 => G726Samples,
        _ => 0,
    };

    /// <summary>
    /// The silent frame of a codec at a rate and channel count (D9), as <see cref="SamplesOf"/> names the codec and times
    /// the frame: <see cref="AacLc"/>, <see cref="Opus"/>, <see cref="G711"/> or <see cref="G726"/>. Null for a codec
    /// without one. A channel count below 1 counts as 1.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">AAC or Opus for more than two channels.</exception>
    public static SilentFrame? For(string codec, int sampleRate, int channels)
    {
        ArgumentNullException.ThrowIfNull(codec);
        int samples = SamplesOf(codec, sampleRate);
        channels = Math.Max(1, channels);
        return codec switch
        {
            AudioCodecs.Aac => new SilentFrame(samples, AacLc(channels)),
            AudioCodecs.Opus => new SilentFrame(samples, Opus(channels)),
            AudioCodecs.Pcma or AudioCodecs.Pcmu => new SilentFrame(samples, G711(codec, samples * channels)),
            _ when samples > 0 => new SilentFrame(samples, G726(G726Names.Parse(codec), samples)),
            _ => null,
        };
    }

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

    /// <summary>The samples one silent Opus packet lasts: 20 ms at 48 kHz.</summary>
    public const int OpusSamples = 960;

    // TOC 0xF8: CELT-only, fullband, 20 ms (config 31), mono, one frame (code 0); 0xFC is the same in stereo. The two bytes
    // after it are the frame encoders send for digital silence.
    private static readonly ReadOnlyMemory<byte> OpusMono = new byte[] { 0xF8, 0xFF, 0xFE };
    private static readonly ReadOnlyMemory<byte> OpusStereo = new byte[] { 0xFC, 0xFF, 0xFE };

    /// <summary>One Opus packet of silence, 20 ms (<see cref="OpusSamples"/> at 48 kHz), for 1 or 2 channels.</summary>
    public static ReadOnlyMemory<byte> Opus(int channels) => channels switch
    {
        1 => OpusMono,
        2 => OpusStereo,
        _ => throw new ArgumentOutOfRangeException(nameof(channels), channels, "The silent Opus packet is for 1 or 2 channels."),
    };

    /// <summary>
    /// <paramref name="samples"/> G.726 code words of silence at <paramref name="bitsPerSample"/> bits a word (2 to 5: 16 to
    /// 40 kbit/s), in RFC 3551 packing. At 24, 32 and 40 kbit/s every word is 0, the code of a zero difference, so the
    /// decoder's prediction decays to silence. 16 kbit/s has no zero code: the words are its two smallest steps, 0 (up)
    /// and 3 (down), in the run 3, 0, 0, 3, 3, 3, 0 from each frame's start, the one that keeps the decoder's adaptive
    /// predictor quietest (about -67 dBFS, measured with <see cref="G726Decoder"/>; a plain alternation rings at -22 dBFS).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Bits other than 2 to 5, or samples that do not fill whole octets.</exception>
    public static ReadOnlyMemory<byte> G726(int bitsPerSample, int samples)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bitsPerSample, 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bitsPerSample, 5);
        ArgumentOutOfRangeException.ThrowIfNegative(samples);
        if (samples * bitsPerSample % 8 != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(samples), samples, "The code words must fill whole octets.");
        }

        byte[] frame = new byte[samples * bitsPerSample / 8];
        if (bitsPerSample == 2)
        {
            // Four words an octet, the first in the low bits (RFC 3551).
            ReadOnlySpan<byte> run = [3, 0, 0, 3, 3, 3, 0];
            for (int i = 0; i < samples; i++)
            {
                frame[i / 4] |= (byte)(run[i % run.Length] << (2 * (i % 4)));
            }
        }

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
