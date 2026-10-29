namespace Bullseye.Media.Audio;

/// <summary>
/// ITU-T G.711 A-law (<c>PCMA</c>) and µ-law (<c>PCMU</c>) between code words and 16-bit linear samples. Decoding gives
/// the middle of the code's interval, scaled from the 13-bit (A-law) or 14-bit (µ-law) range to 16 bits.
/// </summary>
public static class G711
{
    /// <summary>The A-law code of a zero sample: <c>0xD5</c>, which decodes to +8.</summary>
    public const byte ALawZero = 0xD5;

    /// <summary>The µ-law code of a zero sample: <c>0xFF</c>.</summary>
    public const byte MuLawZero = 0xFF;

    /// <summary>The largest µ-law magnitude in 14-bit units before the bias is added.</summary>
    private const int MuLawClip = 8159;

    /// <summary>The µ-law bias, in 14-bit units.</summary>
    private const int MuLawBias = 0x84 >> 2;

    /// <summary>Decodes one A-law code word.</summary>
    public static short DecodeALaw(byte code)
    {
        int value = code ^ 0x55;
        int magnitude = (value & 0x0F) << 4;
        int segment = (value & 0x70) >> 4;
        magnitude = segment switch
        {
            0 => magnitude + 8,
            1 => magnitude + 0x108,
            _ => (magnitude + 0x108) << (segment - 1),
        };

        return (short)((value & 0x80) != 0 ? magnitude : -magnitude);
    }

    /// <summary>Decodes one µ-law code word.</summary>
    public static short DecodeMuLaw(byte code)
    {
        int value = ~code & 0xFF;
        int magnitude = (((value & 0x0F) << 3) + 0x84) << ((value & 0x70) >> 4);
        return (short)((value & 0x80) != 0 ? 0x84 - magnitude : magnitude - 0x84);
    }

    /// <summary>Encodes one sample as A-law.</summary>
    public static byte EncodeALaw(short sample)
    {
        int value = sample >> 3;
        int mask;
        if (value >= 0)
        {
            mask = 0xD5;
        }
        else
        {
            mask = 0x55;
            value = -value - 1;
        }

        // Segment 0 and 1 hold 0..31 and 32..63; each later segment doubles. 4095 is the 13-bit top.
        int segment = value <= 0x1F ? 0 : 31 - int.LeadingZeroCount(value) - 4;
        if (segment >= 8)
        {
            return (byte)(0x7F ^ mask);
        }

        int code = (segment << 4) | ((value >> (segment < 2 ? 1 : segment)) & 0x0F);
        return (byte)(code ^ mask);
    }

    /// <summary>Encodes one sample as µ-law.</summary>
    public static byte EncodeMuLaw(short sample)
    {
        int value = sample >> 2;
        int mask;
        if (value < 0)
        {
            value = -value;
            mask = 0x7F;
        }
        else
        {
            mask = 0xFF;
        }

        value = Math.Min(value, MuLawClip) + MuLawBias;

        // The biased value is 33..8192: segment 0 ends at 0x3F, each later segment doubles.
        int segment = 31 - int.LeadingZeroCount(value) - 5;
        if (segment >= 8)
        {
            return (byte)(0x7F ^ mask);
        }

        int code = (segment << 4) | ((value >> (segment + 1)) & 0x0F);
        return (byte)(code ^ mask);
    }

    /// <summary>Decodes <paramref name="codes"/> into <paramref name="pcm"/>, which must be as long.</summary>
    /// <param name="codec"><c>PCMA</c> or <c>PCMU</c>.</param>
    /// <param name="codes">The code words, one per sample.</param>
    /// <param name="pcm">The samples.</param>
    public static void Decode(string codec, ReadOnlySpan<byte> codes, Span<short> pcm)
    {
        bool aLaw = IsALaw(codec);
        if (pcm.Length != codes.Length)
        {
            throw new ArgumentException("The samples must be as many as the code words.", nameof(pcm));
        }

        for (int i = 0; i < codes.Length; i++)
        {
            pcm[i] = aLaw ? DecodeALaw(codes[i]) : DecodeMuLaw(codes[i]);
        }
    }

    /// <summary>Encodes <paramref name="pcm"/> into <paramref name="codes"/>, which must be as long.</summary>
    /// <param name="codec"><c>PCMA</c> or <c>PCMU</c>.</param>
    /// <param name="pcm">The samples.</param>
    /// <param name="codes">The code words, one per sample.</param>
    public static void Encode(string codec, ReadOnlySpan<short> pcm, Span<byte> codes)
    {
        bool aLaw = IsALaw(codec);
        if (codes.Length != pcm.Length)
        {
            throw new ArgumentException("The code words must be as many as the samples.", nameof(codes));
        }

        for (int i = 0; i < pcm.Length; i++)
        {
            codes[i] = aLaw ? EncodeALaw(pcm[i]) : EncodeMuLaw(pcm[i]);
        }
    }

    /// <summary>The code word of silence for <paramref name="codec"/>: <see cref="ALawZero"/> or <see cref="MuLawZero"/>.</summary>
    public static byte Zero(string codec) => IsALaw(codec) ? ALawZero : MuLawZero;

    private static bool IsALaw(string codec)
    {
        ArgumentNullException.ThrowIfNull(codec);
        if (string.Equals(codec, AudioCodecs.Pcma, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(codec, AudioCodecs.Pcmu, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        throw new ArgumentException($"G.711 is PCMA or PCMU, not {codec}.", nameof(codec));
    }
}
