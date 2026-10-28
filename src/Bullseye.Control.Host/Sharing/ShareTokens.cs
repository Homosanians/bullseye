using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Bullseye.Control.Host.Sharing;

/// <summary>
/// The token of a share link (D12): <c>base64url(linkId[16] | mac[16])</c>, 43 characters, where the MAC is the first 16 bytes of
/// <c>HMAC-SHA256(key, "bullseye-share-v1" ‖ linkId)</c>. The key is the box's own (<see cref="KeyFileName"/>), so a token is made
/// nowhere else; the MAC is checked before any row is read, so a guessed token costs no database read.
/// </summary>
public sealed class ShareTokens
{
    public const string KeyFileName = "share-link.key";

    /// <summary>The length of a token in characters.</summary>
    public const int Length = 43;

    private const int IdBytes = 16;
    private const int MacBytes = 16;

    private static readonly byte[] Purpose = Encoding.ASCII.GetBytes("bullseye-share-v1");

    private readonly byte[] _key;

    public ShareTokens(byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length < 32)
        {
            throw new ArgumentException("A share key has at least 32 bytes.", nameof(key));
        }

        _key = [.. key];
    }

    /// <summary>The token of a link.</summary>
    public string Issue(ReadOnlySpan<byte> linkId)
    {
        if (linkId.Length != IdBytes)
        {
            throw new ArgumentException("A link id has 16 bytes.", nameof(linkId));
        }

        Span<byte> token = stackalloc byte[IdBytes + MacBytes];
        linkId.CopyTo(token);
        Mac(linkId, token[IdBytes..]);
        return Base64Url.EncodeToString(token);
    }

    /// <summary>
    /// The link id of a token with a right MAC. False for anything else: a wrong length, a character outside base64url, an encoding
    /// that is not the one <see cref="Issue"/> writes (the last character's spare bits), a wrong MAC. The MAC is compared in constant time.
    /// </summary>
    public bool TryRead(string? token, out byte[] linkId)
    {
        linkId = [];
        if (token is not { Length: Length })
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[IdBytes + MacBytes];
        if (Base64Url.DecodeFromChars(token, bytes, out int consumed, out int written) != System.Buffers.OperationStatus.Done || consumed != Length || written != bytes.Length)
        {
            return false;
        }

        // One encoding per token: a last character that differs only in bits the decoder drops is another token, and refused.
        Span<char> again = stackalloc char[Length];
        if (!Base64Url.TryEncodeToChars(bytes, again, out int encoded) || encoded != Length || !again.SequenceEqual(token))
        {
            return false;
        }

        Span<byte> expected = stackalloc byte[MacBytes];
        Mac(bytes[..IdBytes], expected);
        if (!CryptographicOperations.FixedTimeEquals(expected, bytes[IdBytes..]))
        {
            return false;
        }

        linkId = bytes[..IdBytes].ToArray();
        return true;
    }

    private void Mac(ReadOnlySpan<byte> linkId, Span<byte> into)
    {
        Span<byte> message = stackalloc byte[Purpose.Length + IdBytes];
        Purpose.CopyTo(message);
        linkId.CopyTo(message[Purpose.Length..]);
        Span<byte> full = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(_key, message, full);
        full[..MacBytes].CopyTo(into);
    }
}
