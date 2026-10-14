using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Host.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The Host allow-list on every request (DNS rebinding, <see cref="HostNames"/>): a request by a
/// name that is not the box's is answered 400 <c>unknown-host</c> before any session, body or file
/// work, and the answer and the log never repeat the name.
/// </summary>
public class HostAllowListTests
{
    private static HttpRequestMessage At(HttpMethod method, string authority, string path, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, $"http://{authority}/{path}") { Content = content };
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Origin", $"http://{authority}");
        }

        return request;
    }

    [Theory]
    [InlineData("GET", "api/v1/session")]
    [InlineData("POST", "api/v1/session")]
    [InlineData("POST", "api/v1/setup")]
    [InlineData("DELETE", "api/v1/session")]
    [InlineData("GET", "api/v1/nothing-here")]
    [InlineData("GET", "openapi/v1.json")]
    [InlineData("GET", "index.html")]
    [InlineData("GET", "")]
    public async Task A_request_by_a_name_that_is_not_the_boxs_is_refused_before_anything_else(string method, string path)
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();

        // The session cookie is the jar's for bullseye.test; it is sent along by hand, as a rebound page cannot but a script can.
        using HttpRequestMessage request = At(new HttpMethod(method), "rebound-7f3a.example", path, JsonContent.Create(new { username = ControlHostFixture.AdminUser, password = "wrong-password" }));
        request.Headers.Add("Cookie", $"{SessionMiddleware.CookieName}={host.CookieValue(host.Cookies, SessionMiddleware.CookieName, "/")}");
        using HttpResponseMessage response = await host.Client.SendAsync(request);
        string text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("urn:bullseye:problem:unknown-host", JsonDocument.Parse(text).RootElement.GetProperty("type").GetString());
        Assert.Contains(HostNames.Variable, text, StringComparison.Ordinal);
        Assert.DoesNotContain("rebound", text, StringComparison.Ordinal);
        Assert.DoesNotContain(host.Logs.Lines, line => line.Category.StartsWith("Bullseye", StringComparison.Ordinal) && line.ToString().Contains("rebound", StringComparison.Ordinal));
        Assert.Empty(SetCookie.Of(response));

        // No sign-in was tried and the session is still open.
        Assert.DoesNotContain(host.Logs.Lines, line => line.Message.Contains("was refused: wrong user name", StringComparison.Ordinal));
        Assert.Contains("signedIn", await host.Client.GetStringAsync("api/v1/session"), StringComparison.Ordinal);
    }

    /// <summary>The refusal is written before the routes run: it carries the site's security headers all the same.</summary>
    [Theory]
    [InlineData("api/v1/session")]
    [InlineData("")]
    public async Task The_refusal_carries_the_security_headers_and_is_not_cached(string path)
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        using HttpResponseMessage response = await host.Client.SendAsync(At(HttpMethod.Get, "rebound.example", path));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("DENY", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task The_name_is_looked_at_before_the_body()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        using HttpResponseMessage response = await host.Client.SendAsync(At(HttpMethod.Post, "rebound.example", "api/v1/session", new StringContent("not json", Encoding.UTF8, "text/plain")));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain(host.Logs.Lines, line => line.Message.Contains("request body", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("bullseye.test")]
    [InlineData("BULLSEYE.test.")]
    [InlineData("192.0.2.10:8443")]
    [InlineData("[2001:db8::10]")]
    [InlineData("localhost:8443")]
    [InlineData("nvr")]
    [InlineData("nvr.local")]
    [InlineData("nvr.home.arpa:8443")]
    public async Task A_request_by_an_address_a_local_name_or_a_listed_name_is_taken(string authority)
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        using HttpResponseMessage response = await host.Client.SendAsync(At(HttpMethod.Get, authority, "api/v1/session"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>
    /// With no name listed, the owner reaches the box by its IP address (or <c>localhost</c>, or its
    /// <c>.local</c> name), as on a LAN they do; a DNS name works once it is listed.
    /// </summary>
    [Fact]
    public async Task With_no_name_listed_the_box_is_reached_by_its_address_and_local_names_only()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: options => options with { Hostnames = [] });

        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.SendAsync(At(HttpMethod.Get, "bullseye.test", "api/v1/session"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.SendAsync(At(HttpMethod.Get, "nvr.example.com", "api/v1/session"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.SendAsync(At(HttpMethod.Get, "192.0.2.10", "api/v1/session"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.SendAsync(At(HttpMethod.Get, "nvr.local", "api/v1/session"))).StatusCode);
    }

    [Fact]
    public async Task Each_refusal_is_counted()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        using var measured = new MeterReadings(host.Services.GetRequiredService<System.Diagnostics.Metrics.Meter>());

        await host.Client.SendAsync(At(HttpMethod.Get, "rebound.example", "api/v1/session"));
        await host.Client.SendAsync(At(HttpMethod.Get, "rebound.example", ""));

        Assert.Equal(2, measured.Sum("bullseye.control.api.refusals", "reason", "unknown_host"));
    }
}
