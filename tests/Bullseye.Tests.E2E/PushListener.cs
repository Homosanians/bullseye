using System.Buffers.Binary;
using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.E2E;

/// <summary>
/// A push service of the test's own, as a browser's would be: an HTTPS listener on this machine (the box reaches it as
/// <c>host.docker.internal</c>, which deploy/docker-compose.e2e.yml adds to the push services it may send to) with the
/// run's leaf certificate, which the box trusts through the run's test CA. It keeps the device's half of the keys, so
/// each POST is decrypted here (RFC 8291, aes128gcm) as a browser would, and answers 201 as a push service does.
/// One listener a check: its path is new each time, and is one of the run's marker secrets.
/// </summary>
internal sealed class PushListener : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly ECDiffieHellman _device;
    private readonly byte[] _auth;
    private readonly ConcurrentQueue<PushReceived> _received = new();

    private PushListener(WebApplication app, ECDiffieHellman device, byte[] auth, string path, int port)
    {
        _app = app;
        _device = device;
        _auth = auth;
        Path = path;
        Endpoint = $"https://host.docker.internal:{port}{path}";
    }

    /// <summary>The port the box was told about (BULLSEYE_PUSH_EXTRA_HOSTS), which deploy/e2e.sh passes to both.</summary>
    public static int Port => int.TryParse(Environment.GetEnvironmentVariable("BULLSEYE_E2E_PUSH_PORT"), out int port) ? port : 28444;

    /// <summary>The address the box posts to, as the push subscription names it.</summary>
    public string Endpoint { get; }

    /// <summary>The path of <see cref="Endpoint"/>: a secret of the run that no log line may hold.</summary>
    public string Path { get; }

    /// <summary>The device's public key, uncompressed and base64url, as a browser's subscription gives it.</summary>
    public string P256dh => Base64Url.EncodeToString(UncompressedPoint(_device));

    /// <summary>The device's authentication secret, base64url.</summary>
    public string Auth => Base64Url.EncodeToString(_auth);

    /// <summary>Every push received so far, decrypted, in the order it came.</summary>
    public IReadOnlyList<PushReceived> Received => [.. _received];

    public static async Task<PushListener> StartAsync()
    {
        string folder = Environment.GetEnvironmentVariable("BULLSEYE_E2E_TLS")
            ?? throw new InvalidOperationException("BULLSEYE_E2E_TLS must name the run's TLS folder, as deploy/e2e.sh sets it.");
        // Through PKCS#12: a key read from PEM alone cannot be used by SslStream on Windows.
        using X509Certificate2 pem = X509Certificate2.CreateFromPemFile(System.IO.Path.Combine(folder, "push.crt"), System.IO.Path.Combine(folder, "push.key"));
        X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null);

        string path = "/push/" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        int port = Port;
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        // Every address of this machine: on Linux host-gateway is the Docker bridge's address, not loopback.
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.ListenAnyIP(port, listen => listen.UseHttps(certificate)));
        WebApplication app = builder.Build();
        var listener = new PushListener(app, ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256), RandomNumberGenerator.GetBytes(16), path, port);
        app.MapPost(path, listener.TakeAsync);
        await app.StartAsync();
        return listener;
    }

    /// <summary>Waits until a push whose title passes <paramref name="match"/> has come, and returns it.</summary>
    public async Task<PushReceived> WaitForAsync(Func<string, bool> match, string what, TimeSpan longest)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + longest;
        while (true)
        {
            if (Received.FirstOrDefault(push => match(push.Title)) is { } found)
            {
                return found;
            }

            Assert.True(DateTimeOffset.UtcNow < deadline, $"Waited {longest.TotalSeconds:0} s for a push {what}; came: {string.Join(" | ", Received.Select(push => push.Title))}.");
            await Task.Delay(500);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        _device.Dispose();
    }

    private async Task TakeAsync(HttpContext context)
    {
        using var body = new MemoryStream();
        await context.Request.Body.CopyToAsync(body);
        string encoding = context.Request.Headers.ContentEncoding.ToString();
        string json;
        try
        {
            json = System.Text.Encoding.UTF8.GetString(Decrypt(body.ToArray()));
        }
        catch (CryptographicException error)
        {
            json = $"{{\"title\":\"(could not be decrypted: {error.GetType().Name}, Content-Encoding {encoding})\"}}";
        }

        using JsonDocument document = JsonDocument.Parse(json);
        string title = document.RootElement.TryGetProperty("title", out JsonElement value) ? value.GetString() ?? string.Empty : string.Empty;
        _received.Enqueue(new PushReceived(title, document.RootElement.Clone(), DateTimeOffset.UtcNow));
        context.Response.StatusCode = StatusCodes.Status201Created;
    }

    /// <summary>One aes128gcm record (RFC 8188) with the keys of RFC 8291, as the device decrypts it.</summary>
    private byte[] Decrypt(byte[] body)
    {
        if (body.Length < 21 + 65 + 17 || BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(16, 4)) < 18 || body[20] != 65)
        {
            throw new CryptographicException("Not an aes128gcm body with the sender's key as its key id.");
        }

        byte[] salt = body[..16];
        byte[] senderPublic = body[21..86];
        byte[] cipher = body[86..];
        using ECDiffieHellman sender = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = senderPublic[1..33], Y = senderPublic[33..65] },
        });
        byte[] secret = _device.DeriveRawSecretAgreement(sender.PublicKey);
        byte[] prkKey = HKDF.Extract(HashAlgorithmName.SHA256, secret, _auth);
        byte[] keyInfo = [.. "WebPush: info\0"u8, .. UncompressedPoint(_device), .. senderPublic];
        byte[] ikm = HKDF.Expand(HashAlgorithmName.SHA256, prkKey, 32, keyInfo);
        byte[] prk = HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt);
        byte[] cek = HKDF.Expand(HashAlgorithmName.SHA256, prk, 16, "Content-Encoding: aes128gcm\0"u8.ToArray());
        byte[] nonce = HKDF.Expand(HashAlgorithmName.SHA256, prk, 12, "Content-Encoding: nonce\0"u8.ToArray());

        byte[] record = new byte[cipher.Length - 16];
        using var gcm = new AesGcm(cek, 16);
        gcm.Decrypt(nonce, cipher.AsSpan(0, record.Length), cipher.AsSpan(record.Length), record);
        // The last record ends with the delimiter 2, then any padding of zeros.
        int end = record.Length - 1;
        while (end >= 0 && record[end] == 0)
        {
            end--;
        }

        if (end < 0 || record[end] != 0x02)
        {
            throw new CryptographicException("The record has no last-record delimiter.");
        }

        return record[..end];
    }

    private static byte[] UncompressedPoint(ECDiffieHellman key)
    {
        ECParameters parameters = key.ExportParameters(false);
        return [0x04, .. parameters.Q.X!, .. parameters.Q.Y!];
    }
}

/// <summary>One push as the device read it: its title and the whole JSON the box sent.</summary>
internal sealed record PushReceived(string Title, JsonElement Payload, DateTimeOffset At);
