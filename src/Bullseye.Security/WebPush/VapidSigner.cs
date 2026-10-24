using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Bullseye.Security.WebPush;

/// <summary>VAPID (RFC 8292) request signing with an ES256 key.</summary>
public sealed class VapidSigner : IDisposable
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);
    private static readonly TimeSpan RenewBefore = TimeSpan.FromHours(1);
    private static readonly string Header = Base64Url("""{"typ":"JWT","alg":"ES256"}"""u8);

    private readonly ECDsa _key = ECDsa.Create();
    private readonly TimeProvider _time;
    private readonly Lock _signing = new();
    private readonly ConcurrentDictionary<(string Audience, string Subject), (string Value, DateTimeOffset Expires)> _cache = new();

    /// <param name="pkcs8">The P-256 private key, PKCS#8 DER, from the key file.</param>
    public VapidSigner(byte[] pkcs8, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(pkcs8);
        ArgumentNullException.ThrowIfNull(time);
        _time = time;
        try
        {
            _key.ImportPkcs8PrivateKey(pkcs8, out _);
        }
        catch (CryptographicException)
        {
            _key.Dispose();
            throw new ArgumentException("The VAPID key is not a PKCS#8 key.", nameof(pkcs8));
        }

        ECParameters parameters = _key.ExportParameters(false);
        if (_key.KeySize != 256)
        {
            _key.Dispose();
            throw new ArgumentException("The VAPID key is not a P-256 key.", nameof(pkcs8));
        }

        byte[] point = new byte[65];
        point[0] = 0x04;
        parameters.Q.X!.CopyTo(point, 1 + 32 - parameters.Q.X.Length);
        parameters.Q.Y!.CopyTo(point, 33 + 32 - parameters.Q.Y.Length);
        PublicKey = Base64Url(point);
    }

    /// <summary>The public key as the browser's applicationServerKey wants it: base64url of the uncompressed point, no padding.</summary>
    public string PublicKey { get; }

    /// <summary>
    /// The Authorization header value for one push service: "vapid t=&lt;jwt&gt;, k=&lt;PublicKey&gt;". The JWT is ES256 over
    /// {"typ":"JWT","alg":"ES256"} and {"aud":"&lt;scheme://host[:port] of the endpoint&gt;","exp":now+12h,"sub":&lt;subject&gt;}.
    /// The signature is the raw 64-byte r|s (IEEE P1363), not DER. A header is reused for the same audience until one hour before it expires.
    /// </summary>
    public string AuthorizationFor(Uri endpoint, string subject)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentException.ThrowIfNullOrEmpty(subject);
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("A push endpoint is an absolute https address.", nameof(endpoint));
        }

        string audience = endpoint.GetLeftPart(UriPartial.Authority);
        DateTimeOffset now = _time.GetUtcNow();
        if (_cache.TryGetValue((audience, subject), out var cached) && now < cached.Expires - RenewBefore)
        {
            return cached.Value;
        }

        DateTimeOffset expires = now + Lifetime;
        using var payload = new MemoryStream();
        using (var json = new Utf8JsonWriter(payload))
        {
            json.WriteStartObject();
            json.WriteString("aud", audience);
            json.WriteNumber("exp", expires.ToUnixTimeSeconds());
            json.WriteString("sub", subject);
            json.WriteEndObject();
        }

        string signingInput = Header + "." + Base64Url(payload.ToArray());
        byte[] signature;
        lock (_signing)
        {
            signature = _key.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }

        string value = string.Create(CultureInfo.InvariantCulture, $"vapid t={signingInput}.{Base64Url(signature)}, k={PublicKey}");
        _cache[(audience, subject)] = (value, expires);
        return value;
    }

    public void Dispose() => _key.Dispose();

    private static string Base64Url(ReadOnlySpan<byte> bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
