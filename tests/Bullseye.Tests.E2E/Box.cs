using System.Net;
using System.Net.Http.Json;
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
    private readonly Lock _gate = new();
    private string? _pinned;

    public Box()
    {
        // The certificate is the box's self-made one, which this machine does not trust: the first
        // one seen is taken as the box's, and every later connection must present the same.
        _handler = new HttpClientHandler { CookieContainer = _cookies, ServerCertificateCustomValidationCallback = (_, certificate, _, _) => IsTheBox(certificate) };
        Http = new HttpClient(_handler) { BaseAddress = new Uri(Url!.TrimEnd('/') + "/api/v1/"), Timeout = TimeSpan.FromSeconds(60) };
        Http.DefaultRequestHeaders.Add("Sec-Fetch-Site", "same-origin");
    }

    public static string? Url => Environment.GetEnvironmentVariable("BULLSEYE_E2E_URL");

    public static string Recordings => Environment.GetEnvironmentVariable("BULLSEYE_E2E_RECORDINGS") ?? string.Empty;

    /// <summary>The simulated camera with two H.264 streams, as the box reaches it: host and ONVIF port.</summary>
    public static string Camera => Environment.GetEnvironmentVariable("BULLSEYE_E2E_CAMERA") ?? "camera:8581";

    /// <summary>The simulated camera with one H.264 stream, left recording when the test ends.</summary>
    public static string SingleStreamCamera => Environment.GetEnvironmentVariable("BULLSEYE_E2E_SINGLE_CAMERA") ?? "camera:8583";

    public HttpClient Http { get; }

    public async Task<JsonElement> SendAsync(HttpMethod method, string path, object? body = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        using HttpResponseMessage response = await Http.SendAsync(request);
        string text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{method} {path} answered {(int)response.StatusCode}, not {(int)expected}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>A WebSocket to a route of the API, with the session's cookie, as the page's own script would open it.</summary>
    public async Task<ClientWebSocket> SocketAsync(string path)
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

    private bool IsTheBox(X509Certificate? certificate)
    {
        if (certificate is null)
        {
            return false;
        }

        string presented = Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256));
        lock (_gate)
        {
            _pinned ??= presented;
            return _pinned == presented;
        }
    }

    public void Dispose()
    {
        Http.Dispose();
        _handler.Dispose();
    }
}
