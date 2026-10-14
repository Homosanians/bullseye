using System.Net;
using System.Net.Sockets;
using Bullseye.Control.Host.Adoption;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>Which addresses the wizard reaches, and the product's connector, which only ever connects to those (here: refuses the loopback).</summary>
public class CameraNetworkTests
{
    [Theory]
    [InlineData("10.0.0.5")]
    [InlineData("10.255.255.255")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.254")]
    [InlineData("192.168.1.64")]
    [InlineData("192.0.2.61")]
    [InlineData("198.51.100.7")]
    [InlineData("203.0.113.9")]
    [InlineData("fd12:3456:789a::1")]
    [InlineData("fc00::1")]
    [InlineData("2001:db8::61")]
    [InlineData("::ffff:192.168.1.64")]
    public void A_camera_on_a_local_network_may_be_reached(string address)
    {
        Assert.True(CameraNetwork.MayReach(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.1.2.3")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("169.254.1.1")]
    [InlineData("fe80::1")]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    [InlineData("224.0.0.251")]
    [InlineData("239.255.255.250")]
    [InlineData("ff02::1")]
    [InlineData("255.255.255.255")]
    [InlineData("240.0.0.1")]
    [InlineData("100.64.0.1")]
    [InlineData("172.15.255.255")]
    [InlineData("172.32.0.1")]
    [InlineData("8.8.8.8")]
    [InlineData("1.1.1.1")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("::ffff:8.8.8.8")]
    [InlineData("fd00:ec2::254")]
    public void Anything_else_is_not_reached(string address)
    {
        // fd00:ec2::254 is a unique local address, and also where a cloud keeps its IPv6 metadata service.
        Assert.False(CameraNetwork.MayReach(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("192.0.2.61", true)]
    [InlineData("[2001:db8::61]", true)]
    [InlineData("camera.lan", true)]
    [InlineData("gate", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("127.0.0.1.", false)]
    [InlineData("169.254.169.254.", false)]
    [InlineData("10.0.0.1.", true)]
    [InlineData("[::1]", false)]
    [InlineData("localhost", false)]
    [InlineData("LocalHost.", false)]
    [InlineData("cam.localhost", false)]
    public void A_host_is_judged_before_connecting_as_far_as_it_can_be(string host, bool expected)
    {
        Assert.Equal(expected, CameraNetwork.MayTry(host));
    }

    [Fact]
    public void The_products_connector_follows_no_redirect_uses_no_proxy_and_keeps_no_cookies()
    {
        using SocketsHttpHandler handler = CameraNetwork.Handler();

        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseProxy);
        Assert.False(handler.UseCookies);
        Assert.Null(handler.Credentials);
        Assert.False(handler.PreAuthenticate);
        Assert.NotNull(handler.ConnectCallback);

        using HttpClient client = CameraNetwork.Client(CameraNetwork.Handler());
        Assert.Equal(Timeout.InfiniteTimeSpan, client.Timeout);
        Assert.Equal(CameraNetwork.MaxReplyBytes, client.MaxResponseContentBufferSize);
    }

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("localhost", false)]
    [InlineData("camera.lan", true)]
    public async Task The_products_connector_does_not_connect_to_the_loopback_even_by_name(string host, bool throughResolver)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Task<TcpClient> accepted = listener.AcceptTcpClientAsync(bound.Token).AsTask();

        // A name with one address on the loopback and one at a metadata service: neither is dialled.
        HostResolver? resolve = throughResolver ? (_, _) => Task.FromResult<IPAddress[]>([IPAddress.Loopback, IPAddress.Parse("169.254.169.254")]) : null;
        using HttpClient client = CameraNetwork.Client(CameraNetwork.Handler(resolve));

        HttpRequestException error = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(new Uri($"http://{host}:{port}/onvif/device_service"), bound.Token));

        Assert.True(CameraNetwork.IsRefusal(error));
        Assert.False(accepted.IsCompleted);
        listener.Stop();
    }

    [Fact]
    public async Task A_name_counts_as_local_only_when_every_address_it_has_is()
    {
        var time = new Bullseye.Tests.Unit.Media.ManualTimeProvider(DateTimeOffset.UnixEpoch);
        static HostResolver To(params string[] addresses) => (_, _) => Task.FromResult<IPAddress[]>([.. addresses.Select(IPAddress.Parse)]);

        Assert.Equal(HostCheck.Local, await CameraNetwork.CheckAsync("cam.lan", To("192.168.1.5", "fd00::5"), time, CancellationToken.None));
        Assert.Equal(HostCheck.NotLocal, await CameraNetwork.CheckAsync("cam.lan", To("192.168.1.5", "127.0.0.1"), time, CancellationToken.None));
        Assert.Equal(HostCheck.DoesNotResolve, await CameraNetwork.CheckAsync("cam.lan", To(), time, CancellationToken.None));
        Assert.Equal(HostCheck.DoesNotResolve, await CameraNetwork.CheckAsync("cam.lan", (_, _) => throw new SocketException(11001), time, CancellationToken.None));
        Assert.Equal(HostCheck.DoesNotResolve, await CameraNetwork.CheckAsync("cam.lan", (_, _) => throw new ArgumentException("A name the resolver does not take."), time, CancellationToken.None));
        Assert.Equal(HostCheck.DoesNotResolve, await CameraNetwork.CheckAsync("cam.lan", (_, _) => Task.FromException<IPAddress[]>(new InvalidOperationException("Broken.")), time, CancellationToken.None));
        using var gone = new CancellationTokenSource();
        await gone.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CameraNetwork.CheckAsync("cam.lan", To("192.168.1.5"), time, gone.Token));
        Assert.Equal(HostCheck.NotLocal, await CameraNetwork.CheckAsync("169.254.169.254.", To("192.168.1.5"), time, CancellationToken.None));
        Assert.Equal(HostCheck.Local, await CameraNetwork.CheckAsync("192.168.1.5", (_, _) => throw new InvalidOperationException("A literal is not resolved."), time, CancellationToken.None));
    }
}
