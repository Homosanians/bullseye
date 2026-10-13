using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Bullseye.Tools.CameraSim.Onvif;

/// <summary>
/// Answers WS-Discovery probes for the simulated cameras. It only ever answers: it sends
/// nothing until a probe arrives, and then sends one match per camera to the address the
/// probe came from and nowhere else. It announces nothing on its own.
/// </summary>
/// <remarks>
/// Off by default, and for a reason: once enabled it answers every probe with one datagram per
/// camera, sent to the source address of the probe. UDP source addresses can be forged, so on a
/// network that is not trusted this is a way to have the simulator send eight datagrams to a
/// third party for each one it receives. Enable it only on a network you control.
/// </remarks>
public sealed class DiscoveryResponder : IDisposable
{
    /// <summary>The group and port WS-Discovery probes are sent to.</summary>
    public static readonly IPEndPoint Multicast = new(IPAddress.Parse("239.255.255.250"), 3702);

    private readonly UdpClient _udp;
    private readonly IReadOnlyDictionary<int, OnvifResponder> _responders;

    /// <param name="listen">Where to wait for probes.</param>
    /// <param name="group">The multicast group to join, or null to hear only what is sent to <paramref name="listen"/> itself.</param>
    /// <param name="responders">The cameras, by the port their device service listens on.</param>
    public DiscoveryResponder(IPEndPoint listen, IPAddress? group, IReadOnlyDictionary<int, OnvifResponder> responders)
    {
        ArgumentNullException.ThrowIfNull(listen);
        ArgumentNullException.ThrowIfNull(responders);
        _responders = responders;
        _udp = new UdpClient(AddressFamily.InterNetwork);
        try
        {
            _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _udp.Client.Bind(listen);
            if (group is not null)
            {
                _udp.JoinMulticastGroup(group);
            }
        }
        catch
        {
            _udp.Dispose();
            throw;
        }
    }

    /// <summary>Where probes are received; tells the port when the system chose it.</summary>
    public IPEndPoint LocalEndPoint => (IPEndPoint)_udp.Client.LocalEndPoint!;

    /// <summary>Answers probes until cancelled.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                UdpReceiveResult probe = await _udp.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                string text = Encoding.UTF8.GetString(probe.Buffer);
                if (!IsProbe(text))
                {
                    continue;
                }

                string local = LocalAddressToward(probe.RemoteEndPoint);
                foreach ((int port, OnvifResponder responder) in _responders)
                {
                    byte[] match = Encoding.UTF8.GetBytes(responder.ProbeMatch(text, [new Uri($"http://{local}:{port}/onvif/device_service")]));
                    await _udp.SendAsync(match, probe.RemoteEndPoint, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (SocketException)
            {
                // One prober that went away must not end the answers to the others.
            }
        }
    }

    public void Dispose() => _udp.Dispose();

    /// <summary>A probe names the Probe action; a match, a hello or anything else on the group is not answered.</summary>
    private static bool IsProbe(string text) =>
        text.Contains("discovery/Probe<", StringComparison.Ordinal) && !text.Contains("ProbeMatches", StringComparison.Ordinal);

    /// <summary>The address the prober reaches this machine at: the one a socket would send to it from.</summary>
    private static string LocalAddressToward(IPEndPoint prober)
    {
        using var route = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        route.Connect(prober);
        return ((IPEndPoint)route.LocalEndPoint!).Address.ToString();
    }
}
