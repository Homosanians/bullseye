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
                found.TryAdd(device.DeviceService.Host, device);
            }
        }

        LogDiscovered(found.Count, listeners.Count);
        return [.. found.Values.OrderBy(device => device.DeviceService.Host, StringComparer.Ordinal)];
    }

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
