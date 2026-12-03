using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Onvif;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static Bullseye.Tests.Unit.ControlHost.AdoptionApiTests;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Finding cameras the multicast discovery does not: by address on a port other than 80, by a
/// scan of one camera's ports, and by a scan of a private network. Every network here is a fake:
/// 192.0.2.70 has a web page on 80 and cam1 on 8899; 192.0.2.71 has cam2 on 8581 only, a port
/// no camera is looked for on; nothing else answers.
/// </summary>
public class CameraScanTests
{
    private const string Password = "sim-password";

    private sealed class Network
    {
        /// <summary>Ports that accept a TCP connection, by address.</summary>
        public Dictionary<string, int[]> Open { get; } = new(StringComparer.Ordinal)
        {
            ["192.0.2.70"] = [22, 80, 8899],
            ["192.0.2.71"] = [554, 8581],
        };

        public List<DiscoveredDevice> UnicastReplies { get; } = [];

        public TaskCompletionSource? HoldConnects { get; set; }

        public int InFlight;

        public int MostInFlight;
    }

    private static async Task<(ControlHostFixture Host, Network Network)> HostAsync()
    {
        var network = new Network();
        ControlHostFixture? host = null;
        host = await ControlHostFixture.StartAsync(services =>
        {
            services.AddSingleton<OnvifConnector>(_ => service => (service.Host, service.Port) switch
            {
                ("192.0.2.70", 80) => new PageHandler(),
                ("192.0.2.70", 8899) => new SimulatedCameraHandler(new OnvifResponder(SimulatedCamera.Cam1, host!.Time)),
                ("192.0.2.71", 8581) => new SimulatedCameraHandler(new OnvifResponder(SimulatedCamera.Cam2, host!.Time)),
                ("192.0.2.74", _) when service.Scheme == Uri.UriSchemeHttps => new TlsRefusingHandler(),
                ("192.0.2.74", _) => new GarbageHandler(),
                _ => new SimulatedCameraHandler(new OnvifResponder(SimulatedCamera.Cam1, host!.Time)) { Unreachable = true },
            });
            services.AddSingleton<PortOpener>(_ => async (address, port, cancellation) =>
            {
                int now = Interlocked.Increment(ref network.InFlight);
                int seen;
                while ((seen = Volatile.Read(ref network.MostInFlight)) < now && Interlocked.CompareExchange(ref network.MostInFlight, now, seen) != seen)
                {
                }

                try
                {
                    if (network.HoldConnects is { } hold)
                    {
                        await hold.Task.WaitAsync(cancellation);
                    }

                    await Task.Yield();
                    return network.Open.TryGetValue(address.ToString(), out int[]? open) && open.Contains(port);
                }
                finally
                {
                    Interlocked.Decrement(ref network.InFlight);
                }
            });
            services.AddSingleton<UnicastDiscovery>(_ => (_, _, _) => Task.FromResult<IReadOnlyList<DiscoveredDevice>>([.. network.UnicastReplies]));
        });
        await host.SignInAsync();
        return (host, network);
    }

    private static CameraScanner Scanner(ControlHostFixture host) => host.Services.GetRequiredService<CameraScanner>();

    private static async Task<JsonElement> FinishedScanAsync(ControlHostFixture host)
    {
        await Scanner(host).Running().WaitAsync(TimeSpan.FromSeconds(60));
        (HttpStatusCode status, JsonElement scan, _) = await SendAsync(host.Client, HttpMethod.Get, "discovery/scan");
        Assert.Equal(HttpStatusCode.OK, status);
        return scan;
    }

    [Fact]
    public async Task A_camera_on_a_known_port_other_than_80_is_found_by_its_address_alone_and_adopted()
    {
        (ControlHostFixture host, _) = await HostAsync();
        await using ControlHostFixture owned = host;

        (HttpStatusCode status, JsonElement camera, string text) = await SendAsync(host.Client, HttpMethod.Post, "discovery/probe", new { address = "192.0.2.70" });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(("192.0.2.70", 8899, false), (camera.GetProperty("address").GetString(), camera.GetProperty("port").GetInt32(), camera.GetProperty("secure").GetBoolean()));
        JsonElement[] tried = [.. camera.GetProperty("tried").EnumerateArray()];
        Assert.Equal(
            [(80, "webPage"), (8080, "nothing"), (8000, "nothing"), (8899, "onvif")],
            tried.Take(4).Select(port => (port.GetProperty("port").GetInt32(), port.GetProperty("answer").GetString())));
        Assert.Equal("Port 80 answers, but not as ONVIF (a web page).", tried[0].GetProperty("words").GetString());
        Assert.DoesNotContain(Password, text, StringComparison.Ordinal);

        (HttpStatusCode started, JsonElement adoption, _) = await SendAsync(host.Client, HttpMethod.Post, "adoptions", new { cameraId = camera.GetProperty("id").GetString(), username = "viewer", password = Password });
        Assert.Equal(HttpStatusCode.Created, started);
        Assert.Equal(8899, adoption.GetProperty("camera").GetProperty("port").GetInt32());
    }

    [Fact]
    public async Task A_port_is_given_in_its_own_field_or_in_the_address_and_only_that_port_is_asked()
    {
        (ControlHostFixture host, _) = await HostAsync();
        await using ControlHostFixture owned = host;

        (HttpStatusCode status, JsonElement camera, _) = await SendAsync(host.Client, HttpMethod.Post, "discovery/probe", new { address = "192.0.2.70", port = 8899 });
        Assert.Equal((HttpStatusCode.OK, 8899), (status, camera.GetProperty("port").GetInt32()));
        Assert.Single(camera.GetProperty("tried").EnumerateArray());

        (status, camera, _) = await SendAsync(host.Client, HttpMethod.Post, "discovery/probe", new { address = "192.0.2.70:8899" });
        Assert.Equal((HttpStatusCode.OK, 8899), (status, camera.GetProperty("port").GetInt32()));

        (status, JsonElement problem, string text) = await SendAsync(host.Client, HttpMethod.Post, "discovery/probe", new { address = "192.0.2.70:80" });
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "urn:bullseye:problem:camera-unreachable"), (status, problem.GetProperty("type").GetString()));
        Assert.Equal("Port 80 answers, but not as ONVIF (a web page).", problem.GetProperty("detail").GetString());
        Assert.DoesNotContain("192.0.2.70", text, StringComparison.Ordinal);

        foreach (object body in (object[])[new { address = "192.0.2.70", port = 0 }, new { address = "192.0.2.70", port = 70000 }, new { address = "192.0.2.70:8080", port = 8899 }])
        {
            (status, problem, _) = await SendAsync(host.Client, HttpMethod.Post, "discovery/probe", body);
            Assert.Equal((HttpStatusCode.UnprocessableEntity, "port"), (status, problem.GetProperty("errors")[0].GetProperty("path").GetString()));
        }
    }

    [Fact]
    public async Task When_no_known_port_answers_the_problem_lists_what_each_port_answered()
    {
        (ControlHostFixture host, _) = await HostAsync();
        await using ControlHostFixture owned = host;

        (HttpStatusCode status, JsonElement problem, _) = await SendAsync(host.Client, HttpMethod.Post, "discovery/probe", new { address = "192.0.2.71" });

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "urn:bullseye:problem:camera-unreachable"), (status, problem.GetProperty("type").GetString()));
        Assert.Equal("Nothing answered on 80, 8080, 8000, 8899, 2020, 5000, 6688, 10080, 443 and 8443 (10 ports).", problem.GetProperty("detail").GetString());
        Assert.Equal(10, problem.GetProperty("tried").GetArrayLength());
        Assert.Contains(problem.GetProperty("hints").EnumerateArray(), hint => hint.GetString()!.Contains("scan this camera's ports", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_scan_of_one_camera_finds_onvif_on_an_unusual_port_among_its_open_ports()
    {
        (ControlHostFixture host, Network network) = await HostAsync();
        await using ControlHostFixture owned = host;

        (HttpStatusCode status, JsonElement started, _) = await SendAsync(host.Client, HttpMethod.Post, "discovery/scan", new { kind = "ports", address = "192.0.2.71" });
        Assert.Equal(HttpStatusCode.Accepted, status);
        Assert.Equal(("ports", "running", 65535), (started.GetProperty("kind").GetString(), started.GetProperty("state").GetString(), started.GetProperty("total").GetInt64()));

        JsonElement scan = await FinishedScanAsync(host);
        Assert.Equal("done", scan.GetProperty("state").GetString());
        Assert.Equal(scan.GetProperty("total").GetInt64(), scan.GetProperty("done").GetInt64());
        Assert.Equal([554, 8581], scan.GetProperty("openPorts").EnumerateArray().Select(port => port.GetInt32()));
        JsonElement camera = Assert.Single(scan.GetProperty("cameras").EnumerateArray());
        Assert.Equal(("192.0.2.71", 8581, "192.0.2.71"), (camera.GetProperty("address").GetString(), camera.GetProperty("port").GetInt32(), camera.GetProperty("name").GetString()));
        Assert.Equal("Found ONVIF on port 8581.", scan.GetProperty("message").GetString());
        Assert.InRange(network.MostInFlight, 1, CameraScanner.PortScanParallel);

        // What the scan found is listed with the discovered cameras.
        (_, JsonElement listed, _) = await SendAsync(host.Client, HttpMethod.Get, "discovery/cameras");
        Assert.Equal([camera.GetProperty("id").GetString()], listed.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()));

        (HttpStatusCode adopted, _, _) = await SendAsync(host.Client, HttpMethod.Post, "adoptions", new { cameraId = camera.GetProperty("id").GetString(), username = "viewer", password = Password });
        Assert.Equal(HttpStatusCode.Created, adopted);
    }

    [Fact]
    public async Task A_scan_that_meets_https_the_box_does_not_trust_says_so_and_does_not_hide_it()
    {
        (ControlHostFixture host, Network network) = await HostAsync();
        await using ControlHostFixture owned = host;
        network.Open["192.0.2.74"] = [8443, 9443];

        await SendAsync(host.Client, HttpMethod.Post, "discovery/scan", new { kind = "ports", address = "192.0.2.74" });
        JsonElement scan = await FinishedScanAsync(host);

        Assert.Equal(
            "Ports 8443, 9443 are open, but none answers as ONVIF. Ports 8443, 9443 answer HTTPS, but their certificates are not trusted (or TLS failed). Check that ONVIF is switched on in the camera.",
            scan.GetProperty("message").GetString());
    }

    [Fact]
    public async Task A_scan_whose_one_connect_fails_stops_the_others_and_ends_as_failed()
    {
        int connects = 0;
        using var scanner = new CameraScanner(
            async (_, port, cancellation) =>
            {
                Interlocked.Increment(ref connects);
                await Task.Delay(TimeSpan.FromMilliseconds(5), cancellation);
                return port == 100 ? throw new InvalidOperationException("a broken socket layer") : false;
            },
            (service, _) => Task.FromResult(new PortAnswer(service, PortAnswerKind.Nothing)),
            (_, _, _) => Task.FromResult<IReadOnlyList<DiscoveredDevice>>([]),
            (_, _) => Task.FromResult<string?>(null),
            new DiscoveryCache(TimeProvider.System),
            _ => false,
            TimeProvider.System,
            NullLogger.Instance);

        scanner.StartPorts(IPAddress.Parse("192.0.2.80"));
        await scanner.Running().WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(ScanState.Failed, scanner.Current()!.State);
        Assert.InRange(connects, 100, CameraScanner.LastPort / 2);
    }

    [Fact]
    public async Task A_scan_of_a_camera_with_open_ports_and_no_onvif_says_so()
    {
        (ControlHostFixture host, Network network) = await HostAsync();
        await using ControlHostFixture owned = host;
        network.Open["192.0.2.72"] = [22, 23];

        await SendAsync(host.Client, HttpMethod.Post, "discovery/scan", new { kind = "ports", address = "192.0.2.72" });
        JsonElement scan = await FinishedScanAsync(host);

        Assert.Equal(("done", 0), (scan.GetProperty("state").GetString(), scan.GetProperty("cameras").GetArrayLength()));
        Assert.Equal("Ports 22, 23 are open, but none answers as ONVIF. Check that ONVIF is switched on in the camera.", scan.GetProperty("message").GetString());
    }

    [Fact]
    public async Task One_scan_runs_at_a_time_and_a_cancelled_one_ends_as_cancelled()
    {
        (ControlHostFixture host, Network network) = await HostAsync();
        await using ControlHostFixture owned = host;
        network.HoldConnects = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Assert.Equal(HttpStatusCode.Accepted, (await SendAsync(host.Client, HttpMethod.Post, "discovery/scan", new { kind = "ports", address = "192.0.2.70" })).Status);
        (HttpStatusCode status, JsonElement problem, _) = await SendAsync(host.Client, HttpMethod.Post, "discovery/scan", new { kind = "network", range = "192.0.2.0/24" });
        Assert.Equal((HttpStatusCode.Conflict, "urn:bullseye:problem:scan-running"), (status, problem.GetProperty("type").GetString()));

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(host.Client, HttpMethod.Delete, "discovery/scan")).Status);
        JsonElement scan = await FinishedScanAsync(host);
        Assert.Equal("cancelled", scan.GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(host.Client, HttpMethod.Delete, "discovery/scan")).Status);

        // The next scan can start once that one has ended.
        network.HoldConnects = null;
        Assert.Equal(HttpStatusCode.Accepted, (await SendAsync(host.Client, HttpMethod.Post, "discovery/scan", new { kind = "ports", address = "192.0.2.70" })).Status);
        Assert.Equal("done", (await FinishedScanAsync(host)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task A_cancelled_network_scan_of_several_ranges_stops_asking_the_network()
    {
        (ControlHostFixture host, Network network) = await HostAsync();
        await using ControlHostFixture owned = host;
        network.HoldConnects = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        (HttpStatusCode started, JsonElement scan, _) = await SendAsync(host.Client, HttpMethod.Post, "discovery/scan", new { kind = "network", range = "192.0.2.0/24, 192.168.9.0/24,192.0.2.0/24" });
        Assert.Equal(HttpStatusCode.Accepted, started);
        // Two ranges of 254 hosts, the one named twice once.
        Assert.Equal(508, scan.GetProperty("total").GetInt64());

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(host.Client, HttpMethod.Delete, "discovery/scan")).Status);
        Assert.Equal("cancelled", (await FinishedScanAsync(host)).GetProperty("state").GetString());
        Assert.InRange(network.MostInFlight, 0, CameraScanner.NetworkParallel);
        int asked = network.MostInFlight;
        network.HoldConnects.TrySetResult();
        await Scanner(host).Running();
        Assert.Equal(asked, network.MostInFlight);
    }

    [Theory]
    [InlineData("192.0.2.0/24", 1)]
    [InlineData("192.0.2.0/24,192.168.9.0/24", 2)]
    [InlineData(" 10.20.0.0/17 ,192.168.1.0/24", 2)]
    [InlineData("192.0.2.0/24,192.0.2.0/24", 1)]
    public void A_list_of_ranges_is_parsed_in_order_each_once(string typed, int count)
    {
        IReadOnlyList<ScanRange>? ranges = ScanRanges.Parse(typed);
        Assert.NotNull(ranges);
        Assert.Equal(count, ranges.Count);
        Assert.Equal(typed.Split(',')[0].Trim(), ranges[0].ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("192.0.2.0/24,")]
    [InlineData("192.0.2.0/24;192.168.9.0/24")]
    [InlineData("10.20.0.0/16,10.1.0.0/16")]
    [InlineData("10.20.0.0/15")]
    [InlineData("8.8.8.0/24")]
    public void A_list_that_is_empty_public_too_wide_or_too_large_in_all_is_refused(string? typed)
    {
        Assert.Null(ScanRanges.Parse(typed));
    }

    [Fact]
    public void A_list_of_more_than_sixteen_ranges_is_refused()
    {
        string seventeen = string.Join(',', Enumerable.Range(0, 17).Select(index => $"10.0.{index}.0/24"));
        Assert.Null(ScanRanges.Parse(seventeen));
        Assert.NotNull(ScanRanges.Parse(string.Join(',', Enumerable.Range(0, 16).Select(index => $"10.0.{index}.0/24"))));
    }

    [Fact]
    public async Task A_network_scan_asks_the_network_with_a_bounded_number_of_connections_even_for_a_wide_network()
    {
        (ControlHostFixture host, Network network) = await HostAsync();
        await using ControlHostFixture owned = host;
        network.HoldConnects = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        (_, JsonElement scan, _) = await SendAsync(host.Client, HttpMethod.Post, "discovery/scan", new { kind = "network", range = "192.168.0.0/16" });
        Assert.Equal(65534, scan.GetProperty("total").GetInt64());

        await SendAsync(host.Client, HttpMethod.Delete, "discovery/scan");
        network.HoldConnects.TrySetResult();
        await FinishedScanAsync(host);
        Assert.InRange(network.MostInFlight, 0, CameraScanner.NetworkParallel);
    }

    [Fact]
    public async Task A_finished_scan_is_forgotten_after_a_while()
    {
        (ControlHostFixture host, _) = await HostAsync();
        await using ControlHostFixture owned = host;
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(host.Client, HttpMethod.Get, "discovery/scan")).Status);

        await SendAsync(host.Client, HttpMethod.Post, "discovery/scan", new { kind = "ports", address = "192.0.2.70" });
        await FinishedScanAsync(host);
        host.Time.Advance(CameraScanner.Kept + TimeSpan.FromSeconds(1));

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(host.Client, HttpMethod.Get, "discovery/scan")).Status);
    }

    [Theory]
    [InlineData("ports", "127.0.0.1", null, "address")]
    [InlineData("ports", "8.8.8.8", null, "address")]
    [InlineData("ports", "192.0.2.70:80", null, "address")]
    [InlineData("ports", "localhost", null, "address")]
    [InlineData("network", null, "8.8.8.0/24", "range")]
    [InlineData("network", null, "192.168.0.0/15", "range")]
    [InlineData("network", null, "10.20.0.0/16,192.168.0.0/16", "range")]
    [InlineData("network", null, "192.0.2.0/24,8.8.8.0/24", "range")]
    [InlineData("network", null, "192.0.2.0/24,,192.0.2.0/25", "range")]
    [InlineData("network", null, "127.0.0.0/24", "range")]
    [InlineData("network", null, null, "range")]
    [InlineData("everything", null, null, "kind")]
    public async Task Only_a_private_address_or_private_networks_up_to_a_16_in_all_are_scanned(string kind, string? address, string? range, string path)
    {
        (ControlHostFixture host, Network network) = await HostAsync();
        await using ControlHostFixture owned = host;

        (HttpStatusCode status, JsonElement problem, _) = await SendAsync(host.Client, HttpMethod.Post, "discovery/scan", new { kind, address, range });

        Assert.Equal((HttpStatusCode.UnprocessableEntity, path), (status, problem.GetProperty("errors")[0].GetProperty("path").GetString()));
        Assert.Equal(0, network.MostInFlight);
        Assert.Null(Scanner(host).Current());
    }

    [Fact]
    public async Task A_network_scan_finds_cameras_by_unicast_discovery_and_by_the_known_ports_and_lists_each_once_with_the_discovered()
    {
        (ControlHostFixture host, Network network) = await HostAsync();
        await using ControlHostFixture owned = host;

        // One camera answers the unicast probe, naming another path than the default one; it is
        // also reached on its port. Another reply is a claim about an address off the network.
        network.UnicastReplies.Add(new DiscoveredDevice(new Uri("http://192.0.2.70:8899/onvif/devices"), "Sim cam1", "H264 Dual"));
        network.UnicastReplies.Add(new DiscoveredDevice(new Uri("http://169.254.169.254/latest"), "Metadata", null));
        network.Open["192.0.2.73"] = [8080];

        (HttpStatusCode status, JsonElement started, _) = await SendAsync(host.Client, HttpMethod.Post, "discovery/scan", new { kind = "network", range = "192.0.2.0/24" });
        Assert.Equal((HttpStatusCode.Accepted, 254), (status, started.GetProperty("total").GetInt64()));
        JsonElement scan = await FinishedScanAsync(host);

        Assert.Equal(("done", 254), (scan.GetProperty("state").GetString(), scan.GetProperty("done").GetInt64()));
        Assert.Equal(["192.0.2.70"], scan.GetProperty("cameras").EnumerateArray().Select(camera => camera.GetProperty("address").GetString()));
        Assert.Equal("Found 1 camera.", scan.GetProperty("message").GetString());
        Assert.InRange(network.MostInFlight, 1, CameraScanner.NetworkParallel);

        (_, JsonElement listed, _) = await SendAsync(host.Client, HttpMethod.Get, "discovery/cameras");
        JsonElement camera = Assert.Single(listed.GetProperty("items").EnumerateArray());
        Assert.Equal(("Sim cam1", 8899), (camera.GetProperty("name").GetString(), camera.GetProperty("port").GetInt32()));
    }

    [Fact]
    public async Task A_network_scan_finds_a_camera_that_ignores_unicast_probes_on_a_known_port()
    {
        (ControlHostFixture host, Network network) = await HostAsync();
        await using ControlHostFixture owned = host;
        network.Open.Remove("192.0.2.71");

        await SendAsync(host.Client, HttpMethod.Post, "discovery/scan", new { kind = "network", range = "192.0.2.64/26" });
        JsonElement scan = await FinishedScanAsync(host);

        JsonElement camera = Assert.Single(scan.GetProperty("cameras").EnumerateArray());
        Assert.Equal(("192.0.2.70", 8899, "192.0.2.70"), (camera.GetProperty("address").GetString(), camera.GetProperty("port").GetInt32(), camera.GetProperty("name").GetString()));
    }

    [Fact]
    public async Task The_networks_offered_are_the_box_own_unless_it_runs_in_a_container_and_the_certificate_address_comes_first()
    {
        await using (ControlHostFixture plain = await ControlHostFixture.StartAsync())
        {
            await plain.SignInAsync();
            (_, JsonElement networks, _) = await SendAsync(plain.Client, HttpMethod.Get, "discovery/networks");
            Assert.Equal(("198.51.100.0/24", false), (networks.GetProperty("suggested").GetString(), networks.GetProperty("inContainer").GetBoolean()));
            Assert.Equal(["198.51.100.0/24"], networks.GetProperty("networks").EnumerateArray().Select(range => range.GetString()));
        }

        await using (ControlHostFixture contained = await ControlHostFixture.StartAsync(services => services.AddSingleton(new ScanNetworkFacts(() => [IPAddress.Parse("172.18.0.3")], InContainer: true))))
        {
            await contained.SignInAsync();
            (_, JsonElement networks, _) = await SendAsync(contained.Client, HttpMethod.Get, "discovery/networks");
            Assert.Equal(JsonValueKind.Null, networks.GetProperty("suggested").ValueKind);
            Assert.True(networks.GetProperty("inContainer").GetBoolean());
        }

        await using (ControlHostFixture certified = await ControlHostFixture.StartAsync(
            services => services.AddSingleton(new ScanNetworkFacts(() => [IPAddress.Parse("172.18.0.3")], InContainer: true)),
            options: options => options with { CertificateAddresses = [IPAddress.Parse("192.168.40.12")] }))
        {
            await certified.SignInAsync();
            (_, JsonElement networks, _) = await SendAsync(certified.Client, HttpMethod.Get, "discovery/networks");
            Assert.Equal("192.168.40.0/24", networks.GetProperty("suggested").GetString());
        }
    }

    [Fact]
    public async Task A_box_on_a_16_is_offered_its_whole_network_and_the_24s_of_the_cameras_found_and_adopted()
    {
        await using ControlHostFixture hosted = await ControlHostFixture.StartAsync(services => services.AddSingleton(
            new ScanNetworkFacts(() => [], InContainer: false, () => [new OwnInterface(IPAddress.Parse("10.20.30.110"), 16)])));
        await hosted.SignInAsync();
        hosted.Services.GetRequiredService<DiscoveryCache>().Remember(new Uri("http://10.20.50.40/onvif/device_service"), "Gate", null);
        hosted.Services.GetRequiredService<DiscoveryCache>().Remember(new Uri("http://10.20.0.9:8899/onvif/device_service"), "Pier", null);
        hosted.Services.GetRequiredService<DiscoveryCache>().Remember(new Uri("http://10.20.50.41/onvif/device_service"), "Loft", null);

        (_, JsonElement networks, _) = await SendAsync(hosted.Client, HttpMethod.Get, "discovery/networks");

        Assert.Equal("10.20.0.0/16", networks.GetProperty("suggested").GetString());
        Assert.Equal(["10.20.30.0/24"], networks.GetProperty("networks").EnumerateArray().Select(range => range.GetString()));
        Assert.Equal(["10.20.0.0/24", "10.20.50.0/24"], networks.GetProperty("cameraNetworks").EnumerateArray().Select(range => range.GetString()).Order(StringComparer.Ordinal));
        Assert.False(networks.GetProperty("inContainer").GetBoolean());
    }

    [Theory]
    [InlineData("10.20.30.110", 8, "10.20.30.0/24")]
    [InlineData("192.168.2.9", 23, "192.168.2.0/23")]
    [InlineData("192.0.2.9", 32, "192.0.2.0/24")]
    public async Task The_prefix_of_the_interface_is_used_unless_it_is_wider_than_a_16_or_no_network(string address, int prefix, string expected)
    {
        await using ControlHostFixture hosted = await ControlHostFixture.StartAsync(services => services.AddSingleton(
            new ScanNetworkFacts(() => [], InContainer: false, () => [new OwnInterface(IPAddress.Parse(address), prefix)])));
        await hosted.SignInAsync();
        (_, JsonElement networks, _) = await SendAsync(hosted.Client, HttpMethod.Get, "discovery/networks");
        Assert.Equal(expected, networks.GetProperty("suggested").GetString());
    }

    [Fact]
    public async Task The_certificate_address_as_a_24_is_offered_only_when_no_lan_interface_is_visible()
    {
        await using ControlHostFixture seen = await ControlHostFixture.StartAsync(
            services => services.AddSingleton(new ScanNetworkFacts(() => [], InContainer: true, () => [new OwnInterface(IPAddress.Parse("10.20.30.110"), 16)])),
            options: options => options with { CertificateAddresses = [IPAddress.Parse("10.20.30.110")] });
        await seen.SignInAsync();
        (_, JsonElement networks, _) = await SendAsync(seen.Client, HttpMethod.Get, "discovery/networks");
        Assert.Equal(("10.20.0.0/16", false), (networks.GetProperty("suggested").GetString(), networks.GetProperty("inContainer").GetBoolean()));

        await using ControlHostFixture blind = await ControlHostFixture.StartAsync(
            services => services.AddSingleton(new ScanNetworkFacts(() => [], InContainer: true, () => [new OwnInterface(IPAddress.Parse("172.18.0.3"), 16)])),
            options: options => options with { CertificateAddresses = [IPAddress.Parse("10.20.30.110")] });
        await blind.SignInAsync();
        (_, JsonElement fallback, _) = await SendAsync(blind.Client, HttpMethod.Get, "discovery/networks");
        Assert.Equal(("10.20.30.0/24", true), (fallback.GetProperty("suggested").GetString(), fallback.GetProperty("inContainer").GetBoolean()));
    }

    [Fact]
    public void A_range_inside_another_is_dropped_before_the_addresses_are_summed()
    {
        IReadOnlyList<ScanRange>? ranges = ScanRanges.Parse("10.20.50.0/24,10.20.0.0/16,10.20.0.0/16");
        Assert.NotNull(ranges);
        Assert.Equal(["10.20.0.0/16"], ranges.Select(range => range.ToString()));
        // Two /16 that do not overlap are too many; a /16 and a /24 inside it are not.
        Assert.Null(ScanRanges.Parse("10.20.0.0/16,10.1.0.0/24"));
    }

    [Theory]
    [InlineData("docker0", true)]
    [InlineData("veth1a2b3c", true)]
    [InlineData("br-4f5e6d", true)]
    [InlineData("virbr0", true)]
    [InlineData("cni0", true)]
    [InlineData("flannel.1", true)]
    [InlineData("tailscale0", true)]
    [InlineData("ztabcdef", true)]
    [InlineData("eth0", false)]
    [InlineData("enp3s0", false)]
    [InlineData("Ethernet", false)]
    public void Docker_vm_cluster_and_vpn_interfaces_are_told_by_their_names(string name, bool isVirtual)
    {
        Assert.Equal(isVirtual, ScanRange.IsVirtualInterface(name));
    }

    private static async Task<string?> SuggestedAsync(bool inContainer, params OwnInterface[] interfaces)
    {
        await using ControlHostFixture hosted = await ControlHostFixture.StartAsync(services => services.AddSingleton(
            new ScanNetworkFacts(() => [], inContainer, () => interfaces)));
        await hosted.SignInAsync();
        (_, JsonElement networks, _) = await SendAsync(hosted.Client, HttpMethod.Get, "discovery/networks");
        return networks.GetProperty("suggested").GetString();
    }

    [Fact]
    public async Task A_compose_bridge_on_a_192_168_network_is_not_the_lan()
    {
        Assert.Equal("10.20.0.0/16", await SuggestedAsync(false,
            new OwnInterface(IPAddress.Parse("192.168.208.1"), 20, "br-4f5e6d7a", false, 0),
            new OwnInterface(IPAddress.Parse("10.20.30.110"), 16, "eth0", true, 1)));
    }

    [Fact]
    public async Task A_real_172_16_lan_counts_next_to_docker0()
    {
        Assert.Equal("172.16.5.0/24", await SuggestedAsync(false,
            new OwnInterface(IPAddress.Parse("172.17.0.1"), 16, "docker0", false, 0),
            new OwnInterface(IPAddress.Parse("172.16.5.9"), 24, "eth0", true, 1)));
    }

    [Fact]
    public async Task With_several_interfaces_the_one_with_the_gateway_comes_first_and_then_the_lowest_in_the_systems_order()
    {
        Assert.Equal("10.20.0.0/16", await SuggestedAsync(false,
            new OwnInterface(IPAddress.Parse("192.168.1.5"), 24, "wlan0", false, 0),
            new OwnInterface(IPAddress.Parse("100.64.0.9"), 10, "tailscale0", true, 1),
            new OwnInterface(IPAddress.Parse("10.20.30.110"), 16, "eth0", true, 2)));
        Assert.Equal("192.168.7.0/24", await SuggestedAsync(false,
            new OwnInterface(IPAddress.Parse("10.9.9.9"), 24, "eth1", false, 5),
            new OwnInterface(IPAddress.Parse("192.168.7.2"), 24, "eth0", false, 2)));
    }

    [Fact]
    public async Task A_container_on_the_host_network_is_offered_the_lan_it_sees_and_is_not_said_to_be_cut_off()
    {
        await using ControlHostFixture hosted = await ControlHostFixture.StartAsync(services => services.AddSingleton(
            new ScanNetworkFacts(() => [IPAddress.Parse("172.17.0.1"), IPAddress.Parse("192.0.2.9")], InContainer: true)));
        await hosted.SignInAsync();
        (_, JsonElement networks, _) = await SendAsync(hosted.Client, HttpMethod.Get, "discovery/networks");
        Assert.Equal(("192.0.2.0/24", false), (networks.GetProperty("suggested").GetString(), networks.GetProperty("inContainer").GetBoolean()));
        Assert.Equal(["192.0.2.0/24", "172.17.0.0/24"], networks.GetProperty("networks").EnumerateArray().Select(range => range.GetString()));
    }

    [Fact]
    public async Task A_port_scan_keeps_no_more_connections_in_flight_than_its_bound()
    {
        int inFlight = 0;
        int most = 0;
        var cache = new DiscoveryCache(TimeProvider.System);
        using var scanner = new CameraScanner(
            async (_, _, _) =>
            {
                int now = Interlocked.Increment(ref inFlight);
                int seen;
                while ((seen = Volatile.Read(ref most)) < now && Interlocked.CompareExchange(ref most, now, seen) != seen)
                {
                }

                await Task.Yield();
                Interlocked.Decrement(ref inFlight);
                return false;
            },
            (service, _) => Task.FromResult(new PortAnswer(service, PortAnswerKind.Nothing)),
            (_, _, _) => Task.FromResult<IReadOnlyList<DiscoveredDevice>>([]),
            (_, _) => Task.FromResult<string?>(null),
            cache,
            _ => false,
            TimeProvider.System,
            NullLogger.Instance);

        Assert.NotNull(scanner.StartPorts(IPAddress.Parse("192.0.2.80")));
        Assert.Null(scanner.StartPorts(IPAddress.Parse("192.0.2.81")));
        await scanner.Running().WaitAsync(TimeSpan.FromSeconds(60));

        ScanSnapshot scan = scanner.Current()!;
        Assert.Equal((ScanState.Done, 65535L, 65535L), (scan.State, scan.Done, scan.Total));
        Assert.InRange(most, 1, CameraScanner.PortScanParallel);
        Assert.Equal("No port is open on that address. Check that the camera is on and that this server can reach it.", scan.Message);
    }

    [Fact]
    public async Task The_product_opener_refuses_an_address_off_the_local_network_before_it_connects()
    {
        PortOpener open = CameraScanner.TcpOpener(TimeProvider.System);

        await Assert.ThrowsAsync<CameraAddressRefusedException>(() => open(IPAddress.Loopback, 80, CancellationToken.None));
        await Assert.ThrowsAsync<CameraAddressRefusedException>(() => open(IPAddress.Parse("169.254.169.254"), 80, CancellationToken.None));
    }

    /// <summary>HTTPS whose certificate the box does not trust: the TLS handshake fails.</summary>
    private sealed class TlsRefusingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException(HttpRequestError.SecureConnectionError, "The remote certificate is invalid.");
    }

    /// <summary>A TLS port asked in plain HTTP: it answers 400.</summary>
    private sealed class GarbageHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("The plain HTTP request was sent to HTTPS port", Encoding.UTF8, "text/plain") });
    }

    /// <summary>A router's or a camera's web page: HTML to anything.</summary>
    private sealed class PageHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<!DOCTYPE html><html><body>Sign in</body></html>", Encoding.UTF8, "text/html") });
    }
}
