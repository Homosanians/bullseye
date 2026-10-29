namespace Bullseye.Media.Audio;

/// <summary>
/// An ITU-T G.726 ADPCM decoder at 16, 24, 32 or 40 kbit/s (2 to 5 bits a sample, 8 kHz) to 16-bit linear samples.
/// The input uses RFC 3551 packing: code words fill each octet from its least significant bit, and a word that does
/// not fit carries on into the next octet (ffmpeg's <c>g726le</c>). It follows sections 2.4 to 4.4 of the
/// Recommendation in integer arithmetic; each instance is one stream's state and allocates nothing per call.
/// </summary>
public sealed class G726Decoder
{
    // Indexed by the whole code word: the magnitudes come first, then the negative words, I = ~|I| (Tables 7 to 11).
    // DQLN is the log of the quantized difference; W is the Recommendation's W(I) times 32 and F its F(I) times 512,
    // the scales the state keeps them in.
    private static readonly short[] Dqln16 = [116, 365, 365, 116];
    private static readonly int[] W16 = [-704, 14048, 14048, -704];
    private static readonly short[] F16 = [0, 0xE00, 0xE00, 0];

    private static readonly short[] Dqln24 = [-2048, 135, 273, 373, 373, 273, 135, -2048];
    private static readonly int[] W24 = [-128, 960, 4384, 18624, 18624, 4384, 960, -128];
    private static readonly short[] F24 = [0, 0x200, 0x400, 0xE00, 0xE00, 0x400, 0x200, 0];

    private static readonly short[] Dqln32 = [-2048, 4, 135, 213, 273, 323, 373, 425, 425, 373, 323, 273, 213, 135, 4, -2048];
    private static readonly int[] W32 = [-384, 576, 1312, 2048, 3584, 6336, 11360, 35904, 35904, 11360, 6336, 3584, 2048, 1312, 576, -384];
    private static readonly short[] F32 = [0, 0, 0, 0x200, 0x200, 0x200, 0x600, 0xE00, 0xE00, 0x600, 0x200, 0x200, 0x200, 0, 0, 0];

    private static readonly short[] Dqln40 =
    [
        -2048, -66, 28, 104, 169, 224, 274, 318, 358, 395, 429, 459, 488, 514, 539, 566,
        566, 539, 514, 488, 459, 429, 395, 358, 318, 274, 224, 169, 104, 28, -66, -2048,
    ];

    private static readonly int[] W40 =
    [
        448, 448, 768, 1248, 1280, 1312, 1856, 3200, 4512, 5728, 7008, 8960, 11456, 14080, 16928, 22272,
        22272, 16928, 14080, 11456, 8960, 7008, 5728, 4512, 3200, 1856, 1312, 1280, 1248, 768, 448, 448,
    ];

    private static readonly short[] F40 =
    [
        0, 0, 0, 0, 0, 0x200, 0x200, 0x200, 0x200, 0x200, 0x400, 0x600, 0x800, 0xA00, 0xC00, 0xC00,
        0xC00, 0xC00, 0xA00, 0x800, 0x600, 0x400, 0x200, 0x200, 0x200, 0x200, 0x200, 0, 0, 0, 0, 0,
    ];

    private readonly int bits;
    private readonly int mask;
    private readonly short[] dqln;
    private readonly int[] w;
    private readonly short[] f;

    // The adaptive state (section 4): scale factors, speed control, predictor coefficients and the delayed values.
    private readonly int[] a = new int[2];
    private readonly int[] b = new int[6];
    private readonly int[] pk = new int[2];
    private readonly int[] dq = new int[6];
    private readonly int[] sr = new int[2];
    private int yl;
    private int yu;
    private int dms;
    private int dml;
    private int ap;
    private int td;

    // Bits of a code word that straddles two calls' input.
    private int reservoir;
    private int reservoirBits;

    /// <summary>A decoder for code words of <paramref name="bitsPerSample"/> bits: 2, 3, 4 or 5 (16 to 40 kbit/s).</summary>
    public G726Decoder(int bitsPerSample)
    {
        (dqln, w, f) = bitsPerSample switch
        {
            2 => (Dqln16, W16, F16),
            3 => (Dqln24, W24, F24),
            4 => (Dqln32, W32, F32),
            5 => (Dqln40, W40, F40),
            _ => throw new ArgumentOutOfRangeException(nameof(bitsPerSample), bitsPerSample, "G.726 has 2 to 5 bits a sample."),
        };

        bits = bitsPerSample;
        mask = (1 << bitsPerSample) - 1;
        Reset();
    }

    /// <summary>The bits per code word.</summary>
    public int BitsPerSample => bits;

    /// <summary>
    /// The number of samples the next <see cref="Decode"/> of <paramref name="packedLength"/> octets gives, counting the
    /// bits of a code word the call before left unfinished.
    /// </summary>
    public int SamplesFor(int packedLength) => (int)((((long)packedLength * 8) + reservoirBits) / bits);

    /// <summary>Puts the decoder back to its initial state (section 4.2: reset) and drops any part code word.</summary>
    public void Reset()
    {
        yl = 34816;
        yu = 544;
        dms = 0;
        dml = 0;
        ap = 0;
        td = 0;
        Array.Clear(a);
        Array.Clear(b);
        Array.Clear(pk);
        Array.Fill(sr, 32);
        Array.Fill(dq, 32);
        reservoir = 0;
        reservoirBits = 0;
    }

    /// <summary>
    /// Decodes the code words in <paramref name="packed"/> into <paramref name="pcm"/> and returns how many samples it
    /// wrote. A code word cut by the end of <paramref name="packed"/> is finished by the next call.
    /// <paramref name="pcm"/> must hold <see cref="SamplesFor"/> of the input's length.
    /// </summary>
    public int Decode(ReadOnlySpan<byte> packed, Span<short> pcm)
    {
        int needed = SamplesFor(packed.Length);
        if (pcm.Length < needed)
        {
            throw new ArgumentException($"{packed.Length} octets give {needed} samples; the output holds {pcm.Length}.", nameof(pcm));
        }

        int written = 0;
        foreach (byte octet in packed)
        {
            reservoir |= octet << reservoirBits;
            reservoirBits += 8;
            while (reservoirBits >= bits)
            {
                pcm[written++] = DecodeOne(reservoir & mask);
                reservoir >>= bits;
                reservoirBits -= bits;
            }
        }

        return written;
    }

    private short DecodeOne(int code)
    {
        int sezi = PredictorZero();
        int sez = sezi >> 1;
        int se = (sezi + PredictorPole()) >> 1;
        int y = StepSize();
        int dqValue = Reconstruct((code & (1 << (bits - 1))) != 0, dqln[code], y);
        int srValue = dqValue < 0 ? se - (dqValue & 0x3FFF) : se + dqValue;
        int dqsez = srValue - se + sez;
        Update(y, w[code], f[code], dqValue, srValue, dqsez);
        return (short)Math.Clamp(srValue << 2, short.MinValue, short.MaxValue);
    }

    /// <summary>FMULT (4.2.4): a predictor coefficient times a value in the 11-bit floating format.</summary>
    private static int FloatMultiply(int an, int srn)
    {
        int anMagnitude = an > 0 ? an : (-an) & 0x1FFF;
        int anExponent = Quantize(anMagnitude) - 6;
        int anMantissa = anMagnitude == 0 ? 32 : anExponent >= 0 ? anMagnitude >> anExponent : anMagnitude << -anExponent;
        int exponent = anExponent + ((srn >> 6) & 0xF) - 13;
        int mantissa = ((anMantissa * (srn & 0x3F)) + 0x30) >> 4;
        int product = exponent >= 0 ? (mantissa << exponent) & 0x7FFF : mantissa >> -exponent;
        return (an ^ srn) < 0 ? -product : product;
    }

    /// <summary>The number of bits <paramref name="value"/> needs (its index in the powers of two up to 2^14).</summary>
    private static int Quantize(int value) => value <= 0 ? 0 : Math.Min(15, 32 - int.LeadingZeroCount(value));

    /// <summary>RECONST, ADDA and ANTILOG (4.2.3): the quantized difference, in sign and magnitude.</summary>
    private static int Reconstruct(bool negative, int dqlnValue, int y)
    {
        int dql = dqlnValue + (y >> 2);
        if (dql < 0)
        {
            return negative ? -0x8000 : 0;
        }

        int exponent = (dql >> 7) & 15;
        int mantissa = 128 + (dql & 127);
        int magnitude = (mantissa << 7) >> (14 - exponent);
        return negative ? magnitude - 0x8000 : magnitude;
    }

    private int PredictorZero()
    {
        int sum = 0;
        for (int i = 0; i < 6; i++)
        {
            sum += FloatMultiply(b[i] >> 2, dq[i]);
        }

        return sum;
    }

    private int PredictorPole() => FloatMultiply(a[1] >> 2, sr[1]) + FloatMultiply(a[0] >> 2, sr[0]);

    /// <summary>MIX (4.2.2): the step size, between the fast and the slow scale factors.</summary>
    private int StepSize()
    {
        if (ap >= 256)
        {
            return yu;
        }

        // DIF times AL is truncated in sign and magnitude, as the Recommendation's MIX block does. (ffmpeg floors
        // (YL + DIF·AL) >> 6 instead, keeping YL's fraction; with that and a 2^-8 leak at 40 kbit/s this decoder gives
        // ffmpeg's samples exactly, at every rate.)
        int y = yl >> 6;
        int difference = yu - y;
        int al = ap >> 2;
        if (difference > 0)
        {
            y += (difference * al) >> 6;
        }
        else if (difference < 0)
        {
            y += ((difference * al) + 0x3F) >> 6;
        }

        return y;
    }

    /// <summary>Sections 4.2.5 to 4.2.8: adapts the scale factors, the predictor, and the speed control.</summary>
    private void Update(int y, int wi, int fi, int dqValue, int srValue, int dqsez)
    {
        int pk0 = dqsez < 0 ? 1 : 0;
        int magnitude = dqValue & 0x7FFF;

        // TRANS: a transition from a partial-band signal.
        int ylInteger = yl >> 15;
        int ylFraction = (yl >> 10) & 0x1F;
        int threshold1 = (32 + ylFraction) << ylInteger;
        int threshold2 = ylInteger > 9 ? 31 << 10 : threshold1;
        int dqThreshold = (threshold2 + (threshold2 >> 1)) >> 1;
        bool transition = td != 0 && magnitude > dqThreshold;

        // FUNCTW, FILTD, LIMB, FILTE: the quantizer scale factors.
        yu = Math.Clamp(y + ((wi - y) >> 5), 544, 5120);
        yl += yu + ((-yl) >> 6);

        int a2p;
        if (transition)
        {
            Array.Clear(a);
            Array.Clear(b);
            a2p = 0;
        }
        else
        {
            int pks1 = pk0 ^ pk[0];

            // UPA2
            a2p = a[1] - (a[1] >> 7);
            if (dqsez != 0)
            {
                int fa1 = pks1 != 0 ? a[0] : -a[0];
                if (fa1 < -8191)
                {
                    a2p -= 0x100;
                }
                else if (fa1 > 8191)
                {
                    a2p += 0xFF;
                }
                else
                {
                    a2p += fa1 >> 5;
                }

                if ((pk0 ^ pk[1]) != 0)
                {
                    a2p = a2p <= -12160 ? -12288 : a2p >= 12416 ? 12288 : a2p - 0x80;
                }
                else
                {
                    a2p = a2p <= -12416 ? -12288 : a2p >= 12160 ? 12288 : a2p + 0x80;
                }
            }

            a[1] = a2p;

            // UPA1 and LIMD
            a[0] -= a[0] >> 8;
            if (dqsez != 0)
            {
                a[0] += pks1 == 0 ? 192 : -192;
            }

            int a1Limit = 15360 - a2p;
            a[0] = Math.Clamp(a[0], -a1Limit, a1Limit);

            // UPB: the sixth-order zero predictor, with a longer leak at 40 kbit/s.
            int leak = bits == 5 ? 9 : 8;
            for (int i = 0; i < 6; i++)
            {
                b[i] -= b[i] >> leak;
                if (magnitude != 0)
                {
                    b[i] += (dqValue ^ dq[i]) >= 0 ? 128 : -128;
                }
            }
        }

        // FLOATA: the difference into the 11-bit floating format, and the delay line.
        for (int i = 5; i > 0; i--)
        {
            dq[i] = dq[i - 1];
        }

        if (magnitude == 0)
        {
            dq[0] = dqValue >= 0 ? 0x20 : 0x20 - 0x400;
        }
        else
        {
            int exponent = Quantize(magnitude);
            int floating = (exponent << 6) + ((magnitude << 6) >> exponent);
            dq[0] = dqValue >= 0 ? floating : floating - 0x400;
        }

        // FLOATB: the reconstructed signal into the same format.
        sr[1] = sr[0];
        if (srValue == 0)
        {
            sr[0] = 0x20;
        }
        else if (srValue > 0)
        {
            int exponent = Quantize(srValue);
            sr[0] = (exponent << 6) + ((srValue << 6) >> exponent);
        }
        else if (srValue > -32768)
        {
            int negated = -srValue;
            int exponent = Quantize(negated);
            sr[0] = (exponent << 6) + ((negated << 6) >> exponent) - 0x400;
        }
        else
        {
            sr[0] = 0x20 - 0x400;
        }

        pk[1] = pk[0];
        pk[0] = pk0;

        // TONE
        td = !transition && a2p < -11776 ? 1 : 0;

        // FILTA, FILTB, SUBTC: the adaptation speed control.
        dms += (fi - dms) >> 5;
        dml += ((fi << 2) - dml) >> 7;

        if (transition)
        {
            ap = 256;
        }
        else if (y < 1536 || td == 1 || Math.Abs((dms << 2) - dml) >= (dml >> 3))
        {
            ap += (0x200 - ap) >> 4;
        }
        else
        {
            ap += (-ap) >> 4;
        }
    }
}
