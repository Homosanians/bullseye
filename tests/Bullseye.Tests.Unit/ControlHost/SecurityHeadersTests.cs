using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The Content-Security-Policy and HSTS (security audit 2026-11-14, findings 1 and 4), and the OpenAPI document behind a session
/// (finding 5).
/// </summary>
public class SecurityHeadersTests
{
    private static readonly IPAddress Proxy = IPAddress.Parse("192.0.2.1");

    private static Func<ControlOptions, ControlOptions> WithWebApp(Func<ControlOptions, ControlOptions>? more = null) => options =>
    {
        Directory.CreateDirectory(Path.Combine(options.WebRoot, "assets"));
        File.WriteAllText(Path.Combine(options.WebRoot, "index.html"), "<!doctype html><title>Bullseye</title>");
        File.WriteAllText(Path.Combine(options.WebRoot, "assets", "index-abc.js"), "export {};");
        File.WriteAllText(Path.Combine(options.WebRoot, "sw.js"), "self.addEventListener('push', () => {});");
        return more?.Invoke(options) ?? options;
    };

    private static Func<ControlOptions, ControlOptions> BehindProxy(Func<ControlOptions, ControlOptions>? more = null) => WithWebApp(options =>
    {
        options = options with { ProxyMode = true, TrustedProxies = ["192.0.2.1"], Hostnames = ["bullseye.test", "cams.example"] };
        return more?.Invoke(options) ?? options;
    });

    /// <summary>The user's own certificate. With nothing listening (the fixture's) the file is never read.</summary>
    private static ControlOptions OwnCertificate(ControlOptions options) => options with { TlsCertificateFile = "/certs/fullchain.pem" };

    private static string? Csp(HttpResponseMessage response, string name = SecurityHeaders.ReportOnlyHeader) =>
        response.Headers.TryGetValues(name, out IEnumerable<string>? values) ? Assert.Single(values) : null;

    private static string? Hsts(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Strict-Transport-Security", out IEnumerable<string>? values) ? Assert.Single(values) : null;

    private static HttpRequestMessage Forwarded(string path, string proto, string host = "cams.example")
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("X-Forwarded-Proto", proto);
        request.Headers.Add("X-Forwarded-Host", host);
        request.Headers.Add("X-Forwarded-For", "198.51.100.7");
        return request;
    }

    [Theory]
    [InlineData("")]
    [InlineData("index.html")]
    [InlineData("assets/index-abc.js")]
    [InlineData("sw.js")]
    [InlineData("api/v1/session")]
    [InlineData("api/v1/no-such-thing")]
    public async Task Every_answer_carries_the_policy_report_only_by_default(string path)
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(null, withAdmin: true, https: true, options: WithWebApp());

        using HttpResponseMessage response = await host.Client.GetAsync(path);

        Assert.True(response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NotFound, $"{response.StatusCode}");
        Assert.Equal(SecurityHeaders.Policy("wss://bullseye.test"), Csp(response));
        Assert.Null(Csp(response, SecurityHeaders.EnforcedHeader));
        Assert.Contains("connect-src 'self' wss://bullseye.test;", Csp(response), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Enforced_it_is_sent_under_its_own_name_only()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(null, withAdmin: true, https: true, options: WithWebApp(options => options with { EnforceContentSecurityPolicy = true }));

        using HttpResponseMessage page = await host.Client.GetAsync("");
        using HttpResponseMessage api = await host.Client.GetAsync("api/v1/session");

        Assert.Equal(SecurityHeaders.Policy("wss://bullseye.test"), Csp(page, SecurityHeaders.EnforcedHeader));
        Assert.Equal(SecurityHeaders.Policy("wss://bullseye.test"), Csp(api, SecurityHeaders.EnforcedHeader));
        Assert.Null(Csp(page));
    }

    [Fact]
    public void The_policy_is_the_audits()
    {
        Assert.Equal(
            "default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; worker-src 'self'; style-src 'self'; img-src 'self' blob: data:; "
            + "media-src 'self' blob:; font-src 'self' data:; connect-src 'self' wss://cams.example:9443; manifest-src 'self'; object-src 'none'; "
            + "base-uri 'self'; form-action 'self'; frame-ancestors 'none'",
            SecurityHeaders.Policy("wss://cams.example:9443"));
    }

    /// <summary>A refused name is the client's to choose: the refusal carries the policy, without the name.</summary>
    [Fact]
    public async Task A_refusal_for_an_unknown_name_carries_the_policy_without_that_name()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(null, withAdmin: true, https: true, options: WithWebApp());
        using var request = new HttpRequestMessage(HttpMethod.Get, "");
        request.Headers.Host = "rebound.example";

        using HttpResponseMessage response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(SecurityHeaders.Policy(null), Csp(response));
        Assert.DoesNotContain("rebound", Csp(response), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Behind_a_proxy_the_socket_source_is_the_browsers_host_and_scheme()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: BehindProxy(options => options with { BasePath = "/bullseye" }));
        HttpClient proxy = host.NewBrowser(Proxy);

        using HttpResponseMessage https = await proxy.SendAsync(Forwarded("bullseye/", "https", "cams.example:9443"));
        using HttpResponseMessage http = await proxy.SendAsync(Forwarded("bullseye/api/v1/session", "http"));

        Assert.Equal(HttpStatusCode.OK, https.StatusCode);
        Assert.Contains("connect-src 'self' wss://cams.example:9443;", Csp(https), StringComparison.Ordinal);
        Assert.Contains("connect-src 'self' ws://cams.example;", Csp(http), StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_the_boxs_own_local_ca_no_hsts_is_sent()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(null, withAdmin: true, https: true, options: WithWebApp());

        using HttpResponseMessage page = await host.Client.GetAsync("");

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Null(Hsts(page));
    }

    [Fact]
    public async Task With_the_users_own_certificate_https_answers_carry_hsts_for_a_year_and_no_more()
    {
        await using ControlHostFixture secure = await ControlHostFixture.StartAsync(null, withAdmin: true, https: true, options: WithWebApp(OwnCertificate));
        await using ControlHostFixture plain = await ControlHostFixture.StartAsync(null, withAdmin: true, https: false, options: WithWebApp(OwnCertificate));

        using HttpResponseMessage page = await secure.Client.GetAsync("");
        using HttpResponseMessage api = await secure.Client.GetAsync("api/v1/session");
        using HttpResponseMessage overPlain = await plain.Client.GetAsync("");

        Assert.Equal("max-age=31536000", Hsts(page));
        Assert.Equal("max-age=31536000", Hsts(api));
        Assert.Null(Hsts(overPlain));
    }

    [Fact]
    public async Task With_plain_http_served_too_a_browser_is_told_to_forget_https_alone()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(null, withAdmin: true, https: true, options: options => WithWebApp(OwnCertificate)(options) with { PlainHttp = true });

        using HttpResponseMessage page = await host.Client.GetAsync("");

        Assert.Equal("max-age=0", Hsts(page));
    }

    [Theory]
    [InlineData("https", "max-age=31536000")]
    [InlineData("http", null)]
    public async Task Behind_a_proxy_hsts_follows_the_scheme_the_listed_proxy_forwards(string proto, string? expected)
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: BehindProxy());
        HttpClient proxy = host.NewBrowser(Proxy);

        using HttpResponseMessage page = await proxy.SendAsync(Forwarded("", proto));

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal(expected, Hsts(page));
    }

    /// <summary>Loopback is served behind a proxy with its forwarded headers ignored; an unlisted address is refused. Neither gets HSTS.</summary>
    [Fact]
    public async Task Behind_a_proxy_https_claimed_by_anyone_but_a_listed_proxy_gets_no_hsts()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: BehindProxy());

        using HttpResponseMessage loopback = await host.NewBrowser(IPAddress.Loopback).SendAsync(Forwarded("", "https", "bullseye.test"));
        using HttpResponseMessage stranger = await host.NewBrowser(IPAddress.Parse("192.0.2.99")).SendAsync(Forwarded("", "https"));

        Assert.Equal(HttpStatusCode.OK, loopback.StatusCode);
        Assert.Null(Hsts(loopback));
        Assert.Equal(HttpStatusCode.Forbidden, stranger.StatusCode);
        Assert.Null(Hsts(stranger));
        Assert.NotNull(Csp(stranger));
    }

    /// <summary>The exception handler clears the headers before it writes the 500: they are all written again as it starts.</summary>
    [Fact]
    public async Task A_500_problem_answer_carries_every_security_header()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(
            null,
            withAdmin: true,
            https: true,
            app => app.MapGet("/boom", (HttpContext _) => throw new InvalidOperationException("boom")),
            options: OwnCertificate);

        using HttpResponseMessage response = await host.Client.GetAsync("boom");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("DENY", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
        Assert.Equal("same-origin", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
        Assert.Equal(SecurityHeaders.Policy("wss://bullseye.test"), Csp(response));
        Assert.Equal(SecurityHeaders.Hsts, Hsts(response));
    }

    [Fact]
    public async Task The_openapi_document_needs_a_session()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        using HttpResponseMessage response = await host.Client.GetAsync("openapi/v1.json");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.DoesNotContain("/api/v1/", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Role.Viewer)]
    [InlineData(Role.Editor)]
    public async Task The_openapi_document_is_refused_to_anyone_but_an_admin(Role role)
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        host.Services.GetRequiredService<AccountStore>().CreateUser(new NewUser("userf", null, role, PermissionRules.DefaultFor(role), CameraScope.All, CameraScope.None, "a-long-enough-password"));
        HttpClient userf = host.NewBrowser();
        using HttpResponseMessage signedIn = await userf.PostAsJsonAsync("api/v1/session", new { username = "userf", password = "a-long-enough-password" });
        signedIn.EnsureSuccessStatusCode();

        using HttpResponseMessage response = await userf.GetAsync("openapi/v1.json");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("urn:bullseye:problem:forbidden", JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("type").GetString());
    }

    [Fact]
    public async Task The_openapi_document_is_served_to_an_admin()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();

        using HttpResponseMessage response = await host.Client.GetAsync("openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("paths").TryGetProperty("/api/v1/session", out _));
    }
}
