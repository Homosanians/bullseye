using System.Security.Cryptography;
using System.Text;

namespace Bullseye.Security;

/// <summary>Thrown when sealed data does not open: wrong key, wrong purpose, wrong associated data, or changed bytes. Never says which.</summary>
public sealed class SecretBoxException : Exception
{
    public SecretBoxException()
        : base("The sealed data could not be opened.")
    {
    }

    public SecretBoxException(string message)
        : base(message)
    {
    }

    public SecretBoxException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Seals small secrets with AES-256-GCM.
/// <para>
/// The format, version 1. The output is: version (1 byte, the value 1), nonce (12 bytes), tag
/// (16 bytes), ciphertext (as long as the plaintext). What the cipher authenticates beside the
/// ciphertext is: version (the same byte), the length of the purpose in bytes (1 byte), the
/// purpose (UTF-8, at most 255 bytes), then the caller's associated data. Neither the purpose nor
/// the associated data is stored: both must be given again to open.
/// </para>
/// <para>
/// The purpose says what kind of thing a box seals ("camera-credential"), so that bytes sealed for
/// one use do not open as another even under the same key; a box made without one has the empty
/// purpose. The associated data ties a sealed secret to its owner, so a row copied onto another
/// camera's row does not open. The length byte keeps the two apart: purpose "ab" with data "c" is
/// not purpose "a" with data "bc".
/// </para>
/// <para>
/// Every seal draws a fresh random nonce, so one key is good for about four thousand million
/// seals (2^32, the bound NIST SP 800-38D sets for random 96-bit nonces) and no more. The box
/// keeps a copy of the key for as long as it lives. It may be used from several threads at once.
/// </para>
/// </summary>
public sealed class SecretBox
{
    private const byte Version = 1;
    private const int KeyLength = 32;
    private const int NonceLength = 12;
    private const int TagLength = 16;
    private const int HeaderLength = 1 + NonceLength + TagLength;
    private const int MaxPurposeLength = byte.MaxValue;

    /// <summary>Throws on text that has no UTF-8 form, where the default puts U+FFFD.</summary>
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly byte[] _key;

    /// <summary>What goes in front of the caller's associated data: version, length of the purpose, purpose.</summary>
    private readonly byte[] _bound;

    /// <summary>A box with the empty purpose.</summary>
    public SecretBox(ReadOnlySpan<byte> key)
        : this(key, string.Empty)
    {
    }

    /// <summary>A box whose seals open only in a box of the same key and the same <paramref name="purpose"/>.</summary>
    /// <exception cref="ArgumentException">The key is not 32 bytes, or the purpose is not text or is longer than 255 bytes of UTF-8.</exception>
    public SecretBox(ReadOnlySpan<byte> key, string purpose)
    {
        ArgumentNullException.ThrowIfNull(purpose);
        if (key.Length != KeyLength)
        {
            throw new ArgumentException("The key must be 32 bytes.", nameof(key));
        }

        byte[] label = StrictUtf8.GetBytes(purpose);
        if (label.Length > MaxPurposeLength)
        {
            throw new ArgumentException($"The purpose is {label.Length} bytes of UTF-8; at most {MaxPurposeLength} fit.", nameof(purpose));
        }

        _bound = [Version, (byte)label.Length, .. label];
        _key = key.ToArray();
    }

    public byte[] Seal(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData)
    {
        byte[] output = new byte[HeaderLength + plaintext.Length];
        output[0] = Version;
        Span<byte> nonce = output.AsSpan(1, NonceLength);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(_key, TagLength);
        aes.Encrypt(nonce, plaintext, output.AsSpan(HeaderLength), output.AsSpan(1 + NonceLength, TagLength), Authenticated(associatedData));
        return output;
    }

    /// <exception cref="SecretBoxException">The data does not open.</exception>
    public byte[] Open(ReadOnlySpan<byte> sealedData, ReadOnlySpan<byte> associatedData)
    {
        if (sealedData.Length < HeaderLength || sealedData[0] != Version)
        {
            throw new SecretBoxException();
        }

        byte[] plaintext = new byte[sealedData.Length - HeaderLength];
        try
        {
            using var aes = new AesGcm(_key, TagLength);
            aes.Decrypt(
                sealedData.Slice(1, NonceLength),
                sealedData[HeaderLength..],
                sealedData.Slice(1 + NonceLength, TagLength),
                plaintext,
                Authenticated(associatedData));
            return plaintext;
        }
        catch (CryptographicException)
        {
            // The cause is dropped on purpose: the caller learns that it did not open, and nothing else.
            CryptographicOperations.ZeroMemory(plaintext);
            throw new SecretBoxException();
        }
    }

    /// <summary>Version, length of the purpose, purpose, then the caller's associated data: what the tag covers beside the ciphertext.</summary>
    private byte[] Authenticated(ReadOnlySpan<byte> associatedData)
    {
        byte[] all = new byte[_bound.Length + associatedData.Length];
        _bound.CopyTo(all, 0);
        associatedData.CopyTo(all.AsSpan(_bound.Length));
        return all;
    }
}
