using System.Net;
using System.Net.Sockets;

namespace Bullseye.Diagnostics.Redaction;

/// <summary>The class an address token keeps.</summary>
internal static class AddressClass
{
    private const string Lan = "lan-ip";
    private const string Public = "public-ip";
    private const string Link6 = "ip6-link";
    private const string Public6 = "ip6-public";

    /// <summary>Every prefix <see cref="Prefix"/> gives.</summary>
    internal static readonly string[] Prefixes = [Lan, Public, Link6, Public6];

    /// <summary><c>lan-ip</c>, <c>public-ip</c>, <c>ip6-link</c> or <c>ip6-public</c>; null for loopback and unspecified, kept as is.</summary>
    /// <remarks>
    /// LAN: 10/8, 172.16/12, 192.168/16, 100.64/10 (carrier-grade NAT) and 169.254/16 for IPv4; link-local fe80::/10,
    /// site-local fec0::/10 and unique-local fc00::/7 for IPv6. Every other address is public.
    /// </remarks>
    internal static string? Prefix(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address)
            || address.Equals(IPAddress.Any)
            || address.Equals(IPAddress.IPv6Any)
            || address.Equals(IPAddress.IPv6None))
        {
            return null;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return IsLan4(address.GetAddressBytes()) ? Lan : Public;
        }

        byte[] bytes = address.GetAddressBytes();
        bool lan = address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || (bytes[0] & 0xFE) == 0xFC;
        return lan ? Link6 : Public6;
    }

    private static bool IsLan4(byte[] b) =>
        b[0] == 10
        || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
        || (b[0] == 192 && b[1] == 168)
        || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)
        || (b[0] == 169 && b[1] == 254);
}
