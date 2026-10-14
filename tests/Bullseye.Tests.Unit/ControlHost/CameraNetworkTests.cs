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
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    public async Task The_products_connector_does_not_connect_to_the_loopback_even_by_name(string host)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using HttpClient client = CameraNetwork.Client(CameraNetwork.Handler());

        HttpRequestException error = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(new Uri($"http://{host}:{port}/onvif/device_service")));

        Assert.True(CameraNetwork.IsRefusal(error));
        Assert.False(listener.Pending());
    }
}
