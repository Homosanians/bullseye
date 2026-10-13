namespace Bullseye.Media.Domain;

/// <summary>Annex B handling: splitting a byte stream into NAL units and classifying them.</summary>
public static class NalUnits
{
    /// <summary>
    /// Splits an Annex B byte stream (3- or 4-byte start codes) into NAL units without
    /// their start codes. Trailing zero bytes, which belong to the next start code, are
    /// dropped; bytes before the first start code are ignored.
    /// </summary>
    public static IReadOnlyList<ReadOnlyMemory<byte>> Split(ReadOnlyMemory<byte> annexB)
    {
        ReadOnlySpan<byte> data = annexB.Span;
        var units = new List<ReadOnlyMemory<byte>>();
        int start = -1;
        int i = 0;
        while (i + 2 < data.Length)
        {
            if (data[i + 2] > 1)
            {
                i += 3;
            }
            else if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1)
            {
                if (start >= 0)
                {
                    Add(units, annexB, start, i);
                }

                start = i + 3;
                i += 3;
            }
            else
            {
                i++;
            }
        }

        if (start >= 0)
        {
            Add(units, annexB, start, data.Length);
        }

        return units;
    }

    /// <summary>Returns the payload with every emulation-prevention byte (the 03 in 00 00 03) removed.</summary>
    public static byte[] RemoveEmulationPrevention(ReadOnlySpan<byte> nal)
    {
        var result = new List<byte>(nal.Length);
        int zeros = 0;
        foreach (byte value in nal)
        {
            if (zeros >= 2 && value == 3)
            {
                zeros = 0;
                continue;
            }

            result.Add(value);
            zeros = value == 0 ? zeros + 1 : 0;
        }

        return [.. result];
    }

    /// <summary>
    /// Whether a NAL unit, given without a start code, holds one of the three-byte sequences
    /// that may not stand anywhere in a unit: 00 00 00, 00 00 01 and 00 00 02 (ITU-T H.264
    /// 7.4.1 and H.265 7.4.2, the rule emulation prevention exists to keep). The second is a
    /// start code and the first holds one as soon as a 01 follows, so in an Annex B stream such
    /// a unit is cut in other places than its sender cut it. 00 00 03 is the emulation
    /// prevention sequence itself and is no such sequence, whatever follows it.
    /// <para>
    /// The cost is one pass over the unit: a vectorised search for two zero bytes, and one look
    /// at the byte behind each pair found. At worst, a unit of nothing but 00 00 03, that is one
    /// search call for every three bytes; nothing is allocated.
    /// </para>
    /// </summary>
    public static bool HasStartCodeEmulation(ReadOnlySpan<byte> nal)
    {
        ReadOnlySpan<byte> zeros = [0, 0];
        while (true)
        {
            int at = nal.IndexOf(zeros);
            if (at < 0 || at + 2 >= nal.Length)
            {
                // The first pair found is the last two bytes: there is no third byte, here or later.
                return false;
            }

            if (nal[at + 2] <= 2)
            {
                return true;
            }

            // The third byte is not zero, so no pair begins inside these three.
            nal = nal[(at + 3)..];
        }
    }

    /// <summary>The NAL unit type: 5 bits of the first byte for H.264, 6 bits for H.265.</summary>
    /// <exception cref="ArgumentException">The unit is empty (H.265: shorter than its 2-byte header).</exception>
    public static int TypeOf(VideoCodec codec, ReadOnlySpan<byte> nal)
    {
        if (nal.Length < (codec == VideoCodec.H264 ? 1 : 2))
        {
            throw new ArgumentException("The NAL unit is shorter than its header.", nameof(nal));
        }

        return codec == VideoCodec.H264 ? nal[0] & 0x1F : (nal[0] >> 1) & 0x3F;
    }

    /// <summary>H.264: SPS 7, PPS 8. H.265: VPS 32, SPS 33, PPS 34.</summary>
    public static bool IsParameterSet(VideoCodec codec, int type) =>
        codec == VideoCodec.H264 ? type is 7 or 8 : type is >= 32 and <= 34;

    /// <summary>H.264: IDR slice 5. H.265: IRAP types 16 to 21.</summary>
    public static bool IsKeyframeNal(VideoCodec codec, int type) =>
        codec == VideoCodec.H264 ? type == 5 : type is >= 16 and <= 21;

    private static void Add(List<ReadOnlyMemory<byte>> units, ReadOnlyMemory<byte> data, int start, int end)
    {
        while (end > start && data.Span[end - 1] == 0)
        {
            end--;
        }

        if (end > start)
        {
            units.Add(data[start..end]);
        }
    }
}
