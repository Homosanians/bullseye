using System.Net;
using System.Net.Sockets;

namespace Bullseye.Control.Host.Notifications;

/// <summary>
/// Where Bullseye will connect as a mail client. The host is chosen by an admin, so without a rule it would be a way to make the
/// box connect to its own loopback services or a cloud metadata service. A mail server may be anywhere else (a mail account on the
/// internet is the usual case), so the rule refuses only: loopback, link-local (169.254.0.0/16 and fe80::/10, where cloud
/// metadata services live), fd00:ec2::/32, unspecified, multicast and broadcast addresses, and the names <c>localhost</c> and
/// those under <c>.localhost</c>. An IPv4 address written as IPv6 is judged as IPv4.
/// <para>
/// The rule is applied to a literal when the settings are saved and again to every address a name resolves to, at the moment of
/// connecting, so a name that resolves to loopback later is refused too. A test swaps the address rule to reach its loopback server.
/// </para>
/// </summary>
public sealed class MailTargets(Func<IPAddress, bool>? mayReach = null)
{
    /// <summary>The longest a host name may be.</summary>
    public const int MaxHostLength = 253;

    private readonly Func<IPAddress, bool> _mayReach = mayReach ?? MayReachByDefault;

    public bool MayReach(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return _mayReach(address);
    }

    /// <summary>
    /// True when the text can be a host: letters, digits, dots, hyphens and underscores, or an IP address literal, 1 to 253
    /// characters. No scheme, path, port or space.
    /// </summary>
    public static bool IsHostName(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (host.Length is 0 or > MaxHostLength)
        {
            return false;
        }

        return IPAddress.TryParse(host, out _) || host.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '.' or '-' or '_');
    }

    /// <summary>What can be judged of a host before connecting: a literal by the address rule, a name unless it is a local one.</summary>
    public bool MayTry(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (!IsHostName(host))
        {
            return false;
        }

        if (IPAddress.TryParse(host, out IPAddress? literal))
        {
            return MayReach(literal);
        }

        return !(host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The default address rule.</summary>
    public static bool MayReachByDefault(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.Broadcast))
        {
            return false;
        }

        byte[] b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return !(b[0] == 0 || b[0] >= 224 || (b[0] == 169 && b[1] == 254));
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            // An IPv4 address hidden in an IPv6 one is judged as IPv4: IPv4-compatible (::a.b.c.d), NAT64 (64:ff9b::/96) and 6to4 (2002::/16).
            if (b[..12].All(value => value == 0))
            {
                return MayReachByDefault(new IPAddress(b[12..]));
            }

            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B && b[4..12].All(value => value == 0))
            {
                return MayReachByDefault(new IPAddress(b[12..]));
            }

            if (b[0] == 0x20 && b[1] == 0x02)
            {
                return MayReachByDefault(new IPAddress(b[2..6]));
            }

            bool linkLocal = b[0] == 0xFE && (b[1] & 0xC0) == 0x80;
            bool metadata = b[0] == 0xFD && b[1] == 0x00 && b[2] == 0x0E && b[3] == 0xC2;
            return !(linkLocal || metadata || b[0] == 0xFF);
        }

        return false;
    }

    /// <summary>
    /// Opens a TCP connection to the host: a name is resolved here and only the addresses the rule allows are tried, so the
    /// connection goes to an address that was judged. The caller owns the socket.
    /// </summary>
    /// <exception cref="SocketException">The host or its addresses are refused, the name does not resolve, or nothing answers.</exception>
    public async Task<Socket> ConnectAsync(string host, int port, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (port is < 1 or > 65535 || !MayTry(host))
        {
            throw new SocketException((int)SocketError.AccessDenied);
        }

        IPAddress[] addresses = IPAddress.TryParse(host, out IPAddress? literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(host, cancellation).ConfigureAwait(false);
        IPAddress[] allowed = [.. addresses.Where(MayReach).OrderBy(address => address.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)];
        if (allowed.Length == 0)
        {
            throw new SocketException((int)SocketError.AccessDenied);
        }

        SocketException? last = null;
        foreach (IPAddress address in allowed)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, port), cancellation).ConfigureAwait(false);
                return socket;
            }
            catch (SocketException error)
            {
                socket.Dispose();
                last = error;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw last!;
    }
}
