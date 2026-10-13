using System.Security.Cryptography;

namespace Bullseye.Security;

/// <summary>Thrown when sealed data does not open: wrong key, wrong associated data, or changed bytes. Never says which.</summary>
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
/// Seals small secrets with AES-256-GCM. The output is version (1 byte), nonce (12), tag (16),
/// ciphertext. The associated data is not stored: it must be given again to open, which ties a
/// sealed secret to its owner, so a row copied onto another camera's row does not open.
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

    private readonly byte[] _key;

    public SecretBox(ReadOnlySpan<byte> key)
    {
        if (key.Length != KeyLength)
        {
            throw new ArgumentException("The key must be 32 bytes.", nameof(key));
        }

        _key = key.ToArray();
    }

    public byte[] Seal(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData)
    {
        byte[] output = new byte[HeaderLength + plaintext.Length];
        output[0] = Version;
        Span<byte> nonce = output.AsSpan(1, NonceLength);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(_key, TagLength);
        aes.Encrypt(nonce, plaintext, output.AsSpan(HeaderLength), output.AsSpan(1 + NonceLength, TagLength), associatedData);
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
                associatedData);
            return plaintext;
        }
        catch (CryptographicException)
        {
            // The cause is dropped on purpose: the caller learns that it did not open, and nothing else.
            CryptographicOperations.ZeroMemory(plaintext);
            throw new SecretBoxException();
        }
    }
}
