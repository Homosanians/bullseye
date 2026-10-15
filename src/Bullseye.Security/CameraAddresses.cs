using System.Net;
using System.Net.Sockets;

namespace Bullseye.Security;

/// <summary>
/// Which addresses Bullseye connects to as a camera: the rule the control plane's wizard applies before it sends a
/// request, and the media core applies again at every connect of a stream it was given by the control plane, after the
/// name is resolved (a name that resolved to a camera when it was checked may resolve elsewhere later). Without it, a
/// camera address would be a way to make the box connect to its own loopback services, a cloud metadata service
/// (169.254.169.254) or any host on the internet. Cameras are on the local network, so that is all it reaches:
/// <list type="bullet">
/// <item>IPv4 private networks (RFC 1918): 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16;</item>
/// <item>IPv6 unique local addresses: fc00::/7, except fd00:ec2::/32, where a cloud keeps its IPv6 metadata service;</item>
/// <item>the documentation networks 192.0.2.0/24, 198.51.100.0/24, 203.0.113.0/24 and
/// 2001:db8::/32, which are routed nowhere, so allowing them reaches nothing real; the simulated
/// cameras and the tests use them.</item>
/// </list>
/// Everything else is refused: loopback, link-local (169.254.0.0/16 and fe80::/10, where cloud
/// metadata services live; a camera that fell back to a link-local address is added after it is
/// given a real one), unspecified, multicast, broadcast, shared address space (100.64.0.0/10) and
/// every public address. An IPv4 address written as IPv6 (<c>::ffff:127.0.0.1</c>) is judged as IPv4.
/// </summary>
public static class CameraAddresses
{
    public static bool MayReach(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = address.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] is >= 16 and <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 192 && b[1] == 0 && b[2] == 2)
                || (b[0] == 198 && b[1] == 51 && b[2] == 100)
                || (b[0] == 203 && b[1] == 0 && b[2] == 113);
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            byte[] b = address.GetAddressBytes();
            bool metadata = b[0] == 0xFD && b[1] == 0x00 && b[2] == 0x0E && b[3] == 0xC2;
            return ((b[0] & 0xFE) == 0xFC && !metadata)
                || (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8);
        }

        return false;
    }
}
