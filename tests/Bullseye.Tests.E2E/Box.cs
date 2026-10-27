using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Bullseye.Tests.E2E;

/// <summary>
/// The running box as a browser would reach it: HTTPS with the box's own certificate, a cookie
/// jar, JSON, and <c>Sec-Fetch-Site: same-origin</c> on every request, as a browser sends it from
/// the box's own page (without it, a change made with the session cookie is refused with 403).
/// Where the box is comes from the environment, which deploy/e2e.sh sets; without it the tests do
/// nothing, so `dotnet test` on the whole solution stays green on a developer's machine.
/// </summary>
internal sealed class Box : IDisposable
{
    private readonly CookieContainer _cookies = new();
    private readonly HttpClientHandler _handler;
    private readonly string _thumbprint;

    public Box()
    {
        // The certificate is the box's self-made one, which this machine does not trust: it must be
        // the one the script read from the box's key directory, by its SHA-256 thumbprint.
        _thumbprint = Environment.GetEnvironmentVariable("BULLSEYE_E2E_CERT_SHA256")?.Trim().ToUpperInvariant() is { Length: 64 } pinned
            ? pinned
            : throw new InvalidOperationException("BULLSEYE_E2E_CERT_SHA256 must hold the SHA-256 thumbprint of the box's certificate, as deploy/e2e.sh sets it.");
        _handler = new HttpClientHandler { CookieContainer = _cookies, ServerCertificateCustomValidationCallback = (_, certificate, _, _) => IsTheBox(certificate) };
        Http = new HttpClient(_handler) { BaseAddress = new Uri(Url!.TrimEnd('/') + "/api/v1/"), Timeout = TimeSpan.FromSeconds(60) };
        Http.DefaultRequestHeaders.Add("Sec-Fetch-Site", "same-origin");
    }

    public static string? Url => Environment.GetEnvironmentVariable("BULLSEYE_E2E_URL");

    public static string Recordings => Environment.GetEnvironmentVariable("BULLSEYE_E2E_RECORDINGS") ?? string.Empty;

    /// <summary>The simulated camera with two H.264 streams, as the box reaches it: host and ONVIF port.</summary>
    public static string Camera => Environment.GetEnvironmentVariable("BULLSEYE_E2E_CAMERA") ?? "camera:8581";

    /// <summary>The simulated camera with one H.264 stream, left recording when the test ends.</summary>
    /// <summary>The simulated camera with H.265 streams (cam2), as the box reaches it.</summary>
    public static string HevcCamera => Environment.GetEnvironmentVariable("BULLSEYE_E2E_HEVC_CAMERA") ?? "camera:8582";

    public static string SingleStreamCamera => Environment.GetEnvironmentVariable("BULLSEYE_E2E_SINGLE_CAMERA") ?? "camera:8583";

    /// <summary>The host of the simulated cameras alone, with no port: the moved camera answers ONVIF on 8899, a port the wizard tries without being told.</summary>
    public static string CameraHost => Environment.GetEnvironmentVariable("BULLSEYE_E2E_CAMERA_HOST") ?? "camera";

    /// <summary>The simulated camera served over HTTPS with a self-signed certificate, as the box reaches it.</summary>
    public static string HttpsCamera => Environment.GetEnvironmentVariable("BULLSEYE_E2E_HTTPS_CAMERA") ?? "camera:8443";

    public HttpClient Http { get; }

    public async Task<JsonElement> SendAsync(HttpMethod method, string path, object? body = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        HttpResponseMessage first;
        try
        {
            first = await SendOnceAsync(method, path, body);
        }
        catch (HttpRequestException error) when (WasResetDuringTlsHandshake(error))
        {
            // A new TCP connection to the box's published port was reset while the TLS handshake was
            // being read (WSAECONNRESET), seen on Docker Desktop with nothing in the box's log: the request
            // never reached Kestrel, so nothing was answered and nothing is hidden by trying once more
            // on a fresh socket, with a new request (one cannot be sent twice). Any other failure, and a
            // second reset, still fails the test.
            first = await SendOnceAsync(method, path, body);
        }

        using HttpResponseMessage response = first;
        string text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{method} {path} answered {(int)response.StatusCode}, not {(int)expected}: {text}");
        if (text.Length == 0)
        {
            return default;
        }

        using JsonDocument document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private async Task<HttpResponseMessage> SendOnceAsync(HttpMethod method, string path, object? body)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        return await Http.SendAsync(request);
    }

    /// <summary>A WebSocket to a route of the API, with the session's cookie, as the page's own script would open it.</summary>
    public async Task<ClientWebSocket> SocketAsync(string path)
    {
        try
        {
            return await OpenSocketAsync(path);
        }
        catch (WebSocketException error) when (WasResetDuringTlsHandshake(error))
        {
            // A new TCP connection to the box's published port was reset while the TLS handshake was
            // being read (WSAECONNRESET), twice seen in CI with nothing in the box's log: the request
            // never reached Kestrel, so nothing was answered and nothing is hidden by trying once more
            // on a fresh socket. Any other failure, and a second reset, still fails the test.
            return await OpenSocketAsync(path);
        }
    }

    private static bool WasResetDuringTlsHandshake(Exception error)
    {
        bool tls = false;
        for (Exception? inner = error; inner is not null; inner = inner.InnerException)
        {
            tls |= inner is System.Security.Authentication.AuthenticationException || inner.Message.Contains("SSL connection could not be established", StringComparison.Ordinal);
            if (tls && inner is SocketException { SocketErrorCode: SocketError.ConnectionReset })
            {
                return true;
            }
        }

        return false;
    }

    private async Task<ClientWebSocket> OpenSocketAsync(string path)
    {
        var socket = new ClientWebSocket();
        socket.Options.RemoteCertificateValidationCallback = (_, certificate, _, _) => IsTheBox(certificate);
        socket.Options.SetRequestHeader("Sec-Fetch-Site", "same-origin");
        Uri https = new(Http.BaseAddress!, path);
        // The session cookie is Secure and was set for https://; it is sent by hand so that the wss:// address cannot miss it.
        socket.Options.SetRequestHeader("Cookie", _cookies.GetCookieHeader(https));
        var address = new UriBuilder(https) { Scheme = "wss" }.Uri;
        try
        {
            await socket.ConnectAsync(address, CancellationToken.None);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        return socket;
    }

    public void Dispose()
    {
        Http.Dispose();
        _handler.Dispose();
    }

    private bool IsTheBox(X509Certificate? certificate) =>
        certificate is not null && Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256)) == _thumbprint;
}
