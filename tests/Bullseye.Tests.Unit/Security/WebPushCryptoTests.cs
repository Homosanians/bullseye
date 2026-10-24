using System.Buffers.Binary;
using System.Security.Cryptography;
using Bullseye.Security.WebPush;

namespace Bullseye.Tests.Unit.Security;

public sealed class WebPushCryptoTests
{
    // RFC 8291, Section 5 ("Push Message Encryption Example") and Appendix A, values as printed.
    private const string RfcPlaintext = "V2hlbiBJIGdyb3cgdXAsIEkgd2FudCB0byBiZSBhIHdhdGVybWVsb24";
    private const string RfcAgentPublic = "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4";
    private const string RfcAuthSecret = "BTBZMqHH6r4Tts7J_aSIgg";
    private const string RfcSenderPrivate = "yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw";
    private const string RfcSenderPublic = "BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8";
    private const string RfcSalt = "DGv6ra1nlYgDCS1FRnbzlw";
    private const string RfcBody = "DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN";

    [Fact]
    public void The_rfc_8291_worked_example_encrypts_to_the_rfc_bytes()
    {
        byte[] senderPublic = FromBase64Url(RfcSenderPublic);
        using ECDiffieHellman sender = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = FromBase64Url(RfcSenderPrivate),
            Q = new ECPoint { X = senderPublic[1..33], Y = senderPublic[33..65] },
        });

        byte[] body = WebPushCrypto.Encrypt(FromBase64Url(RfcPlaintext), FromBase64Url(RfcAgentPublic), FromBase64Url(RfcAuthSecret), sender, FromBase64Url(RfcSalt));

        Assert.Equal(FromBase64Url(RfcBody), body);
    }

    [Fact]
    public void A_message_encrypted_for_a_subscription_decrypts_with_its_private_key()
    {
        using ECDiffieHellman browser = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        byte[] authSecret = RandomNumberGenerator.GetBytes(16);
        byte[] plaintext = "{\"title\":\"Front door\",\"body\":\"Motion\"}"u8.ToArray();

        byte[] body = WebPushCrypto.Encrypt(plaintext, UncompressedPoint(browser), authSecret);

        Assert.Equal(plaintext, Decrypt(body, browser, authSecret));
    }

    [Fact]
    public void A_plaintext_of_the_largest_size_still_fits_one_record()
    {
        using ECDiffieHellman browser = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        byte[] authSecret = RandomNumberGenerator.GetBytes(16);
        byte[] plaintext = RandomNumberGenerator.GetBytes(WebPushCrypto.MaxPlaintextBytes);

        byte[] body = WebPushCrypto.Encrypt(plaintext, UncompressedPoint(browser), authSecret);

        Assert.Equal(4096, body.Length);
        Assert.Equal(plaintext, Decrypt(body, browser, authSecret));
    }

    [Fact]
    public void A_plaintext_longer_than_the_limit_is_refused()
    {
        using ECDiffieHellman browser = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        byte[] tooLong = new byte[WebPushCrypto.MaxPlaintextBytes + 1];
        byte[] agentKey = UncompressedPoint(browser);

        Assert.Throws<ArgumentException>(() => WebPushCrypto.Encrypt(tooLong, agentKey, new byte[16]));
    }

    [Fact]
    public void A_subscription_key_that_is_not_a_point_on_the_curve_is_refused()
    {
        byte[] bogus = new byte[65];
        bogus[0] = 0x04;
        bogus[1] = 1;

        Assert.Throws<ArgumentException>(() => WebPushCrypto.Encrypt([1, 2, 3], bogus, new byte[16]));
    }

    private static byte[] UncompressedPoint(ECDiffieHellman key)
    {
        ECParameters parameters = key.ExportParameters(false);
        return [0x04, .. parameters.Q.X!, .. parameters.Q.Y!];
    }

    // The browser's side, RFC 8291 Section 3.4.
    private static byte[] Decrypt(byte[] body, ECDiffieHellman browser, byte[] authSecret)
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
        byte[] secret = browser.DeriveRawSecretAgreement(sender.PublicKey);
        byte[] prkKey = HKDF.Extract(HashAlgorithmName.SHA256, secret, authSecret);
        byte[] keyInfo = [.. "WebPush: info\0"u8, .. UncompressedPoint(browser), .. senderPublic];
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

    private static byte[] FromBase64Url(string text)
    {
        string padded = text.Replace('-', '+').Replace('_', '/');
        padded = padded.PadRight(padded.Length + ((4 - (padded.Length % 4)) % 4), '=');
        return Convert.FromBase64String(padded);
    }
}
