using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Host.Hosting;
using Bullseye.Tests.Unit.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The listen options, and proxy mode through the fixture: forwarded headers believed from a
/// listed proxy and from nobody else. The fixture's <see cref="ControlHostFixture.Client"/> comes
/// from <see cref="ControlHostFixture.DefaultAddress"/>; a proxy is a browser at the proxy's address.
/// </summary>
public class ListenSetupTests
{
    private static readonly IPAddress Proxy = IPAddress.Parse("192.0.2.1");

    private static ControlOptions From(params (string Name, string Value)[] variables)
    {
        var all = variables.ToDictionary(variable => variable.Name, variable => variable.Value, StringComparer.Ordinal);
        return ControlOptions.FromEnvironment(name => all.GetValueOrDefault(name));
    }

    private static Func<ControlOptions, ControlOptions> BehindProxy(params string[] proxies) => options => options with
    {
        ProxyMode = true,
        TrustedProxies = proxies.Length > 0 ? proxies : ["192.0.2.1"],
        Hostnames = ["bullseye.test", "cams.example"],
    };

    private static HttpRequestMessage SignIn(string path = "api/v1/session", string? password = null) =>
        new(HttpMethod.Post, path) { Content = JsonContent.Create(new { username = ControlHostFixture.AdminUser, password = password ?? ControlHostFixture.AdminPassword }) };

    private static HttpRequestMessage Forwarded(HttpRequestMessage request, string proto, string host, string? origin = null, string? client = null)
    {
        request.Headers.Add("X-Forwarded-Proto", proto);
        request.Headers.Add("X-Forwarded-Host", host);
        request.Headers.Add("X-Forwarded-For", client ?? "198.51.100.7");
        request.Headers.Add("Origin", origin ?? $"{proto}://{host}");
        return request;
    }

    private static string? ProblemType(string text) => JsonDocument.Parse(text).RootElement.GetProperty("type").GetString();

    [Fact]
    public void Without_variables_the_box_is_reached_directly_on_8443_with_a_redirect_on_8080()
    {
        ControlOptions options = From();

        Assert.Equal((8443, 8080, 443), (options.HttpsPort, options.HttpPort, options.PublicHttpsPort));
        Assert.False(options.ProxyMode);
        Assert.False(options.PlainHttp);
        Assert.Empty(options.TrustedProxies);
        Assert.Equal(string.Empty, options.BasePath);
        Assert.Null(options.TlsCertificateFile);
        Assert.Null(options.TlsKeyFile);
        Assert.True(options.Listen);
    }

    [Fact]
    public void The_environment_gives_the_ports_the_proxies_and_the_base_path()
    {
        ControlOptions options = From(
            ("BULLSEYE_PROXY", "1"),
            ("BULLSEYE_TRUSTED_PROXIES", "192.0.2.1, 198.51.100.0/24,2001:db8::/32"),
            ("BULLSEYE_BASE_PATH", "bullseye/"),
            ("BULLSEYE_HTTP_PORT", "9000"));

        Assert.True(options.ProxyMode);
        Assert.Equal(["192.0.2.1", "198.51.100.0/24", "2001:db8::/32"], options.TrustedProxies);
        Assert.Equal("/bullseye", options.BasePath);
        Assert.Equal((9000, 8443, 443), (options.HttpPort, options.HttpsPort, options.PublicHttpsPort));
        Assert.Contains("198.51.100.0/24", options.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_certificate_files_and_the_ports_of_the_direct_mode_are_read()
    {
        ControlOptions options = From(
            ("BULLSEYE_TLS_CERT", "/certs/fullchain.pem"),
            ("BULLSEYE_TLS_KEY", "/certs/privkey.pem"),
            ("BULLSEYE_HTTPS_PORT", "443"),
            ("BULLSEYE_HTTP_PORT", "80"),
            ("BULLSEYE_PUBLIC_HTTPS_PORT", "8443"),
            ("BULLSEYE_PROXY", "0"),
            ("BULLSEYE_BASE_PATH", "/"));

        Assert.Equal(("/certs/fullchain.pem", "/certs/privkey.pem"), (options.TlsCertificateFile, options.TlsKeyFile));
        Assert.Equal((443, 80, 8443), (options.HttpsPort, options.HttpPort, options.PublicHttpsPort));
        Assert.False(options.ProxyMode);
        Assert.Equal(string.Empty, options.BasePath);
    }

    [Theory]
    [InlineData("BULLSEYE_HTTPS_PORT", "0")]
    [InlineData("BULLSEYE_HTTPS_PORT", "65536")]
    [InlineData("BULLSEYE_HTTP_PORT", "http")]
    [InlineData("BULLSEYE_HTTP_PORT", "+80")]
    [InlineData("BULLSEYE_HTTP_PORT", "8443")]
    [InlineData("BULLSEYE_PUBLIC_HTTPS_PORT", "-1")]
    [InlineData("BULLSEYE_PROXY", "yes")]
    [InlineData("BULLSEYE_PLAIN_HTTP", "yes")]
    [InlineData("BULLSEYE_TRUSTED_PROXIES", "192.0.2.1")]
    [InlineData("BULLSEYE_BASE_PATH", "/bullseye")]
    [InlineData("BULLSEYE_TLS_KEY", "/certs/privkey.pem")]
    public void A_value_that_cannot_be_used_stops_the_start_and_names_the_variable(string name, string value)
    {
        ControlStartException refused = Assert.Throws<ControlStartException>(() => From((name, value)));

        Assert.Contains(name, refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("192.0.2.1,")]
    [InlineData("192.0.2.300")]
    [InlineData("127.1")]
    [InlineData("198.51.100.5/24")]
    [InlineData("198.51.100.0/33")]
    [InlineData("198.51.100.0/")]
    [InlineData("fe80::1%eth0")]
    [InlineData("proxy.lan")]
    [InlineData("0.0.0.0/0")]
    [InlineData("::/0")]
    [InlineData("*")]
    public void Proxy_mode_without_a_usable_list_of_proxies_stops_the_start(string proxies)
    {
        ControlStartException refused = Assert.Throws<ControlStartException>(() => From(("BULLSEYE_PROXY", "1"), ("BULLSEYE_TRUSTED_PROXIES", proxies)));

        Assert.Contains("BULLSEYE_TRUSTED_PROXIES", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("bull seye")]
    [InlineData("/a//b")]
    [InlineData("/../etc")]
    [InlineData("/a/./b")]
    [InlineData("/bullseye?x=1")]
    [InlineData("/bulls%65ye")]
    public void A_base_path_that_is_not_plain_segments_stops_the_start(string path)
    {
        ControlStartException refused = Assert.Throws<ControlStartException>(() => From(("BULLSEYE_PROXY", "1"), ("BULLSEYE_TRUSTED_PROXIES", "192.0.2.1"), ("BULLSEYE_BASE_PATH", path)));

        Assert.Contains("BULLSEYE_BASE_PATH", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_certificate_of_ones_own_behind_a_proxy_stops_the_start()
    {
        ControlStartException refused = Assert.Throws<ControlStartException>(() => From(("BULLSEYE_PROXY", "1"), ("BULLSEYE_TRUSTED_PROXIES", "192.0.2.1"), ("BULLSEYE_TLS_CERT", "/certs/fullchain.pem")));

        Assert.Contains("BULLSEYE_TLS_CERT", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("0", false)]
    [InlineData("", false)]
    public void Plain_http_is_served_only_when_it_is_asked_for(string value, bool served) =>
        Assert.Equal(served, From(("BULLSEYE_PLAIN_HTTP", value)).PlainHttp);

    [Fact]
    public void Plain_http_for_the_local_network_behind_a_proxy_stops_the_start()
    {
        ControlStartException refused = Assert.Throws<ControlStartException>(() => From(("BULLSEYE_PROXY", "1"), ("BULLSEYE_TRUSTED_PROXIES", "192.0.2.1"), ("BULLSEYE_PLAIN_HTTP", "1")));

        Assert.Contains("BULLSEYE_PLAIN_HTTP", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.0.9", true)]
    [InlineData("172.31.255.9", true)]
    [InlineData("192.168.7.8", true)]
    [InlineData("::ffff:192.168.7.8", true)]
    [InlineData("169.254.3.4", true)]
    [InlineData("fd12:3456::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("198.51.100.7", false)]
    [InlineData("::ffff:198.51.100.7", false)]
    [InlineData("2001:db8::7", false)]
    public void The_local_network_is_the_private_and_link_local_addresses(string address, bool local) =>
        Assert.Equal(local, ListenSetup.IsLocalNetwork(IPAddress.Parse(address)));

    [Fact]
    public void A_connection_without_an_address_is_not_the_local_network() => Assert.False(ListenSetup.IsLocalNetwork(null));

    [Fact]
    public async Task With_plain_http_on_the_local_network_is_served_and_anyone_else_is_sent_to_https()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: options => options with { Listen = true, PlainHttp = true });

        using HttpResponseMessage near = await host.NewBrowser(IPAddress.Parse("10.1.2.3")).SendAsync(SignIn());
        using HttpResponseMessage far = await host.NewBrowser(IPAddress.Parse("198.51.100.7")).SendAsync(SignIn());

        Assert.Equal(HttpStatusCode.OK, near.StatusCode);
        Assert.Equal(HttpStatusCode.TemporaryRedirect, far.StatusCode);
        Assert.Equal("https", far.Headers.Location!.Scheme);
        Assert.Empty(SetCookie.Of(far));
    }

    [Fact]
    public void Behind_a_proxy_the_http_port_may_be_the_one_named_for_https()
    {
        ControlOptions options = From(("BULLSEYE_PROXY", "1"), ("BULLSEYE_TRUSTED_PROXIES", "192.0.2.1"), ("BULLSEYE_HTTP_PORT", "8443"));

        Assert.Equal(8443, options.HttpPort);
    }

    /// <summary>A TLS-terminating proxy at a listed address: the browser's https, host and address are the request's own.</summary>
    [Fact]
    public async Task Behind_a_trusted_proxy_a_sign_in_works_with_a_secure_cookie_and_the_browsers_address()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: BehindProxy());
        HttpClient proxy = host.NewBrowser(Proxy);

        using HttpResponseMessage response = await proxy.SendAsync(Forwarded(SignIn(), "https", "cams.example"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        SetCookie session = SetCookie.Named(response, SessionMiddleware.CookieName)!;
        Assert.True(session.Has("secure"));
        Assert.Equal("/", session["path"]);
        Assert.True(SetCookie.Named(response, SessionMiddleware.BrowserCookieName)!.Has("secure"));
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("signed in from 198.51.100.7", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_throttle_counts_the_forwarded_address_so_one_browser_behind_the_proxy_does_not_lock_out_another()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: BehindProxy());
        HttpClient proxy = host.NewBrowser(Proxy);
        for (int attempt = 0; attempt < 12; attempt++)
        {
            using HttpResponseMessage wrong = await proxy.SendAsync(Forwarded(SignIn(password: "wrong-password"), "https", "cams.example", client: "198.51.100.66"));
        }

        using HttpResponseMessage guesser = await proxy.SendAsync(Forwarded(SignIn(password: "wrong-password"), "https", "cams.example", client: "198.51.100.66"));
        using HttpResponseMessage owner = await proxy.SendAsync(Forwarded(SignIn(), "https", "cams.example", client: "198.51.100.7"));

        Assert.Equal(HttpStatusCode.TooManyRequests, guesser.StatusCode);
        Assert.Equal(HttpStatusCode.OK, owner.StatusCode);
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("from 198.51.100.66 was", StringComparison.Ordinal));
        Assert.DoesNotContain(host.Logs.Lines, line => line.Message.Contains(Proxy.ToString(), StringComparison.Ordinal) && line.Message.Contains("sign-in", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_proxy_on_another_port_forwards_the_port_with_the_host_and_the_origin_matches()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: BehindProxy());
        HttpClient proxy = host.NewBrowser(Proxy);

        using HttpResponseMessage withPort = await proxy.SendAsync(Forwarded(SignIn(), "https", "cams.example:9443"));

        // A proxy that drops the port from the host (nginx's $host) makes every change look cross-site: the install page says to forward it.
        using HttpResponseMessage portDropped = await proxy.SendAsync(Forwarded(SignIn(), "https", "cams.example", origin: "https://cams.example:9443"));

        Assert.Equal(HttpStatusCode.OK, withPort.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, portDropped.StatusCode);
        Assert.Equal("urn:bullseye:problem:cross-origin", ProblemType(await portDropped.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task A_proxy_in_a_listed_network_is_trusted_and_one_written_as_ipv6_is_the_same_address()
    {
        await using ControlHostFixture network = await ControlHostFixture.StartAsync(options: BehindProxy("192.0.2.0/24"));
        await using ControlHostFixture single = await ControlHostFixture.StartAsync(options: BehindProxy("192.0.2.1"));

        using HttpResponseMessage fromNetwork = await network.NewBrowser(IPAddress.Parse("192.0.2.77")).SendAsync(Forwarded(SignIn(), "https", "cams.example"));
        using HttpResponseMessage fromMapped = await single.NewBrowser(Proxy.MapToIPv6()).SendAsync(Forwarded(SignIn(), "https", "cams.example"));

        Assert.Equal(HttpStatusCode.OK, fromNetwork.StatusCode);
        Assert.Equal(HttpStatusCode.OK, fromMapped.StatusCode);
    }


    /// <summary>
    /// Behind a proxy, the plain port serves the listed proxies and the box itself only: a LAN
    /// browser that comes straight to it is refused, forwarded headers or not, before any page or
    /// sign-in, so no password is typed into a page over plain HTTP.
    /// </summary>
    [Fact]
    public async Task A_connection_from_an_address_that_is_not_a_listed_proxy_is_refused()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: BehindProxy());

        // The default client is 192.0.2.10, not the listed proxy.
        using HttpResponseMessage spoofed = await host.Client.SendAsync(Forwarded(SignIn(), "https", "cams.example"));
        using HttpResponseMessage page = await host.Client.GetAsync("");
        using HttpResponseMessage session = await host.Client.GetAsync("api/v1/session");
        string text = await spoofed.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Forbidden, spoofed.StatusCode);
        Assert.Equal("urn:bullseye:problem:not-through-proxy", ProblemType(text));
        Assert.Contains("proxy", JsonDocument.Parse(text).RootElement.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("cams.example", text, StringComparison.Ordinal);
        Assert.DoesNotContain("192.0.2.10", text, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, page.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, session.StatusCode);
        Assert.Empty(SetCookie.Of(spoofed));
        Assert.DoesNotContain(host.Logs.Lines, line => line.Message.Contains("signed in", StringComparison.Ordinal) || line.Message.Contains("was refused: wrong user name", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Each_connection_refused_off_the_proxy_is_counted()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: BehindProxy());
        using var measured = new MeterReadings(host.Services.GetRequiredService<System.Diagnostics.Metrics.Meter>());

        await host.NewBrowser(IPAddress.Parse("198.51.100.20")).GetAsync("api/v1/session");
        await host.NewBrowser(IPAddress.Parse("2001:db8::20")).GetAsync("");

        Assert.Equal(2, measured.Sum("bullseye.control.api.refusals", "reason", "not_through_proxy"));
    }

    /// <summary>The box's own health check comes over loopback: it is served, and whatever forwarded headers it carries are ignored.</summary>
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    public async Task Loopback_is_served_behind_a_proxy_and_its_forwarded_headers_are_ignored(string loopback)
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: BehindProxy());
        HttpClient local = host.NewBrowser(IPAddress.Parse(loopback));

        using HttpResponseMessage session = await local.GetAsync("api/v1/session");
        using HttpResponseMessage spoofed = await local.SendAsync(Forwarded(SignIn(password: "wrong-password"), "https", "cams.example"));
        using HttpResponseMessage plain = await local.SendAsync(Forwarded(SignIn(password: "wrong-password"), "https", "bullseye.test", origin: "http://bullseye.test"));

        Assert.Equal(HttpStatusCode.OK, session.StatusCode);

        // The claimed origin is not this site's as far as the box can tell: the request is refused as cross-origin.
        Assert.Equal(HttpStatusCode.Forbidden, spoofed.StatusCode);
        Assert.Equal("urn:bullseye:problem:cross-origin", ProblemType(await spoofed.Content.ReadAsStringAsync()));

        // Sent as what it is, the attempt counts against the connection's own address, not the claimed one.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, plain.StatusCode);
        Assert.DoesNotContain(host.Logs.Lines, line => line.Category.StartsWith("Bullseye", StringComparison.Ordinal) && line.Message.Contains("198.51.100.7", StringComparison.Ordinal));
        Assert.DoesNotContain(SetCookie.Of(plain), cookie => cookie.Has("secure"));
    }

    [Fact]
    public async Task A_listed_proxy_that_sends_no_forwarded_for_is_warned_of_once()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: BehindProxy());
        HttpClient proxy = host.NewBrowser(Proxy);

        for (int request = 0; request < 3; request++)
        {
            using var noFor = new HttpRequestMessage(HttpMethod.Get, "api/v1/session");
            noFor.Headers.Add("X-Forwarded-Proto", "https");
            noFor.Headers.Add("X-Forwarded-Host", "cams.example");
            using HttpResponseMessage answered = await proxy.SendAsync(noFor);
            Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
        }

        using HttpResponseMessage complete = await proxy.SendAsync(Forwarded(SignIn(), "https", "cams.example"));

        Assert.Single(host.Logs.Lines, line => line.Level == LogLevel.Warning && line.Message.Contains("no X-Forwarded-For", StringComparison.Ordinal));
    }

    /// <summary>
    /// The forwarded-headers middleware believes a connection without an address. None comes from
    /// Kestrel's TCP listeners, but the in-memory server has none, and its forwarded headers are dropped.
    /// </summary>
    [Fact]
    public async Task Forwarded_headers_on_a_connection_without_an_address_are_ignored()
    {
        using var directory = new TempDirectory();
        ControlOptions options = BehindProxy()(ControlHostFixture.OptionsFor(directory.Path, withAdmin: true)) with { Hostnames = ["cams.example"] };
        await using WebApplication app = ControlApp.Build(options, ControlHostFixture.UseTestServerWithoutNetwork, TextWriter.Null);
        await app.StartAsync();
        using HttpClient client = app.GetTestClient();

        using HttpResponseMessage response = await client.SendAsync(Forwarded(SignIn(), "https", "cams.example"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("urn:bullseye:problem:cross-origin", ProblemType(await response.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task A_listed_proxy_cannot_forward_a_host_that_is_not_the_boxs()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: BehindProxy());

        using HttpResponseMessage response = await host.NewBrowser(Proxy).SendAsync(Forwarded(SignIn(), "https", "rebound.example"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("urn:bullseye:problem:unknown-host", ProblemType(await response.Content.ReadAsStringAsync()));
    }

    /// <summary>
    /// One hop is believed: what the browser wrote into X-Forwarded-For before the proxy added its
    /// entry is not, even when the browser is itself in a listed network (a whole LAN listed).
    /// </summary>
    [Fact]
    public async Task An_address_the_browser_put_in_front_of_the_proxys_entry_is_not_believed()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: BehindProxy("192.0.2.0/24"));

        using HttpResponseMessage response = await host.NewBrowser(Proxy).SendAsync(Forwarded(SignIn(password: "wrong-password"), "https", "cams.example", client: "203.0.113.9, 192.0.2.50"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("from 192.0.2.50 was refused", StringComparison.Ordinal));
        Assert.DoesNotContain(host.Logs.Lines, line => line.Category.StartsWith("Bullseye", StringComparison.Ordinal) && line.Message.Contains("203.0.113.9", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_proxy_mode_forwarded_headers_mean_nothing()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        HttpClient proxy = host.NewBrowser(Proxy);

        using HttpResponseMessage claimed = await proxy.SendAsync(Forwarded(SignIn(), "https", "bullseye.test"));
        using HttpResponseMessage plain = await proxy.SendAsync(Forwarded(SignIn(), "https", "bullseye.test", origin: "http://bullseye.test"));

        Assert.Equal(HttpStatusCode.Forbidden, claimed.StatusCode);
        Assert.Equal("urn:bullseye:problem:cross-origin", ProblemType(await claimed.Content.ReadAsStringAsync()));
        Assert.Equal(HttpStatusCode.OK, plain.StatusCode);
        Assert.False(SetCookie.Named(plain, SessionMiddleware.CookieName)!.Has("secure"));
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("signed in from 192.0.2.1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Under_a_base_path_only_its_paths_are_served_and_the_cookies_are_for_it()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: options => BehindProxy()(options) with { BasePath = "/bullseye" });
        HttpClient proxy = host.NewBrowser(Proxy);

        using HttpResponseMessage signedIn = await proxy.SendAsync(Forwarded(SignIn("bullseye/api/v1/session"), "https", "cams.example"));
        using HttpResponseMessage outside = await proxy.GetAsync("api/v1/session");
        using HttpResponseMessage beside = await proxy.GetAsync("bullseyes/api/v1/session");
        using HttpResponseMessage inside = await proxy.GetAsync("bullseye/api/v1/session");

        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        Assert.Equal("/bullseye", SetCookie.Named(signedIn, SessionMiddleware.CookieName)!["path"]);
        Assert.Equal("/bullseye/api/v1/session", SetCookie.Named(signedIn, SessionMiddleware.BrowserCookieName)!["path"]);
        Assert.Equal(HttpStatusCode.NotFound, outside.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, beside.StatusCode);
        Assert.Equal(HttpStatusCode.OK, inside.StatusCode);
    }

    /// <summary>The web app's assets are relative: under <c>/bullseye</c> without the slash they would resolve outside the base path.</summary>
    [Fact]
    public async Task The_base_path_without_its_slash_is_redirected_to_it_with_the_query_kept()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: options => BehindProxy()(options) with { BasePath = "/bullseye" });
        HttpClient proxy = host.NewBrowser(Proxy);

        using HttpResponseMessage bare = await proxy.GetAsync("bullseye");
        using HttpResponseMessage withQuery = await proxy.GetAsync("bullseye?camera=front-gate");
        using HttpResponseMessage slashed = await proxy.GetAsync("bullseye/api/v1/session");

        Assert.Equal(HttpStatusCode.Found, bare.StatusCode);
        Assert.Equal("/bullseye/", bare.Headers.Location!.OriginalString);
        Assert.Equal("/bullseye/?camera=front-gate", withQuery.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, slashed.StatusCode);
        Assert.True(slashed.Headers.CacheControl?.NoStore);
        Assert.True(bare.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task A_trusted_network_wider_than_a_slash_16_is_warned_of_at_start()
    {
        await using ControlHostFixture wide = await ControlHostFixture.StartAsync(options: BehindProxy("10.0.0.0/8", "2001:db8::/32", "192.0.2.1"));
        await using ControlHostFixture narrow = await ControlHostFixture.StartAsync(options: BehindProxy("172.16.0.0/16", "2001:db8::/48"));

        string[] warned = [.. wide.Logs.Lines.Where(line => line.Level == LogLevel.Warning && line.Message.Contains("wide network", StringComparison.Ordinal)).Select(line => line.Message)];
        Assert.Equal(2, warned.Length);
        Assert.Contains(warned, line => line.Contains("10.0.0.0/8", StringComparison.Ordinal));
        Assert.Contains(warned, line => line.Contains("2001:db8::/32", StringComparison.Ordinal));
        Assert.DoesNotContain(narrow.Logs.Lines, line => line.Message.Contains("wide network", StringComparison.Ordinal));
    }

    /// <summary>The cookies are set at the base path as configured, and cookie paths are case-sensitive: another case is not the base path.</summary>
    [Fact]
    public async Task The_base_path_is_matched_in_its_own_case()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: options => BehindProxy()(options) with { BasePath = "/bullseye" });
        HttpClient proxy = host.NewBrowser(Proxy);

        Assert.Equal(HttpStatusCode.NotFound, (await proxy.GetAsync("BULLSEYE/api/v1/session")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await proxy.GetAsync("Bullseye")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await proxy.GetAsync("bullseye/api/v1/session")).StatusCode);
    }

    [Fact]
    public void Addresses_for_the_made_certificate_are_read_and_anything_else_stops_the_start()
    {
        ControlOptions options = From(("BULLSEYE_CERT_ADDRESSES", "192.0.2.5, 2001:db8::5,192.0.2.5"));

        Assert.Equal([IPAddress.Parse("192.0.2.5"), IPAddress.Parse("2001:db8::5")], options.CertificateAddresses);
        Assert.Contains("192.0.2.5", options.ToString(), StringComparison.Ordinal);
        foreach (string bad in new[] { "nvr.lan", "192.0.2.5:8443", "192.0.2.0/24", "192.0.2.5,", "127.1", "fe80::1%eth0" })
        {
            ControlStartException refused = Assert.Throws<ControlStartException>(() => From(("BULLSEYE_CERT_ADDRESSES", bad)));
            Assert.Contains("BULLSEYE_CERT_ADDRESSES", refused.Message, StringComparison.Ordinal);
        }

        Assert.Throws<ControlStartException>(() => From(("BULLSEYE_CERT_ADDRESSES", "192.0.2.5"), ("BULLSEYE_TLS_CERT", "/certs/fullchain.pem")));
        Assert.Throws<ControlStartException>(() => From(("BULLSEYE_CERT_ADDRESSES", "192.0.2.5"), ("BULLSEYE_PROXY", "1"), ("BULLSEYE_TRUSTED_PROXIES", "192.0.2.1")));
    }

    [Fact]
    public async Task Proxy_mode_with_no_name_listed_warns_at_start()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: options => BehindProxy()(options) with { Hostnames = [] });

        Assert.Contains(host.Logs.Lines, line => line.Level == LogLevel.Warning && line.Message.Contains(HostNames.Variable, StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_ipv4_client_of_the_dual_stack_listener_is_named_by_its_ipv4_address()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        using HttpResponseMessage first = await host.NewBrowser(IPAddress.Parse("::ffff:192.0.2.10")).PostAsJsonAsync("api/v1/session", new { username = "admin", password = "wrong-password" });
        using HttpResponseMessage second = await host.NewBrowser(IPAddress.Parse("::ffff:192.0.2.11")).PostAsJsonAsync("api/v1/session", new { username = "admin", password = "wrong-password" });

        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("from 192.0.2.10 was refused", StringComparison.Ordinal));
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("from 192.0.2.11 was refused", StringComparison.Ordinal));
    }
}
