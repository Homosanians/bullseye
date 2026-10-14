using System.Net;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// The client's address, as the sign-in throttle counts it and the log names it: the one place
/// that reads it.
/// <para>
/// It is the connection's remote address after <see cref="ListenSetup"/> has run. In proxy mode
/// that is the address in <c>X-Forwarded-For</c> when, and only when, the connection came from a
/// listed proxy (the forwarded-headers middleware rewrites the remote address then and at no
/// other time); otherwise, and always outside proxy mode, the socket's address. A header value is
/// never read here. An IPv4 client of the dual-stack listener arrives as <c>::ffff:a.b.c.d</c> and
/// is given as <c>a.b.c.d</c>. Kestrel always knows the remote address, so this is not null in
/// production; null (the in-memory test server without an address) makes every such attempt one
/// shared source.
/// </para>
/// </summary>
public static class ClientAddress
{
    public static IPAddress? Of(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        IPAddress? address = context.Connection.RemoteIpAddress;
        return address is { IsIPv4MappedToIPv6: true } ? address.MapToIPv4() : address;
    }
}
