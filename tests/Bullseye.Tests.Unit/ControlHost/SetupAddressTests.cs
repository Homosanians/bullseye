using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// DNS rebinding: a page on a public name the attacker controls, rebound to the box's address,
/// sends <c>Host</c> and <c>Origin</c> with its own name, both matching. Every request, the
/// first-run setup first among them, is therefore taken only through names that cannot be such a
/// name (the Host allow-list, <see cref="HostAllowListTests"/>).
/// </summary>
public class SetupAddressTests
{
    private static HttpRequestMessage SetupAt(string authority, object body, string? origin = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"http://{authority}/api/v1/setup") { Content = JsonContent.Create(body) };
        request.Headers.Add("Origin", origin ?? $"http://{authority}");
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        return request;
    }

    [Fact]
    public async Task A_page_whose_name_was_rebound_to_the_box_cannot_claim_it_and_the_owner_still_can()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(withAdmin: false);

        using HttpResponseMessage refused = await host.Client.SendAsync(SetupAt("evil.example:8080", new { username = "attacker", password = "a-long-enough-password", setupCode = ControlHostFixture.SetupCode }));
        string text = await refused.Content.ReadAsStringAsync();
        JsonElement body = JsonDocument.Parse(text).RootElement;

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("urn:bullseye:problem:unknown-host", body.GetProperty("type").GetString());
        Assert.Contains("IP address", body.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("evil", text, StringComparison.Ordinal);
        Assert.DoesNotContain(host.Logs.Lines, line => line.Category.StartsWith("Bullseye", StringComparison.Ordinal) && line.ToString().Contains("evil", StringComparison.Ordinal));
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("not the box's address", StringComparison.Ordinal));
        Assert.Empty(SetCookie.Of(refused));
        Assert.False(host.Services.GetRequiredService<AccountStore>().AnyUser());

        using HttpResponseMessage made = await host.Client.SendAsync(SetupAt("192.0.2.10:8443", new { username = "owner", password = "a-long-enough-password", setupCode = ControlHostFixture.SetupCode }));
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
    }

    [Fact]
    public async Task The_address_is_looked_at_before_the_body()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(withAdmin: false);
        using HttpRequestMessage request = SetupAt("evil.example", new { });
        request.Content = new StringContent("not json", Encoding.UTF8, "text/plain");

        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.SendAsync(request)).StatusCode);
    }

    [Theory]
    [InlineData("192.0.2.10")]
    [InlineData("[2001:db8::10]:8443")]
    [InlineData("localhost:5000")]
    [InlineData("nvr.local")]
    [InlineData("bullseye.test")]
    public async Task Setup_through_an_address_a_local_name_or_a_listed_name_is_taken(string authority)
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(withAdmin: false);

        using HttpResponseMessage made = await host.Client.SendAsync(SetupAt(authority, new { username = "owner", password = "a-long-enough-password", setupCode = ControlHostFixture.SetupCode }));

        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
    }

    [Theory]
    [InlineData("192.0.2.10")]
    [InlineData("192.0.2.10:8443")]
    [InlineData("[2001:db8::10]")]
    [InlineData("[::1]:8443")]
    [InlineData("localhost")]
    [InlineData("LOCALHOST:443")]
    [InlineData("nvr")]
    [InlineData("nvr.")]
    [InlineData("nvr.local")]
    [InlineData("Gantry-NVR.local:8443")]
    [InlineData("nvr.home.arpa")]
    [InlineData("nvr.example.com")]
    [InlineData("NVR.Example.com.")]
    public void These_names_are_taken(string host) =>
        Assert.True(HostNames.IsAllowed(new HostString(host), ["nvr.example.com"]));

    [Theory]
    [InlineData("")]
    [InlineData("evil.example")]
    [InlineData("evil.example:8080")]
    [InlineData("nvr.example.org")]
    [InlineData("local.evil.example")]
    [InlineData("nvr.local.evil.example")]
    [InlineData("nvr.home.arpa.evil.example")]
    [InlineData("127.1")]
    [InlineData("0x7f.0.0.1")]
    [InlineData("192.0.2.256")]
    [InlineData("[not-an-address]")]
    [InlineData("[192.0.2.10]")]
    [InlineData("a..local")]
    [InlineData("-nvr.local")]
    [InlineData("nvr_1.local")]
    public void These_names_are_not(string host) =>
        Assert.False(HostNames.IsAllowed(new HostString(host), ["nvr.example.com"]));

    [Fact]
    public void The_listed_names_are_read_from_the_environment()
    {
        ControlOptions options = ControlOptions.FromEnvironment(name => name == HostNames.Variable ? " NVR.example.com, nvr.lan,nvr.lan " : null);

        Assert.Equal(["nvr.example.com", "nvr.lan"], options.Hostnames);
        Assert.Contains("nvr.example.com", options.ToString(), StringComparison.Ordinal);
        Assert.Empty(ControlOptions.FromEnvironment(_ => null).Hostnames);
    }

    [Fact]
    public void A_listed_name_written_as_fully_qualified_is_the_same_name()
    {
        ControlOptions options = ControlOptions.FromEnvironment(name => name == HostNames.Variable ? "nvr.lan.,NVR.example.com" : null);

        Assert.Equal(["nvr.lan", "nvr.example.com"], options.Hostnames);
        Assert.True(HostNames.IsAllowed(new HostString("nvr.lan."), options.Hostnames));
        Assert.False(HostNames.TryParseList("nvr.lan..", out _));
        Assert.False(HostNames.TryParseList(".", out _));
    }

    [Theory]
    [InlineData("nvr.example.com,,nvr.lan")]
    [InlineData("nvr.example.com,")]
    [InlineData("https://nvr.example.com")]
    [InlineData("nvr.example.com:8443")]
    [InlineData("192.0.2.10")]
    [InlineData("nvr_box.lan")]
    [InlineData("nvr example")]
    public void A_list_that_is_not_names_stops_the_start(string value)
    {
        ControlStartException refused = Assert.Throws<ControlStartException>(() => ControlOptions.FromEnvironment(name => name == HostNames.Variable ? value : null));

        Assert.Contains(HostNames.Variable, refused.Message, StringComparison.Ordinal);
    }
}
