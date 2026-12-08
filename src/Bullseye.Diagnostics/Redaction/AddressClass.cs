using System.Net;

namespace Bullseye.Diagnostics.Redaction;

/// <summary>The class an address token keeps.</summary>
public static class AddressClass
{
    /// <summary><c>lan-ip</c>, <c>public-ip</c>, <c>ip6-link</c> or <c>ip6-public</c>; null for loopback and unspecified, kept as is.</summary>
    public static string? Prefix(IPAddress address) => throw new NotImplementedException();
}
