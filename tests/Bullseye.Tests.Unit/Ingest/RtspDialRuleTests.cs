using System.Net;
using System.Net.Sockets;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Security;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>
/// The address rule a stream's dialer applies at every connect, after the name is resolved, against a real listener on
/// the loopback: a name that resolved to a camera when the wizard checked it may resolve to the box itself later.
/// </summary>
public sealed class RtspDialRuleTests : IDisposable
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    public RtspDialRuleTests() => _listener.Start();

    public void Dispose() => _listener.Dispose();

    private int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    private static async Task<RtspSessionEnd> DialAsync(string address, Func<IPAddress, bool>? rule, CancellationToken cancellation = default)
    {
        var options = new RtspStreamOptions
        {
            CameraId = "gate",
            Role = StreamRole.Main,
            Address = new Uri(address),
            HandshakeTimeout = TimeSpan.FromSeconds(2),
            MayConnectTo = rule,
        };
        using var session = new RtspStreamSession(options, new RtspStreamTimelines(new UnifiedClock(TimeProvider.System)), new RtspStreamCallbacks(), TimeProvider.System, NullLogger.Instance);
        return await session.RunAsync(cancellation).WaitAsync(Guard, CancellationToken.None);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    public async Task An_address_off_the_local_network_is_refused_without_a_connection(string host)
    {
        RtspSessionEnd end = await DialAsync($"rtsp://{host}:{Port}/stream", CameraAddresses.MayReach);

        Assert.Equal(RtspEndReason.Refused, end.Reason);
        Assert.Equal(RtspStreamSession.NotAllowedDetail, end.Detail);
        Assert.DoesNotContain(host, end.Detail, StringComparison.Ordinal);
        Assert.False(_listener.Pending());
    }

    [Fact]
    public async Task An_address_the_rule_allows_is_dialled()
    {
        using var stop = new CancellationTokenSource();
        Task<RtspSessionEnd> dialling = DialAsync($"rtsp://localhost:{Port}/stream", IPAddress.IsLoopback, stop.Token);

        using TcpClient accepted = await _listener.AcceptTcpClientAsync().WaitAsync(Guard);
        await stop.CancelAsync();
        await dialling;
    }

    [Theory]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.31.0.1", true)]
    [InlineData("192.168.1.10", true)]
    [InlineData("192.0.2.10", true)]
    [InlineData("fd12::1", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("fd00:ec2::254", false)]
    public void The_rule_allows_the_local_networks_only(string address, bool allowed)
    {
        Assert.Equal(allowed, CameraAddresses.MayReach(IPAddress.Parse(address)));
    }
}
