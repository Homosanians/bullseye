using System.Globalization;
using System.Security.Cryptography;

namespace Bullseye.Security;

/// <summary>
/// Ids that stay unique across boxes: the 12 hex digits of the start in milliseconds that an event id
/// begins with (so an id sorts like an event id, by time), then 80 random bits as 20 hex digits, the entropy of a ULID.
/// Two boxes would have to draw the same 80 bits in the same millisecond to make the same id.
/// </summary>
public static class GlobalIds
{
    /// <summary>The characters in a global id: 12 for the time and 20 for the randomness.</summary>
    public const int Length = 32;

    private const int RandomBytes = 10;

    /// <summary>The start in milliseconds as 12 hex digits, then 20 random hex digits, all lower case.</summary>
    public static string New(DateTimeOffset start, RandomNumberGenerator random)
    {
        ArgumentNullException.ThrowIfNull(random);
        Span<byte> bytes = stackalloc byte[RandomBytes];
        random.GetBytes(bytes);
        return Prefix(start) + Convert.ToHexStringLower(bytes);
    }

    /// <summary>Whether <paramref name="id"/> has the exact shape <see cref="New"/> makes: <see cref="Length"/> lower-case hex digits.</summary>
    public static bool IsCanonical(string? id) =>
        id is { Length: Length } && id.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    /// <summary>The first 12 characters of an id made at <paramref name="start"/>: the same prefix as <c>EventIds.Prefix</c>.</summary>
    public static string Prefix(DateTimeOffset start)
    {
        long ms = Math.Max(0, start.ToUnixTimeMilliseconds()) & 0xFFFF_FFFF_FFFFL;
        return string.Create(CultureInfo.InvariantCulture, $"{ms:x12}");
    }
}
