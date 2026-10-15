using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Bullseye.Control.Onvif;

/// <summary>
/// Finds ONVIF cameras on the local network with WS-Discovery: one multicast probe per
/// network interface, then a wait for replies. Multicast does not cross routers, so a
/// camera on another subnet has to be added by address.
/// </summary>
public sealed partial class WsDiscoveryClient(ILogger<WsDiscoveryClient> logger)
{
    private static readonly IPEndPoint Multicast = new(IPAddress.Parse("239.255.255.250"), 3702);

    public async Task<IReadOnlyList<DiscoveredDevice>> DiscoverAsync(TimeSpan wait, CancellationToken cancellationToken)
    {
        byte[] probe = Encoding.UTF8.GetBytes(OnvifMessages.DiscoveryProbe(Guid.NewGuid()));
        var found = new Dictionary<string, DiscoveredDevice>(StringComparer.OrdinalIgnoreCase);
        var listeners = new List<Task<List<DiscoveredDevice>>>();

        foreach (IPAddress local in LocalIPv4Addresses())
        {
            listeners.Add(ProbeFromAsync(local, probe, wait, cancellationToken));
        }

        foreach (List<DiscoveredDevice> devices in await Task.WhenAll(listeners).ConfigureAwait(false))
        {
            foreach (DiscoveredDevice device in devices)
            {
                // One device per device service address (host and port): two cameras can share a host.
                found.TryAdd($"{device.DeviceService.Host}:{device.DeviceService.Port}", device);
            }
        }

        LogDiscovered(found.Count, listeners.Count);
        return [.. found.Values.OrderBy(device => device.DeviceService.Host, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Sends the WS-Discovery probe by unicast to UDP 3702 of each of <paramref name="targets"/>,
    /// for networks multicast does not reach (a container on a bridge network, a VM), then waits
    /// <paramref name="wait"/> for replies. Many cameras answer a unicast probe; those that do not
    /// are found another way. A reply is only a claim: the caller judges the address it names.
    /// </summary>
    public async Task<IReadOnlyList<DiscoveredDevice>> ProbeUnicastAsync(IReadOnlyList<IPAddress> targets, TimeSpan wait, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(targets);
        byte[] probe = Encoding.UTF8.GetBytes(OnvifMessages.DiscoveryProbe(Guid.NewGuid()));
        var found = new Dictionary<string, DiscoveredDevice>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
            if (OperatingSystem.IsWindows())
            {
                // SIO_UDP_CONNRESET off: an ICMP "port unreachable" from one address must not break the receive of the others' replies.
                const int UdpConnectionReset = -1744830452;
                udp.Client.IOControl(UdpConnectionReset, [0, 0, 0, 0], null);
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task<List<DiscoveredDevice>> replies = ReceiveAsync(udp, timeout.Token);
            foreach (IPAddress target in targets.Where(target => target.AddressFamily == AddressFamily.InterNetwork))
            {
                try
                {
                    await udp.SendAsync(probe, new IPEndPoint(target, Multicast.Port), cancellationToken).ConfigureAwait(false);
                }
                catch (SocketException exception)
                {
                    // An address with no route, or one the system will not send to: the others still go.
                    LogUnicastSkipped(exception.SocketErrorCode);
                }
            }

            timeout.CancelAfter(wait);
            foreach (DiscoveredDevice device in await replies.ConfigureAwait(false))
            {
                found.TryAdd($"{device.DeviceService.Host}:{device.DeviceService.Port}", device);
            }
        }
        catch (SocketException exception)
        {
            LogUnicastSkipped(exception.SocketErrorCode);
        }

        LogDiscoveredByUnicast(found.Count, targets.Count);
        return [.. found.Values];
    }

    private static async Task<List<DiscoveredDevice>> ReceiveAsync(UdpClient udp, CancellationToken stop)
    {
        var devices = new List<DiscoveredDevice>();
        while (true)
        {
            try
            {
                UdpReceiveResult result = await udp.ReceiveAsync(stop).ConfigureAwait(false);
                devices.AddRange(OnvifMessages.ParseProbeMatches(Encoding.UTF8.GetString(result.Buffer)));
                if (devices.Count > 4096)
                {
                    // A flood is not a network of cameras.
                    return devices;
                }
            }
            catch (OperationCanceledException)
            {
                return devices;
            }
            catch (SocketException)
            {
                // Windows reports an ICMP "port unreachable" from an earlier send as an error on the next receive.
                if (stop.IsCancellationRequested)
                {
                    return devices;
                }
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Unicast discovery found {Count} device(s) among {Targets} address(es)")]
    private partial void LogDiscoveredByUnicast(int count, int targets);

    [LoggerMessage(Level = LogLevel.Debug, Message = "A unicast discovery probe was not sent: {Error}")]
    private partial void LogUnicastSkipped(SocketError error);

    private static IEnumerable<IPAddress> LocalIPv4Addresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(nic => nic.OperationalStatus == OperationalStatus.Up
                && nic.NetworkInterfaceType != NetworkInterfaceType.Loopback
                && nic.SupportsMulticast)
            .SelectMany(nic => nic.GetIPProperties().UnicastAddresses)
            .Select(address => address.Address)
            .Where(address => address.AddressFamily == AddressFamily.InterNetwork);

    private async Task<List<DiscoveredDevice>> ProbeFromAsync(
        IPAddress local,
        byte[] probe,
        TimeSpan wait,
        CancellationToken cancellationToken)
    {
        var devices = new List<DiscoveredDevice>();
        try
        {
            using var udp = new UdpClient(new IPEndPoint(local, 0));
            await udp.SendAsync(probe, Multicast, cancellationToken).ConfigureAwait(false);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(wait);
            while (true)
            {
                UdpReceiveResult result = await udp.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                devices.AddRange(OnvifMessages.ParseProbeMatches(Encoding.UTF8.GetString(result.Buffer)));
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The wait is over; this is the normal way out.
        }
        catch (SocketException exception)
        {
            LogInterfaceSkipped(local, exception.Message);
        }

        return devices;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Discovery found {Count} device(s) across {Interfaces} interface(s)")]
    private partial void LogDiscovered(int count, int interfaces);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Discovery skipped interface {Address}: {Reason}")]
    private partial void LogInterfaceSkipped(IPAddress address, string reason);
}
