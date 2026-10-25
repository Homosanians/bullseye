using System.Buffers.Binary;
using System.Security.Cryptography;
using Bullseye.Control.Host.Store;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>A browser's side of a push subscription: it made the key pair and the auth secret, so it can read what the box sends.</summary>
internal sealed class PushTestDevice : IDisposable
{
    private readonly ECDiffieHellman _key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

    public PushTestDevice()
    {
        ECParameters parameters = _key.ExportParameters(false);
        P256dh = [0x04, .. parameters.Q.X!, .. parameters.Q.Y!];
        Auth = RandomNumberGenerator.GetBytes(16);
    }

    public byte[] P256dh { get; }

    public byte[] Auth { get; }

    public string P256dhText => Base64Url(P256dh);

    public string AuthText => Base64Url(Auth);

    public static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public PushSubscriptionRecord Subscription(string endpoint, string id = "sub1", string userId = "user1") =>
        new(id, userId, endpoint, P256dh, Auth, "Chrome on Android", new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero), null, 0);

    /// <summary>RFC 8291 Section 3.4: what the browser does with a body it received.</summary>
    public byte[] Decrypt(byte[] body)
    {
        byte[] salt = body[..16];
        Assert.Equal(4096u, BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(16, 4)));
        int idLength = body[20];
        Assert.Equal(65, idLength);
        byte[] senderPublic = body[21..(21 + idLength)];
        byte[] cipher = body[(21 + idLength)..];

        using ECDiffieHellman sender = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = senderPublic[1..33], Y = senderPublic[33..65] },
        });
        byte[] secret = _key.DeriveRawSecretAgreement(sender.PublicKey);
        byte[] prkKey = HKDF.Extract(HashAlgorithmName.SHA256, secret, Auth);
        byte[] keyInfo = [.. "WebPush: info\0"u8, .. P256dh, .. senderPublic];
        byte[] ikm = HKDF.Expand(HashAlgorithmName.SHA256, prkKey, 32, keyInfo);
        byte[] prk = HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt);
        byte[] cek = HKDF.Expand(HashAlgorithmName.SHA256, prk, 16, "Content-Encoding: aes128gcm\0"u8.ToArray());
        byte[] nonce = HKDF.Expand(HashAlgorithmName.SHA256, prk, 12, "Content-Encoding: nonce\0"u8.ToArray());

        byte[] record = new byte[cipher.Length - 16];
        using var gcm = new AesGcm(cek, 16);
        gcm.Decrypt(nonce, cipher.AsSpan(0, record.Length), cipher.AsSpan(record.Length), record);
        Assert.Equal(0x02, record[^1]);
        return record[..^1];
    }

    public void Dispose() => _key.Dispose();
}
