using System.Net;
using System.Text.Json;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Onvif;
using Microsoft.Extensions.DependencyInjection;
using static Bullseye.Tests.Unit.ControlHost.AdoptionApiTests;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>Settings › Finding cameras: what the wizard's routes do with it.</summary>
public sealed class DiscoveryStrategyTests
{
    private sealed class Probes
    {
        public int Sent;
    }

    private static async Task<(ControlHostFixture Host, Probes Probes)> HostAsync(Func<ControlOptions, ControlOptions>? options = null)
    {
        var probes = new Probes();
        ControlHostFixture host = await ControlHostFixture.StartAsync(
            services =>
            {
                services.AddSingleton<CameraDiscovery>(_ => (_, _) =>
                {
                    Interlocked.Increment(ref probes.Sent);
                    return Task.FromResult<IReadOnlyList<DiscoveredDevice>>([new DiscoveredDevice(new Uri("http://192.0.2.90/onvif/device_service"), "Sim multicast", "Model")]);
                });
                services.AddSingleton(new ScanNetworkFacts(() => [IPAddress.Parse("198.51.100.7")], InContainer: false));
            },
            options: options);
        await host.SignInAsync();
        return (host, probes);
    }

    private static Task<(HttpStatusCode Status, JsonElement Body, string Text)> SaveAsync(ControlHostFixture host, Dictionary<string, object> values) =>
        SendAsync(host.Client, HttpMethod.Patch, "settings", new { values });

    [Fact]
    public async Task With_multicast_on_opening_add_camera_sends_a_probe()
    {
        (ControlHostFixture host, Probes probes) = await HostAsync();
        await using ControlHostFixture owned = host;

        (HttpStatusCode status, JsonElement list, _) = await SendAsync(host.Client, HttpMethod.Get, "discovery/cameras");

        Assert.Equal((HttpStatusCode.OK, 1), (status, probes.Sent));
        Assert.Equal("192.0.2.90", list.GetProperty("items")[0].GetProperty("address").GetString());
    }

    [Fact]
    public async Task With_multicast_off_no_probe_is_sent_and_what_scans_found_is_still_listed()
    {
        (ControlHostFixture host, Probes probes) = await HostAsync();
        await using ControlHostFixture owned = host;
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(host, new() { ["discovery.multicast"] = false })).Status);
        host.Services.GetRequiredService<DiscoveryCache>().Remember(new Uri("http://192.0.2.91:8899/onvif/device_service"), null, null, byScan: true);

        (HttpStatusCode status, JsonElement list, _) = await SendAsync(host.Client, HttpMethod.Get, "discovery/cameras");

        Assert.Equal((HttpStatusCode.OK, 0), (status, probes.Sent));
        Assert.Equal(["192.0.2.91"], list.GetProperty("items").EnumerateArray().Select(camera => camera.GetProperty("address").GetString()));
    }

    [Fact]
    public async Task The_wizard_is_told_the_strategy_by_default_multicast_and_no_scan_on_open()
    {
        (ControlHostFixture host, _) = await HostAsync();
        await using ControlHostFixture owned = host;

        (_, JsonElement networks, _) = await SendAsync(host.Client, HttpMethod.Get, "discovery/networks");

        Assert.Equal((true, false, "198.51.100.0/24"), (networks.GetProperty("multicast").GetBoolean(), networks.GetProperty("scanOnOpen").GetBoolean(), networks.GetProperty("suggested").GetString()));
    }

    [Fact]
    public async Task With_the_network_scan_on_the_wizard_scans_on_open_the_range_set_or_else_the_boxs_network()
    {
        (ControlHostFixture host, _) = await HostAsync();
        await using ControlHostFixture owned = host;
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(host, new() { ["discovery.network_scan"] = true, ["discovery.multicast"] = false })).Status);

        (_, JsonElement networks, _) = await SendAsync(host.Client, HttpMethod.Get, "discovery/networks");
        Assert.Equal((false, true, "198.51.100.0/24"), (networks.GetProperty("multicast").GetBoolean(), networks.GetProperty("scanOnOpen").GetBoolean(), networks.GetProperty("suggested").GetString()));

        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(host, new() { ["discovery.network_scan_range"] = "10.20.30.0/23" })).Status);
        (_, networks, _) = await SendAsync(host.Client, HttpMethod.Get, "discovery/networks");
        Assert.Equal("10.20.30.0/23", networks.GetProperty("suggested").GetString());
    }

    [Fact]
    public async Task The_range_is_prefilled_from_the_certificate_addresses_when_none_is_set_and_no_lan_interface_is_visible()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(
            services => services.AddSingleton(new ScanNetworkFacts(() => [IPAddress.Parse("172.18.0.3")], InContainer: true)),
            options: options => options with { CertificateAddresses = [IPAddress.Parse("192.168.40.12")] });
        await host.SignInAsync();
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(host, new() { ["discovery.network_scan"] = true })).Status);

        (_, JsonElement networks, _) = await SendAsync(host.Client, HttpMethod.Get, "discovery/networks");

        Assert.Equal((true, "192.168.40.0/24"), (networks.GetProperty("scanOnOpen").GetBoolean(), networks.GetProperty("suggested").GetString()));
    }

    [Fact]
    public async Task With_nothing_to_scan_the_wizard_does_not_scan_on_open()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddSingleton(new ScanNetworkFacts(() => [IPAddress.Parse("172.18.0.3")], InContainer: true)));
        await host.SignInAsync();
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(host, new() { ["discovery.network_scan"] = true })).Status);

        (_, JsonElement networks, _) = await SendAsync(host.Client, HttpMethod.Get, "discovery/networks");

        // The switch is on and nothing was scanned: the wizard can say why.
        Assert.Equal((false, JsonValueKind.Null, true), (networks.GetProperty("scanOnOpen").GetBoolean(), networks.GetProperty("suggested").ValueKind, networks.GetProperty("networkScan").GetBoolean()));
    }
}
