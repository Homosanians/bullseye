using System.Net;
using System.Net.Sockets;

namespace Bullseye.Control.Host.Notifications;

/// <summary>
/// Opens the push client's connections with one name lookup per address family, IPv4 first.
/// <para>
/// A combined lookup sends the A and AAAA queries together, and some home routers drop one of the pair's answers: every
/// lookup then waits out the resolver's 5 s timeout, which is the whole connect timeout, so every push failed as "did not
/// answer" (seen on a real server). Asked one family at a time, the same router answers in milliseconds.
/// </para>
/// </summary>
public static class PushConnect
{
    /// <summary>Looks up the addresses of one family; empty when the name has none of it.</summary>
    public delegate Task<IPAddress[]> Lookup(string host, AddressFamily family, CancellationToken cancellation);

    /// <summary>The system's lookup, one family per call.</summary>
    public static async Task<IPAddress[]> SystemLookup(string host, AddressFamily family, CancellationToken cancellation)
    {
        try
        {
            return await Dns.GetHostAddressesAsync(host, family, cancellation).ConfigureAwait(false);
        }
        catch (SocketException)
        {
            // No address of this family, or none at all: the other family may still have one.
            return [];
        }
    }

    /// <summary>The <see cref="SocketsHttpHandler.ConnectCallback"/> of the push client.</summary>
    public static Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> Callback(Lookup lookup)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        return (context, cancellation) => ConnectAsync(context.DnsEndPoint, lookup, cancellation);
    }

    /// <summary>The addresses to try, in order: IPv4, then IPv6 where the system has it.</summary>
    public static async Task<IReadOnlyList<IPAddress>> AddressesAsync(string host, Lookup lookup, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        if (IPAddress.TryParse(host, out IPAddress? literal))
        {
            return [literal];
        }

        Task<IPAddress[]> v4 = lookup(host, AddressFamily.InterNetwork, cancellation);
        Task<IPAddress[]> v6 = Socket.OSSupportsIPv6 ? lookup(host, AddressFamily.InterNetworkV6, cancellation) : Task.FromResult<IPAddress[]>([]);
        await Task.WhenAll(v4, v6).ConfigureAwait(false);
        return [.. v4.Result, .. v6.Result];
    }

    private static async ValueTask<Stream> ConnectAsync(DnsEndPoint target, Lookup lookup, CancellationToken cancellation)
    {
        IReadOnlyList<IPAddress> addresses = await AddressesAsync(target.Host, lookup, cancellation).ConfigureAwait(false);
        if (addresses.Count == 0)
        {
            throw new SocketException((int)SocketError.HostNotFound);
        }

        Exception? last = null;
        foreach (IPAddress address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, target.Port), cancellation).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException error)
            {
                // A family with no route fails at once; the next address is tried.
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
