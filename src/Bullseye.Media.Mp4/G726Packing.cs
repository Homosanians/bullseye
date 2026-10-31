namespace Bullseye.Media.Mp4;

/// <summary>
/// Moves G.726 code words between the two packings. RFC 3551 (the RTP payload, and every <c>AudioUnit</c>) puts
/// the first code word in the low bits of the first byte, each word's low bit first. The file stores the
/// big-endian packing that ffmpeg's G.726 decoder reads under <c>ms\0E</c>: the first code word in the high bits,
/// each word's high bit first. Same code words, same length; bits left over after the last whole word are zero.
/// </summary>
internal static class G726Packing
{
    /// <summary>RFC 3551 packing to the big-endian one.</summary>
    public static byte[] ToBigEndian(ReadOnlySpan<byte> littleEndian, int bits)
    {
        var output = new byte[littleEndian.Length];
        int words = littleEndian.Length * 8 / bits;
        for (int word = 0, at = 0; word < words; word++, at += bits)
        {
            int value = 0;
            for (int bit = 0; bit < bits; bit++)
            {
                // Low bit first, from the low bits of each byte up.
                int source = at + bit;
                value |= ((littleEndian[source >> 3] >> (source & 7)) & 1) << bit;
            }

            for (int bit = 0; bit < bits; bit++)
            {
                // High bit first, from the high bits of each byte down.
                int target = at + bit;
                output[target >> 3] |= (byte)(((value >> (bits - 1 - bit)) & 1) << (7 - (target & 7)));
            }
        }

        return output;
    }

    /// <summary>The big-endian packing back to RFC 3551's.</summary>
    public static byte[] ToLittleEndian(ReadOnlySpan<byte> bigEndian, int bits)
    {
        var output = new byte[bigEndian.Length];
        int words = bigEndian.Length * 8 / bits;
        for (int word = 0, at = 0; word < words; word++, at += bits)
        {
            int value = 0;
            for (int bit = 0; bit < bits; bit++)
            {
                int source = at + bit;
                value = (value << 1) | ((bigEndian[source >> 3] >> (7 - (source & 7))) & 1);
            }

            for (int bit = 0; bit < bits; bit++)
            {
                int target = at + bit;
                output[target >> 3] |= (byte)(((value >> bit) & 1) << (target & 7));
            }
        }

        return output;
    }
}
