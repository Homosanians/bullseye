using System.Security.Cryptography;
using System.Text;

namespace Bullseye.Security;

/// <summary>
/// The AI host's own identity: a 32-byte key in <c>&lt;keys&gt;/ai-host.key</c>, made once, that the AI host
/// sends as a bearer token when it calls the media core's analysis feed. The media core accepts this token only on that
/// call and compares it with <see cref="IsAiHost"/>. With one user in the container the gain is least privilege against
/// mistakes, and a layout that moves cleanly to separate containers or machines.
/// </summary>
public sealed class AiIdentity
{
    /// <summary>The key's file name in the key directory.</summary>
    public const string FileName = "ai-host.key";

    private readonly byte[] _digest;

    private AiIdentity(string token)
    {
        Token = token;
        _digest = SHA256.HashData(Encoding.UTF8.GetBytes(token));
    }

    /// <summary>The token to present: the key as text. Treat it as a secret; never log it.</summary>
    public string Token { get; }

    /// <summary>The identity in the key directory, made first when there is none.</summary>
    /// <exception cref="InvalidDataException">The key file does not hold 32 bytes.</exception>
    public static AiIdentity LoadOrCreate(string keyDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(keyDirectory);
        byte[] key = KeyFile.LoadOrCreate(Path.Combine(keyDirectory, FileName));
        try
        {
            return new AiIdentity(Convert.ToBase64String(key));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// True when <paramref name="presentedToken"/> is this identity's token. Both sides are hashed first and the hashes
    /// compared in constant time, so neither the content nor the length of the token is learned from the time taken.
    /// </summary>
    public bool IsAiHost(string? presentedToken)
    {
        if (string.IsNullOrEmpty(presentedToken))
        {
            return false;
        }

        byte[] presented = SHA256.HashData(Encoding.UTF8.GetBytes(presentedToken));
        return CryptographicOperations.FixedTimeEquals(presented, _digest);
    }
}
