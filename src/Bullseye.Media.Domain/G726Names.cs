using System.Globalization;

namespace Bullseye.Media.Domain;

/// <summary>
/// The names of the G.726 rates and the bits of a code word each one has: <c>G726-16</c> (2 bits) to <c>G726-40</c>
/// (5 bits), as <see cref="AudioFormat.Codec"/> spells them.
/// </summary>
public static class G726Names
{
    private const string Prefix = "G726-";

    /// <summary>
    /// The bits of a code word of a codec as <see cref="AudioFormat.Codec"/> names it, spelled exactly (<c>G726-32</c>
    /// is 4); 0 for any other name, a differently spelled one too.
    /// </summary>
    public static int Bits(string? codec) => codec switch
    {
        "G726-16" => 2,
        "G726-24" => 3,
        "G726-32" => 4,
        "G726-40" => 5,
        _ => 0,
    };

    /// <summary>
    /// The bits of a code word of a G.726 rate named as an SDP <c>rtpmap</c> may name it: <c>G726-</c> without regard to
    /// case, then the kilobits in plain digits (<c>g726-032</c> is 4); 0 for any other name. <c>AAL2-G726-*</c>, the other
    /// packing, is another name.
    /// </summary>
    public static int Parse(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
            || !int.TryParse(name.AsSpan(Prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int kilobits))
        {
            return 0;
        }

        return kilobits is 16 or 24 or 32 or 40 ? kilobits / 8 : 0;
    }

    /// <summary>The codec name of the rate whose code words have <paramref name="bits"/> bits (4 is <c>G726-32</c>).</summary>
    public static string Of(int bits) => Prefix + (bits * 8).ToString(CultureInfo.InvariantCulture);
}
