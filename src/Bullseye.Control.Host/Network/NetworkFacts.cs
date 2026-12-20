using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Network;

/// <summary>One network interface as the box sees it. <paramref name="Mac"/> is <c>aa:bb:cc:dd:ee:ff</c>, null for loopback.</summary>
public sealed record NetworkInterfaceModel(string Name, bool Up, string? Mac, IReadOnlyList<string> Addresses);

/// <summary>The body of <c>GET network</c>. Holds no secret: the public address has no login (the setting refuses one).</summary>
public sealed record NetworkFactsModel(
    string Hostname,
    bool InContainer,
    IReadOnlyList<NetworkInterfaceModel> Interfaces,
    IReadOnlyList<string> Gateways,
    IReadOnlyList<string> DnsServers,
    int? HttpsPort,
    int? HttpPort,
    bool PlainHttp,
    bool ProxyMode,
    string BasePath,
    IReadOnlyList<string> TrustedProxies,
    IReadOnlyList<string> Hostnames,
    IReadOnlyList<string> CertificateAddresses,
    string? PublicUrl,
    string Certificate,
    CertificateModel? LocalCa);

/// <summary>Where the HTTPS certificate comes from, as <see cref="NetworkFactsModel.Certificate"/> says it.</summary>
public static class CertificateSources
{
    /// <summary>Issued by the server's local CA, which phones install (<see cref="NetworkFactsModel.LocalCa"/>).</summary>
    public const string Local = "local";

    /// <summary>The user's own, from <c>BULLSEYE_TLS_CERT</c>.</summary>
    public const string Own = "own";

    /// <summary>Behind a reverse proxy, whose certificate browsers see.</summary>
    public const string Proxy = "proxy";
}

/// <summary>
/// The network as the container sees it: read through <c>System.Net.NetworkInformation</c>
/// and <c>Environment</c>, and from the options the box started with. Nothing here is written.
/// </summary>
public static class NetworkFacts
{
    /// <param name="serving">The certificate served, for its local CA; null when there is none (behind a proxy, or not listening).</param>
    public static NetworkFactsModel Read(ControlOptions options, SettingsStore settings, ServingCertificate? serving = null) =>
        Read(options, settings, NetworkInterface.GetAllNetworkInterfaces, File.Exists, serving);

    /// <summary>The same with the machine's interfaces and files supplied, for a test.</summary>
    internal static NetworkFactsModel Read(ControlOptions options, SettingsStore settings, Func<IEnumerable<NetworkInterface>> interfaces, Func<string, bool> exists, ServingCertificate? serving = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(interfaces);
        ArgumentNullException.ThrowIfNull(exists);

        List<NetworkInterfaceModel> found = [];
        HashSet<string> gateways = [];
        HashSet<string> dns = [];
        foreach (NetworkInterface adapter in Safe(interfaces))
        {
            try
            {
                bool up = adapter.OperationalStatus == OperationalStatus.Up;
                IPInterfaceProperties properties = adapter.GetIPProperties();
                found.Add(new NetworkInterfaceModel(
                    adapter.Name,
                    up,
                    MacOf(adapter),
                    [.. properties.UnicastAddresses.Select(unicast => unicast.Address.ToString())]));
                if (up && adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                {
                    foreach (GatewayIPAddressInformation gateway in properties.GatewayAddresses)
                    {
                        AddUsable(gateways, gateway.Address);
                    }

                    foreach (IPAddress server in properties.DnsAddresses)
                    {
                        AddUsable(dns, server);
                    }
                }
            }
            catch (Exception error) when (error is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException)
            {
                // An interface that cannot be read is left out; the page shows the others.
            }
        }

        EffectiveSettings effective = settings.ResolveGlobal().Settings;
        return new NetworkFactsModel(
            Environment.MachineName,
            exists("/.dockerenv") || exists("/run/.containerenv"),
            found,
            [.. gateways],
            [.. dns],
            options.ProxyMode ? null : options.HttpsPort,
            options.HttpPort,
            options.PlainHttp,
            options.ProxyMode,
            options.BasePath,
            [.. options.TrustedProxies],
            [.. options.Hostnames],
            [.. options.CertificateAddresses.Select(address => address.ToString())],
            effective.PublicUrl is null ? null : SettingsCodec.PublicUrlText(effective.PublicUrl),
            options.ProxyMode ? CertificateSources.Proxy : options.TlsCertificateFile is not null ? CertificateSources.Own : CertificateSources.Local,
            serving?.Authority is { } authority ? Describe(authority) : null);
    }

    /// <summary>The CA as the page shows it: the SHA-256 fingerprint a phone shows too, its name and its dates.</summary>
    private static CertificateModel Describe(X509Certificate2 authority) => new(
        authority.GetCertHashString(HashAlgorithmName.SHA256),
        authority.Subject,
        new DateTimeOffset(authority.NotBefore.ToUniversalTime(), TimeSpan.Zero),
        new DateTimeOffset(authority.NotAfter.ToUniversalTime(), TimeSpan.Zero));

    private static List<NetworkInterface> Safe(Func<IEnumerable<NetworkInterface>> interfaces)
    {
        try
        {
            return [.. interfaces()];
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    /// <summary>"No gateway" is the unspecified address; it is not listed.</summary>
    private static void AddUsable(HashSet<string> into, IPAddress address)
    {
        if (!IPAddress.Any.Equals(address) && !IPAddress.IPv6Any.Equals(address) && address.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
        {
            into.Add(address.ToString());
        }
    }

    private static string? MacOf(NetworkInterface adapter)
    {
        if (adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
        {
            return null;
        }

        byte[] bytes = adapter.GetPhysicalAddress().GetAddressBytes();
        return bytes.Length == 0 || bytes.All(b => b == 0) ? null : string.Join(':', bytes.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
    }
}
