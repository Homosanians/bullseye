using System.Net;
using System.Net.Sockets;
using Bullseye.Control.Onvif;

namespace Bullseye.Control.Host.Adoption;

/// <summary>Makes the HTTP handler a camera's ONVIF services are reached through. The product's is <see cref="CameraNetwork.Handler"/>; a test's is a simulated camera.</summary>
public delegate HttpMessageHandler OnvifConnector(Uri deviceService);

/// <summary>Looks for ONVIF cameras on the local network. The product's is <see cref="WsDiscoveryClient.DiscoverAsync"/>; a test's answers what the test set.</summary>
public delegate Task<IReadOnlyList<DiscoveredDevice>> CameraDiscovery(TimeSpan wait, CancellationToken cancellation);

/// <summary>Resolves a host name to its addresses. The product's is <see cref="Dns.GetHostAddressesAsync(string, CancellationToken)"/>; a test's answers what the test set.</summary>
public delegate Task<IPAddress[]> HostResolver(string host, CancellationToken cancellation);

/// <summary>What <see cref="CameraNetwork.CheckAsync"/> found out about a host.</summary>
public enum HostCheck
{
    /// <summary>A literal on a local network, or a name every address of which is.</summary>
    Local,

    /// <summary>Not on a local network, or a name with at least one address that is not.</summary>
    NotLocal,

    /// <summary>A name that does not resolve on this box, or not in time.</summary>
    DoesNotResolve,
}

/// <summary>
/// An address the wizard was asked to reach is not a camera on the local network. Thrown at
/// connect time, so that a host name is judged by every address it resolves to. The message names
/// no address.
/// </summary>
public sealed class CameraAddressRefusedException : Exception
{
    public CameraAddressRefusedException()
        : base("The address is not on a local network, so the box does not connect to it.")
    {
    }

    public CameraAddressRefusedException(string message)
        : base(message)
    {
    }

    public CameraAddressRefusedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Which addresses the adoption wizard sends requests to. The wizard makes the box connect to an
/// address a person typed or a multicast reply named, so without a rule it is a way to make the
/// box ask its own loopback services, a cloud metadata service (169.254.169.254) or any host on
/// the internet. Cameras are on the local network, so that is all it reaches:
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
public static class CameraNetwork
{
    /// <summary>The longest a connection to a camera may take to open. Wall-clock: it is the socket's.</summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);

    /// <summary>The largest ONVIF reply read; a camera's answers are a few kilobytes.</summary>
    public const int MaxReplyBytes = 1024 * 1024;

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

    /// <summary>
    /// What can be judged of a host before connecting: an address literal by <see cref="MayReach"/>;
    /// a name is refused when it is <c>localhost</c> or under <c>.localhost</c> and otherwise left to
    /// the check at connect time, after it is resolved.
    /// </summary>
    public static bool MayTry(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        string bare = Bare(host);
        if (IPAddress.TryParse(bare, out IPAddress? literal))
        {
            return MayReach(literal);
        }

        return !(bare.Equals("localhost", StringComparison.OrdinalIgnoreCase) || bare.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The longest a name may take to resolve when it is checked before it is handed on.</summary>
    public static readonly TimeSpan ResolveLimit = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Judges a host that another process will dial (the media core dials a stream address typed by
    /// hand): a literal by <see cref="MayReach"/>, a name by resolving it here, bounded by
    /// <see cref="ResolveLimit"/> on <paramref name="time"/>, and only when every address it resolves
    /// to may be reached, because the other process dials whichever it gets. Stricter than the
    /// connect-time check of <see cref="Handler"/>, which dials only the allowed ones.
    /// </summary>
    public static async Task<HostCheck> CheckAsync(string host, HostResolver resolve, TimeProvider time, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(resolve);
        ArgumentNullException.ThrowIfNull(time);
        cancellation.ThrowIfCancellationRequested();
        if (!MayTry(host))
        {
            return HostCheck.NotLocal;
        }

        string bare = Bare(host);
        if (IPAddress.TryParse(bare, out _))
        {
            return HostCheck.Local;
        }

        using var limit = new CancellationTokenSource(ResolveLimit, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, limit.Token);
        IPAddress[] addresses;
        try
        {
            addresses = await resolve(bare, linked.Token).WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // A name the resolver cannot use (ArgumentException), a failed lookup, the limit: all mean it does not resolve.
            return HostCheck.DoesNotResolve;
        }

        return addresses.Length == 0 ? HostCheck.DoesNotResolve
            : addresses.All(MayReach) ? HostCheck.Local
            : HostCheck.NotLocal;
    }

    /// <summary>The host without IPv6 brackets and without the one trailing dot a fully qualified name may have, so that <c>127.0.0.1.</c> is judged as the literal it is.</summary>
    private static string Bare(string host)
    {
        string bare = host.Trim('[', ']');
        return bare.EndsWith('.') ? bare[..^1] : bare;
    }

    /// <summary>
    /// The product's connector: a handler that connects only to the addresses <see cref="MayReach"/>
    /// allows, after resolving a name, and so also after any redirect; that follows no redirect;
    /// that goes through no proxy (a proxy from the environment would carry the camera's login to
    /// another host); and that keeps no cookies and sends no credentials of its own.
    /// </summary>
    /// <param name="resolve">How names are resolved; the system's resolver when null.</param>
    public static SocketsHttpHandler Handler(HostResolver? resolve = null) => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        Credentials = null,
        PreAuthenticate = false,
        ConnectTimeout = ConnectTimeout,
        MaxResponseHeadersLength = 64,
        PooledConnectionLifetime = TimeSpan.FromMinutes(1),
        ConnectCallback = (context, cancellation) => ConnectAsync(context, resolve ?? Dns.GetHostAddressesAsync, cancellation),
    };

    /// <summary>A client for one camera: no time limit of its own (the caller's token on the injected clock is the limit), and a bounded reply.</summary>
    public static HttpClient Client(HttpMessageHandler handler) => new(handler, disposeHandler: true)
    {
        Timeout = Timeout.InfiniteTimeSpan,
        MaxResponseContentBufferSize = MaxReplyBytes,
    };

    /// <summary>True when <paramref name="error"/> or one of its causes is the refusal of an address.</summary>
    public static bool IsRefusal(Exception? error)
    {
        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
        {
            if (cause is CameraAddressRefusedException)
            {
                return true;
            }
        }

        return false;
    }

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, HostResolver resolve, CancellationToken cancellation)
    {
        string host = Bare(context.DnsEndPoint.Host);
        IPAddress[] addresses = IPAddress.TryParse(host, out IPAddress? literal)
            ? [literal]
            : await resolve(host, cancellation).ConfigureAwait(false);
        IPAddress[] allowed = [.. addresses.Where(MayReach)];
        if (allowed.Length == 0)
        {
            throw new CameraAddressRefusedException();
        }

        Exception? last = null;
        foreach (IPAddress address in allowed)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), cancellation).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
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
