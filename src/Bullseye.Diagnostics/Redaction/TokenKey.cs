using System.Security.Cryptography;
using System.Text;

namespace Bullseye.Diagnostics.Redaction;

/// <summary>The install's token key: the same value gets the same token on one install and another on the next.</summary>
public sealed class TokenKey
{
    private const int KeyLength = 32;

    private readonly byte[] key;

    /// <summary>Takes the 32-byte key made once per install.</summary>
    public TokenKey(ReadOnlySpan<byte> key)
    {
        if (key.Length != KeyLength)
        {
            throw new ArgumentException($"A token key is {KeyLength} bytes.", nameof(key));
        }

        this.key = key.ToArray();
    }

    /// <summary>The first 6 hex characters of the HMAC-SHA256 of <c>kind:value</c>, lower-cased.</summary>
    public string Hash6(SensitiveKind kind, string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        // Letter case never makes another value: "Back Gate" and "back gate" are one camera.
        byte[] input = Encoding.UTF8.GetBytes($"{kind}:{value.ToUpperInvariant()}");
        Span<byte> hash = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(key, input, hash);
        return Convert.ToHexStringLower(hash[..3]);
    }
}
