using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Bullseye.Security.WebPush;

/// <summary>Web Push message encryption (RFC 8291) with the aes128gcm content coding (RFC 8188).</summary>
public static class WebPushCrypto
{
    private const int RecordSize = 4096;
    private const int PublicKeyBytes = 65;
    private const int SaltBytes = 16;
    private const int AuthSecretBytes = 16;
    private const int TagBytes = 16;
    private const int HeaderBytes = SaltBytes + 4 + 1 + PublicKeyBytes;
    private const byte LastRecordDelimiter = 0x02;

    /// <summary>The largest plaintext one push carries: 3993 bytes (4096 less the header, the tag and the delimiter).</summary>
    public const int MaxPlaintextBytes = RecordSize - HeaderBytes - TagBytes - 1;

    /// <summary>
    /// RFC 8291 message encryption with the aes128gcm content coding (RFC 8188), one record. The
    /// body: salt (16) | rs uint32 = 4096 | idlen = 65 | keyid = the sender's ephemeral public point | ciphertext.
    /// The plaintext is padded with the 0x02 delimiter only (no extra padding).
    /// </summary>
    public static byte[] Encrypt(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> userAgentPublicKey, ReadOnlySpan<byte> authSecret)
    {
        using ECDiffieHellman sender = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        Span<byte> salt = stackalloc byte[SaltBytes];
        RandomNumberGenerator.Fill(salt);
        return Encrypt(plaintext, userAgentPublicKey, authSecret, sender, salt);
    }

    /// <summary>The same, with the sender's key pair and salt given: for the RFC's worked example only.</summary>
    internal static byte[] Encrypt(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> userAgentPublicKey, ReadOnlySpan<byte> authSecret, ECDiffieHellman sender, ReadOnlySpan<byte> salt)
    {
        ArgumentNullException.ThrowIfNull(sender);
        if (plaintext.Length > MaxPlaintextBytes)
        {
            throw new ArgumentException("The plaintext is longer than one push carries.", nameof(plaintext));
        }

        if (userAgentPublicKey.Length != PublicKeyBytes || userAgentPublicKey[0] != 0x04)
        {
            throw new ArgumentException("The subscription's public key is not an uncompressed P-256 point.", nameof(userAgentPublicKey));
        }

        if (authSecret.Length != AuthSecretBytes)
        {
            throw new ArgumentException("The subscription's auth secret is not 16 bytes.", nameof(authSecret));
        }

        if (salt.Length != SaltBytes)
        {
            throw new ArgumentException("The salt is not 16 bytes.", nameof(salt));
        }

        ECParameters senderParameters = sender.ExportParameters(false);
        byte[] senderPublic = new byte[PublicKeyBytes];
        senderPublic[0] = 0x04;
        CopyRightAligned(senderParameters.Q.X!, senderPublic.AsSpan(1, 32));
        CopyRightAligned(senderParameters.Q.Y!, senderPublic.AsSpan(33, 32));

        var agentParameters = new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = userAgentPublicKey[1..33].ToArray(), Y = userAgentPublicKey[33..65].ToArray() },
        };

        byte[] ecdhSecret;
        try
        {
            using ECDiffieHellman agent = ECDiffieHellman.Create(agentParameters);
            ecdhSecret = sender.DeriveRawSecretAgreement(agent.PublicKey);
        }
        catch (Exception error) when (error is CryptographicException or PlatformNotSupportedException)
        {
            // Windows reports an off-curve point as an unsupported curve; Linux as a cryptographic failure.
            throw new ArgumentException("The subscription's public key is not a point on P-256.", nameof(userAgentPublicKey));
        }

        byte[] prkKey = HKDF.Extract(HashAlgorithmName.SHA256, ecdhSecret, authSecret.ToArray());
        byte[] keyInfo = [.. "WebPush: info\0"u8, .. userAgentPublicKey, .. senderPublic];
        byte[] ikm = HKDF.Expand(HashAlgorithmName.SHA256, prkKey, 32, keyInfo);
        byte[] prk = HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt.ToArray());
        byte[] cek = HKDF.Expand(HashAlgorithmName.SHA256, prk, 16, "Content-Encoding: aes128gcm\0"u8.ToArray());
        byte[] nonce = HKDF.Expand(HashAlgorithmName.SHA256, prk, 12, "Content-Encoding: nonce\0"u8.ToArray());

        byte[] body = new byte[HeaderBytes + plaintext.Length + 1 + TagBytes];
        salt.CopyTo(body);
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(SaltBytes, 4), RecordSize);
        body[SaltBytes + 4] = PublicKeyBytes;
        senderPublic.CopyTo(body.AsSpan(SaltBytes + 5));

        byte[] record = new byte[plaintext.Length + 1];
        plaintext.CopyTo(record);
        record[^1] = LastRecordDelimiter;

        using var gcm = new AesGcm(cek, TagBytes);
        gcm.Encrypt(nonce, record, body.AsSpan(HeaderBytes, record.Length), body.AsSpan(HeaderBytes + record.Length, TagBytes));
        CryptographicOperations.ZeroMemory(ecdhSecret);
        CryptographicOperations.ZeroMemory(prkKey);
        CryptographicOperations.ZeroMemory(ikm);
        CryptographicOperations.ZeroMemory(prk);
        CryptographicOperations.ZeroMemory(cek);
        CryptographicOperations.ZeroMemory(record);
        return body;
    }

    private static void CopyRightAligned(byte[] source, Span<byte> destination)
    {
        source.CopyTo(destination[(destination.Length - source.Length)..]);
    }
}
