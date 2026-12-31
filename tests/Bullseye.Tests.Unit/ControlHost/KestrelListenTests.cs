using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Bullseye.Control.Host.Hosting;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The control host on a real Kestrel, bound to loopback on ports the system picks: what the
/// in-memory server cannot show (the TLS handshake, the plain-HTTP redirect, a port that is
/// taken). Clients accept the box's certificate by its thumbprint; nothing is installed anywhere.
/// The health probe's five seconds (<see cref="HealthProbe.Timeout"/>) run on <see cref="_probeClock"/>, which these tests never move:
/// late in a full run each loopback request here took about a second, the first well over five, and the probe said the box was down.
/// What is tested is the address the probe asks and what it makes of the answer, not how fast a loaded machine gives it.
/// </summary>
public sealed class KestrelListenTests : IDisposable
{
    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero));
    private readonly ManualTimeProvider _probeClock = new(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero));
    private readonly CapturedLogs _logs = new();

    public void Dispose() => _directory.Dispose();

    private ControlOptions Options(int httpPort = 0) => ControlHostFixture.OptionsFor(_directory.Path, withAdmin: true) with
    {
        Listen = true,
        BindAddress = IPAddress.Loopback,
        HttpPort = httpPort,
        HttpsPort = 0,
        PublicHttpsPort = 9443,
    };

    private WebApplication Build(ControlOptions options) =>
        ControlApp.Build(options, builder => ControlHostFixture.Configure(builder, _time, _logs, testServer: false));

    private static (Uri Https, Uri Http) Addresses(WebApplication app)
    {
        ICollection<string> bound = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
        return (new Uri(bound.Single(address => address.StartsWith("https://", StringComparison.Ordinal))), new Uri(bound.Single(address => address.StartsWith("http://", StringComparison.Ordinal))));
    }

    private static HttpClient Trusting(X509Certificate2 expected, out List<string> seen)
    {
        List<string> thumbprints = [];
        seen = thumbprints;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                {
                    thumbprints.Add(certificate?.GetCertHashString() ?? "none");
                    return certificate is not null && certificate.GetCertHashString() == expected.Thumbprint;
                },
            },
        };
        return new HttpClient(handler);
    }

    [Fact]
    public async Task Https_is_served_with_the_boxs_certificate_and_a_sign_in_gets_a_secure_cookie()
    {
        await using WebApplication app = Build(Options());
        await ListenSetup.StartAsync(app);
        (Uri https, _) = Addresses(app);
        X509Certificate2 served = app.Services.GetRequiredService<ServingCertificate>().Certificate;
        using HttpClient client = Trusting(served, out List<string> seen);

        string session = await client.GetStringAsync(new Uri(https, "api/v1/session"));
        using var signIn = new HttpRequestMessage(HttpMethod.Post, new Uri(https, "api/v1/session"))
        {
            Content = JsonContent.Create(new { username = ControlHostFixture.AdminUser, password = ControlHostFixture.AdminPassword }),
        };
        signIn.Headers.Add("Origin", https.GetLeftPart(UriPartial.Authority));
        using HttpResponseMessage signedIn = await client.SendAsync(signIn);

        Assert.Contains("signedOut", session, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        Assert.True(SetCookie.Named(signedIn, SessionMiddleware.CookieName)!.Has("secure"));
        Assert.All(seen, thumbprint => Assert.Equal(served.Thumbprint, thumbprint));
        Assert.NotEmpty(seen);
        Assert.False(signedIn.Headers.Contains("Server"));
        Assert.False(signedIn.Headers.Contains("Strict-Transport-Security"));
        Assert.Contains(_logs.Lines, line => line.Message.Contains(served.Thumbprint, StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(_directory.Path, "keys", TlsSetup.FileName)));
    }

    [Fact]
    public async Task Plain_http_only_redirects_to_https_on_the_public_port_and_never_sets_a_cookie()
    {
        await using WebApplication app = Build(Options());
        await ListenSetup.StartAsync(app);
        (_, Uri http) = Addresses(app);
        using HttpClient client = Trusting(app.Services.GetRequiredService<ServingCertificate>().Certificate, out _);

        using HttpResponseMessage page = await client.GetAsync(new Uri(http, "live/front-gate?at=2026-10-13T08%3A00%3A00Z"));
        using var signIn = new HttpRequestMessage(HttpMethod.Post, new Uri(http, "api/v1/session"))
        {
            Content = JsonContent.Create(new { username = ControlHostFixture.AdminUser, password = ControlHostFixture.AdminPassword }),
        };
        signIn.Headers.Add("Origin", http.GetLeftPart(UriPartial.Authority));
        using HttpResponseMessage posted = await client.SendAsync(signIn);
        using var ipv6 = new HttpRequestMessage(HttpMethod.Get, new Uri(http, "api/v1/session"));
        ipv6.Headers.Host = "[2001:db8::10]:8080";
        using HttpResponseMessage byIpv6 = await client.SendAsync(ipv6);

        Assert.Equal(HttpStatusCode.Found, page.StatusCode);
        Assert.Equal(new Uri("https://127.0.0.1:9443/live/front-gate?at=2026-10-13T08%3A00%3A00Z"), page.Headers.Location);
        Assert.Equal(HttpStatusCode.TemporaryRedirect, posted.StatusCode);
        Assert.Equal(new Uri("https://127.0.0.1:9443/api/v1/session"), posted.Headers.Location);
        Assert.Empty(SetCookie.Of(posted));
        Assert.DoesNotContain(_logs.Lines, line => line.Message.Contains("signed in", StringComparison.Ordinal));
        Assert.Equal("https://[2001:db8::10]:9443/api/v1/session", byIpv6.Headers.Location!.OriginalString);
    }

    /// <summary>
    /// A browser never lets an answer over plain HTTP replace a <c>Secure</c> cookie of the same name, so the two sign-ins have cookies of
    /// their own; and the one that crossed the network in clear opens nothing over HTTPS.
    /// </summary>
    [Fact]
    public async Task With_plain_http_on_a_sign_in_works_over_it_with_cookies_of_its_own_and_https_is_as_before()
    {
        await using WebApplication app = Build(Options() with { PlainHttp = true });
        await ListenSetup.StartAsync(app);
        (Uri https, Uri http) = Addresses(app);
        using HttpClient client = Trusting(app.Services.GetRequiredService<ServingCertificate>().Certificate, out _);

        async Task<HttpResponseMessage> SignInAt(Uri address)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(address, "api/v1/session"))
            {
                Content = JsonContent.Create(new { username = ControlHostFixture.AdminUser, password = ControlHostFixture.AdminPassword }),
            };
            request.Headers.Add("Origin", address.GetLeftPart(UriPartial.Authority));
            return await client.SendAsync(request);
        }

        async Task<string> SessionAt(Uri address, string cookie)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(address, "api/v1/session"));
            request.Headers.Add("Cookie", cookie);
            using HttpResponseMessage response = await client.SendAsync(request);
            return await response.Content.ReadAsStringAsync();
        }

        using HttpResponseMessage plain = await SignInAt(http);
        using HttpResponseMessage secure = await SignInAt(https);

        Assert.Equal(HttpStatusCode.OK, plain.StatusCode);
        Assert.Equal(HttpStatusCode.OK, secure.StatusCode);
        SetCookie[] clear = [.. SetCookie.Of(plain)];
        Assert.Equal([SessionMiddleware.CookieName + "_http", SessionMiddleware.BrowserCookieName + "_http"], clear.Select(cookie => cookie.Name));
        Assert.All(clear, cookie => Assert.False(cookie.Has("secure")));
        Assert.All(clear, cookie => Assert.True(cookie.Has("httponly")));
        SetCookie kept = SetCookie.Named(secure, SessionMiddleware.CookieName)!;
        Assert.True(kept.Has("secure"));

        Assert.Contains("\"signedIn\"", await SessionAt(http, $"{clear[0].Name}={clear[0].Value}"), StringComparison.Ordinal);
        Assert.Contains("\"signedOut\"", await SessionAt(https, $"{clear[0].Name}={clear[0].Value}"), StringComparison.Ordinal);
        // Whoever read it off the network may send it under the name HTTPS reads.
        Assert.Contains("\"signedOut\"", await SessionAt(https, $"{SessionMiddleware.CookieName}={clear[0].Value}"), StringComparison.Ordinal);
        Assert.Contains(_logs.Lines, line => line.Level == LogLevel.Warning && line.Message.Contains("BULLSEYE_PLAIN_HTTP", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_phone_downloads_the_local_ca_over_https_without_a_session_and_plain_http_is_sent_to_https()
    {
        await using WebApplication app = Build(Options());
        await ListenSetup.StartAsync(app);
        (Uri https, Uri http) = Addresses(app);
        ServingCertificate serving = app.Services.GetRequiredService<ServingCertificate>();
        using HttpClient client = Trusting(serving.Certificate, out _);

        using HttpResponseMessage download = await client.GetAsync(new Uri(https, "api/v1/network/ca.crt"));
        using HttpResponseMessage plain = await client.GetAsync(new Uri(http, "api/v1/network/ca.crt"));
        using HttpResponseMessage plainText = await client.GetAsync(new Uri(http, "api/v1/network/ca.pem"));
        byte[] body = await download.Content.ReadAsByteArrayAsync();
        using X509Certificate2 downloaded = X509CertificateLoader.LoadCertificate(body);

        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("application/x-x509-ca-cert", download.Content.Headers.ContentType!.ToString());
        Assert.Equal("inline; filename=\"bullseye-ca.crt\"", download.Content.Headers.ContentDisposition!.ToString());
        Assert.Equal(serving.Authority!.RawData, body);
        Assert.False(serving.Authority.HasPrivateKey);
        Assert.True(downloaded.Extensions.OfType<X509BasicConstraintsExtension>().Single().CertificateAuthority);
        Assert.Equal(downloaded.Subject, serving.Certificate.Issuer);
        Assert.Equal(HttpStatusCode.Found, plain.StatusCode);
        Assert.Equal(new Uri("https://127.0.0.1:9443/api/v1/network/ca.crt"), plain.Headers.Location);
        Assert.Equal(HttpStatusCode.Found, plainText.StatusCode);
        Assert.Equal(new Uri("https://127.0.0.1:9443/api/v1/network/ca.pem"), plainText.Headers.Location);
        string fingerprint = LocalAuthority.Fingerprint(downloaded);
        Assert.Matches("^([0-9A-F]{2}:){31}[0-9A-F]{2}$", fingerprint);
        Assert.Single(_logs.Lines, line => line.Level == LogLevel.Information && line.Message.Contains(fingerprint, StringComparison.Ordinal));
        Assert.DoesNotContain(_logs.Lines, line => line.Message.Contains("ends", StringComparison.Ordinal) && line.Message.Contains("local CA", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_local_ca_with_less_than_a_year_left_is_warned_about_at_start()
    {
        await using (WebApplication first = Build(Options()))
        {
            Assert.NotNull(first.Services.GetRequiredService<ServingCertificate>().Authority);
        }

        _time.Advance(TimeSpan.FromDays(3400));
        await using WebApplication later = Build(Options());

        Assert.NotNull(later.Services.GetRequiredService<ServingCertificate>().Authority);
        Assert.Single(_logs.Lines, line => line.Level == LogLevel.Warning && line.Message.Contains("local CA", StringComparison.Ordinal) && line.Message.Contains("every phone", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_public_name_listed_for_the_certificate_is_left_out_and_logged_and_the_server_still_starts()
    {
        await using WebApplication app = Build(Options() with { Hostnames = ["nvr.example.com", "nvr.lan"] });
        await ListenSetup.StartAsync(app);
        X509Certificate2 served = app.Services.GetRequiredService<ServingCertificate>().Certificate;
        string[] names = [.. served.Extensions.OfType<X509SubjectAlternativeNameExtension>().Single().EnumerateDnsNames()];

        Assert.DoesNotContain("nvr.example.com", names);
        Assert.Contains("nvr.lan", names);
        Assert.Single(_logs.Lines, line => line.Level == LogLevel.Warning && line.Message.Contains("nvr.example.com", StringComparison.Ordinal) && line.Message.Contains("reverse proxy", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_self_signed_certificate_from_before_the_local_ca_is_replaced_at_start_and_that_is_logged_once()
    {
        string keys = Path.Combine(_directory.Path, "keys");
        Directory.CreateDirectory(keys);
        using (var key = ECDsa.Create(ECCurve.NamedCurves.nistP256))
        using (X509Certificate2 old = new CertificateRequest("CN=Bullseye", key, HashAlgorithmName.SHA256).CreateSelfSigned(_time.GetUtcNow().AddDays(-10), _time.GetUtcNow().AddDays(800)))
        {
            File.WriteAllBytes(Path.Combine(keys, TlsSetup.FileName), old.Export(X509ContentType.Pkcs12));
        }

        string issuer;
        await using (WebApplication first = Build(Options()))
        {
            issuer = first.Services.GetRequiredService<ServingCertificate>().Certificate.Issuer;
        }

        await using (WebApplication second = Build(Options()))
        {
            Assert.Equal(issuer, second.Services.GetRequiredService<ServingCertificate>().Certificate.Issuer);
        }

        Assert.StartsWith("CN=Bullseye local CA ", issuer, StringComparison.Ordinal);
        Assert.Single(_logs.Lines, line => line.Level == LogLevel.Information && line.Message.Contains("replaced by one issued by the server's local CA", StringComparison.Ordinal));
    }

    /// <summary>The allow-list comes first: a redirect never names a host that was not vetted.</summary>
    [Fact]
    public async Task Plain_http_by_a_name_that_is_not_the_boxs_is_refused_and_not_redirected()
    {
        await using WebApplication app = Build(Options());
        await ListenSetup.StartAsync(app);
        (_, Uri http) = Addresses(app);
        using HttpClient client = Trusting(app.Services.GetRequiredService<ServingCertificate>().Certificate, out _);

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(http, "/"));
        request.Headers.Host = "rebound.example";
        using HttpResponseMessage response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task Behind_a_proxy_only_plain_http_is_served_and_no_certificate_is_made()
    {
        ControlOptions options = Options() with { ProxyMode = true, TrustedProxies = ["127.0.0.1"], Hostnames = ["cams.example"] };
        await using WebApplication app = Build(options);
        await ListenSetup.StartAsync(app);
        string bound = Assert.Single(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses);
        using var client = new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false });

        using var signIn = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(bound), "api/v1/session"))
        {
            Content = JsonContent.Create(new { username = ControlHostFixture.AdminUser, password = ControlHostFixture.AdminPassword }),
        };
        signIn.Headers.Add("X-Forwarded-Proto", "https");
        signIn.Headers.Add("X-Forwarded-Host", "cams.example");
        signIn.Headers.Add("X-Forwarded-For", "198.51.100.7");
        signIn.Headers.Add("Origin", "https://cams.example");
        using HttpResponseMessage signedIn = await client.SendAsync(signIn);

        Assert.StartsWith("http://", bound, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        Assert.True(SetCookie.Named(signedIn, SessionMiddleware.CookieName)!.Has("secure"));
        Assert.Null(app.Services.GetService<ServingCertificate>());
        Assert.False(File.Exists(Path.Combine(_directory.Path, "keys", TlsSetup.FileName)));
        Assert.Contains(_logs.Lines, line => line.Message.Contains("signed in from 198.51.100.7", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_port_that_is_taken_stops_the_start_with_a_plain_message()
    {
        using var taken = new TcpListener(IPAddress.Loopback, 0);
        taken.Start();
        int port = ((IPEndPoint)taken.LocalEndpoint).Port;
        await using WebApplication app = Build(Options(httpPort: port));

        ControlStartException refused = await Assert.ThrowsAsync<ControlStartException>(() => ListenSetup.StartAsync(app));

        Assert.Contains(port.ToString(System.Globalization.CultureInfo.InvariantCulture), refused.Message, StringComparison.Ordinal);
        Assert.Contains("BULLSEYE_HTTP_PORT", refused.Message, StringComparison.Ordinal);
        Assert.Contains(_logs.Lines, line => line.Level == LogLevel.Critical && line.Message.Contains("cannot listen", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_health_probe_asks_the_running_box_over_https_on_the_loopback_and_fails_once_it_is_gone()
    {
        ControlOptions options;
        await using (WebApplication app = Build(Options()))
        {
            await ListenSetup.StartAsync(app);
            options = Options() with { HttpsPort = Addresses(app).Https.Port };

            Assert.Equal(0, await HealthProbe.RunAsync(options, _probeClock));
            await app.StopAsync();
        }

        Assert.Equal(1, await HealthProbe.RunAsync(options, _probeClock));
    }

    [Fact]
    public async Task Behind_a_proxy_the_health_probe_asks_the_plain_port_under_the_base_path()
    {
        ControlOptions proxied = Options() with { ProxyMode = true, TrustedProxies = ["192.0.2.1"], Hostnames = ["cams.example"], BasePath = "/bullseye" };
        await using WebApplication app = Build(proxied);
        await ListenSetup.StartAsync(app);
        string bound = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        ControlOptions options = proxied with { HttpPort = new Uri(bound).Port };

        Assert.Equal(new Uri($"http://127.0.0.1:{options.HttpPort}/bullseye/api/v1/health/ready"), HealthProbe.AddressFor(options));
        Assert.Equal(0, await HealthProbe.RunAsync(options, _probeClock));

        // Without the base path the box answers 404, which is not healthy.
        Assert.Equal(1, await HealthProbe.RunAsync(options with { BasePath = string.Empty }, _probeClock));
    }
}
