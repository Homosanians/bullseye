using System.Net;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// The client's address, as the sign-in throttle counts it and the log names it.
/// <para>
/// Today that is the connection's remote address. Task 29 (reverse proxy, decision D16) makes
/// this the one place that reads the forwarded address: only in proxy mode, only when the
/// connection comes from a listed proxy, never a header value that was not checked against that
/// list. Kestrel always knows the remote address, so this is not null in production; null (the
/// in-memory test server without an address) makes every such attempt one shared source.
/// </para>
/// </summary>
public static class ClientAddress
{
    public static IPAddress? Of(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Connection.RemoteIpAddress;
    }
}
