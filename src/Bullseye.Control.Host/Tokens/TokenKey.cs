using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace Bullseye.Control.Host.Tokens;

/// <summary>
/// The key of an access token: <c>bse_</c>, 32 random bytes in base64url (43 characters) and a checksum of 6 hexadecimal digits. The prefix
/// lets a secret scanner find a key that was left somewhere; the checksum tells a mistyped key without a look at the database. It is no
/// secret and proves nothing: only the hash of the whole key does. Mode tokens made before had the 43 characters alone, and still work.
/// </summary>
public static class TokenKey
{
    /// <summary>The length of a key in characters.</summary>
    public const int Length = 53;

    /// <summary>The length of a key of the old form, which has no prefix and no checksum.</summary>
    public const int OldLength = 43;

    private const string Prefix = "bse_";
    private const string ChecksumOver = "bullseye-token:";
    private const int RandomBytes = 32;
    private const int ChecksumBytes = 3;

    /// <summary>A new random key.</summary>
    public static string New()
    {
        string random = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(RandomBytes));
        return Prefix + random + Checksum(random);
    }

    /// <summary>
    /// False for what cannot be a key. An old key has nothing to check, so anything of its length is left to the database, one that happens
    /// to begin like a new key too.
    /// </summary>
    public static bool LooksRight([NotNullWhen(true)] string? presented) => presented?.Length switch
    {
        OldLength => true,
        Length => presented.StartsWith(Prefix, StringComparison.Ordinal)
            && string.Equals(presented[(Prefix.Length + OldLength)..], Checksum(presented.Substring(Prefix.Length, OldLength)), StringComparison.Ordinal),
        _ => false,
    };

    /// <summary>What is stored of a key: SHA-256 over all of it, as presented.</summary>
    public static byte[] Hash(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return SHA256.HashData(Encoding.UTF8.GetBytes(key));
    }

    private static string Checksum(string random) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ChecksumOver + random)).AsSpan(0, ChecksumBytes));
}
