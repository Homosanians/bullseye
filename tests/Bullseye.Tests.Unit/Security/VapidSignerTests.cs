using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bullseye.Security.WebPush;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.Security;

public sealed class VapidSignerTests : IDisposable
{
    private const string Subject = "mailto:admin@example.com";
    private static readonly Uri Fcm = new("https://fcm.googleapis.com/fcm/send/abc");

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 24, 12, 0, 0, TimeSpan.Zero));
    private readonly VapidSigner _signer;

    public VapidSignerTests() => _signer = new VapidSigner(_key.ExportPkcs8PrivateKey(), _time);

    public void Dispose()
    {
        _signer.Dispose();
        _key.Dispose();
    }

    [Fact]
    public void The_header_names_the_endpoints_origin_as_audience_and_expires_in_twelve_hours()
    {
        string header = _signer.AuthorizationFor(Fcm, Subject);

        using JsonDocument claims = JsonDocument.Parse(FromBase64Url(Jwt(header).Split('.')[1]));
        Assert.Equal("https://fcm.googleapis.com", claims.RootElement.GetProperty("aud").GetString());
        Assert.Equal(_time.GetUtcNow().ToUnixTimeSeconds() + 43200, claims.RootElement.GetProperty("exp").GetInt64());
        Assert.Equal(Subject, claims.RootElement.GetProperty("sub").GetString());
        Assert.EndsWith(", k=" + _signer.PublicKey, header, StringComparison.Ordinal);
    }

    [Fact]
    public void An_audience_keeps_a_non_default_port()
    {
        string header = _signer.AuthorizationFor(new Uri("https://push.example.com:8443/send/xyz"), Subject);

        using JsonDocument claims = JsonDocument.Parse(FromBase64Url(Jwt(header).Split('.')[1]));
        Assert.Equal("https://push.example.com:8443", claims.RootElement.GetProperty("aud").GetString());
    }

    [Fact]
    public void The_signature_verifies_with_the_public_key()
    {
        string[] parts = Jwt(_signer.AuthorizationFor(Fcm, Subject)).Split('.');
        byte[] signature = FromBase64Url(parts[2]);

        Assert.Equal(64, signature.Length);
        using JsonDocument head = JsonDocument.Parse(FromBase64Url(parts[0]));
        Assert.Equal("ES256", head.RootElement.GetProperty("alg").GetString());
        Assert.Equal("JWT", head.RootElement.GetProperty("typ").GetString());
        bool valid = _key.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        Assert.True(valid);
    }

    [Fact]
    public void The_header_is_reused_until_an_hour_before_expiry()
    {
        string first = _signer.AuthorizationFor(Fcm, Subject);

        _time.Advance(TimeSpan.FromHours(10));
        string later = _signer.AuthorizationFor(Fcm, Subject);
        _time.Advance(TimeSpan.FromMinutes(61));
        string renewed = _signer.AuthorizationFor(Fcm, Subject);

        Assert.Equal(first, later);
        Assert.NotEqual(first, renewed);
    }

    [Fact]
    public void Another_audience_gets_a_header_of_its_own()
    {
        string fcm = _signer.AuthorizationFor(Fcm, Subject);
        string other = _signer.AuthorizationFor(new Uri("https://updates.push.services.mozilla.com/wpush/v2/abc"), Subject);

        Assert.NotEqual(fcm, other);
    }

    [Fact]
    public void The_public_key_is_65_bytes_starting_with_4_in_base64url_without_padding()
    {
        string key = _signer.PublicKey;

        Assert.DoesNotContain('=', key);
        Assert.DoesNotContain('+', key);
        Assert.DoesNotContain('/', key);
        byte[] point = FromBase64Url(key);
        Assert.Equal(65, point.Length);
        Assert.Equal(4, point[0]);
    }

    [Fact]
    public void A_key_that_is_not_pkcs8_is_refused_without_echoing_it()
    {
        ArgumentException error = Assert.Throws<ArgumentException>(() => new VapidSigner([1, 2, 3, 4], _time));

        Assert.DoesNotContain("1, 2, 3", error.Message, StringComparison.Ordinal);
    }

    private static string Jwt(string header)
    {
        Assert.StartsWith("vapid t=", header, StringComparison.Ordinal);
        return header["vapid t=".Length..header.IndexOf(", k=", StringComparison.Ordinal)];
    }

    private static byte[] FromBase64Url(string text)
    {
        string padded = text.Replace('-', '+').Replace('_', '/');
        padded = padded.PadRight(padded.Length + ((4 - (padded.Length % 4)) % 4), '=');
        return Convert.FromBase64String(padded);
    }
}
