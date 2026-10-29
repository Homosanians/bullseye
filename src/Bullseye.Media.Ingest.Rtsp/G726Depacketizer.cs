using System.Globalization;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// Takes G.726 code words out of RTP payloads in the packing of RFC 3551 section 4.5.4 (<c>G726-16</c> to
/// <c>G726-40</c>): the code words of 2 to 5 bits back to back, the first in the low bits of the first byte.
/// They are kept as they came; nothing is unpacked or decoded. G.726 is 8,000 samples a second, one channel.
/// The other packing (<c>AAL2-G726-*</c>, first code word in the high bits) is not read.
/// </summary>
public static class G726Depacketizer
{
    /// <summary>The sample rate and RTP clock rate of G.726.</summary>
    public const int SampleRate = 8000;

    /// <summary>The bits per code word of a codec name (<c>G726-32</c> is 4); 0 for any other name.</summary>
    public static int BitsPerSample(string codec)
    {
        ArgumentNullException.ThrowIfNull(codec);
        const string Prefix = "G726-";
        if (!codec.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
            || !int.TryParse(codec.AsSpan(Prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int kilobits))
        {
            return 0;
        }

        return kilobits is 16 or 24 or 32 or 40 ? kilobits / 8 : 0;
    }

    /// <summary>
    /// Returns the code words a payload holds, or null when it holds none or is not a whole number of them: at
    /// 24 and 40 kbit/s a packet holds groups of eight samples (3 or 5 bytes). Never throws.
    /// </summary>
    public static byte[]? Read(int bitsPerSample, ReadOnlySpan<byte> payload) =>
        SamplesIn(bitsPerSample, payload.Length) > 0 ? payload.ToArray() : null;

    /// <summary>How many samples <paramref name="bytes"/> of code words hold; 0 when they are not a whole number of them.</summary>
    public static int SamplesIn(int bitsPerSample, int bytes)
    {
        if (bitsPerSample is < 2 or > 5 || bytes <= 0)
        {
            return 0;
        }

        // 2 and 4 bits divide a byte; 3 and 5 bits fill whole bytes only in groups of eight code words.
        int groupBytes = bitsPerSample is 3 or 5 ? bitsPerSample : 1;
        return bytes % groupBytes == 0 ? bytes * 8 / bitsPerSample : 0;
    }
}
