using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Bullseye.Control.Host.Adoption;

/// <summary>
/// An IPv4 network the wizard may scan for cameras: one the box reaches cameras on
/// (<see cref="CameraNetwork.MayReach"/>, judged at its first and last address), no larger than
/// <see cref="LargestPrefix"/> (65536 addresses). Written as <c>192.168.1.0/24</c>; an address
/// alone means the /24 it is in.
/// </summary>
public sealed record ScanRange(IPAddress Network, int Prefix)
{
    /// <summary>The widest network that may be scanned: a /16, 65536 addresses.</summary>
    public const int LargestPrefix = 16;

    /// <summary>The network offered when nothing else is said: a /24.</summary>
    public const int DefaultPrefix = 24;

    /// <summary>What a range must be, in words for the person who typed it.</summary>
    public const string Rule = "Give a private IPv4 network such as 192.168.1.0/24, at most a /16 (65536 addresses).";

    /// <summary>The number of addresses in the network.</summary>
    public long Size => 1L << (32 - Prefix);

    /// <summary>The addresses to ask: all but the network and broadcast addresses, except in a /31 or /32, where every address is a host.</summary>
    public IEnumerable<IPAddress> Hosts()
    {
        uint first = ToNumber(Network);
        uint count = (uint)Size;
        uint start = Prefix >= 31 ? 0u : 1u;
        uint end = Prefix >= 31 ? count : count - 1;
        for (uint offset = start; offset < end; offset++)
        {
            yield return FromNumber(first + offset);
        }
    }

    public override string ToString() => $"{Network}/{Prefix}";

    /// <summary>The range for <paramref name="text"/>, or null when it is not one the wizard scans.</summary>
    public static ScanRange? Parse(string? text)
    {
        string trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length is 0 or > 64)
        {
            return null;
        }

        string[] parts = trimmed.Split('/');
        if (parts.Length > 2 || !IPAddress.TryParse(parts[0], out IPAddress? address) || address.AddressFamily != AddressFamily.InterNetwork || parts[0].Count(letter => letter == '.') != 3)
        {
            return null;
        }

        int prefix = DefaultPrefix;
        if (parts.Length == 2 && (!int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out prefix) || prefix is < LargestPrefix or > 32))
        {
            return null;
        }

        var range = Of(address, prefix);
        IPAddress last = FromNumber(ToNumber(range.Network) + (uint)(range.Size - 1));
        return CameraNetwork.MayReach(range.Network) && CameraNetwork.MayReach(last) ? range : null;
    }

    /// <summary>The network of <paramref name="prefix"/> bits that holds <paramref name="address"/>.</summary>
    public static ScanRange Of(IPAddress address, int prefix)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentOutOfRangeException.ThrowIfLessThan(prefix, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(prefix, 32);
        uint mask = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
        return new ScanRange(FromNumber(ToNumber(address) & mask), prefix);
    }

    /// <summary>
    /// The /24 networks the box could scan: those of <paramref name="certificateAddresses"/> (in a
    /// container, the host's LAN address, which the container cannot see) first, then those of the
    /// box's own private IPv4 addresses. Only networks <see cref="Parse"/> accepts.
    /// </summary>
    public static IReadOnlyList<ScanRange> Suggestions(IEnumerable<IPAddress> certificateAddresses, IEnumerable<IPAddress> ownAddresses)
    {
        ArgumentNullException.ThrowIfNull(certificateAddresses);
        ArgumentNullException.ThrowIfNull(ownAddresses);
        return [.. certificateAddresses.Concat(ownAddresses)
            .Select(address => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address)
            .Where(address => address.AddressFamily == AddressFamily.InterNetwork)
            .Select(address => Parse(Of(address, DefaultPrefix).ToString()))
            .OfType<ScanRange>()
            .Distinct()];
    }

    /// <summary>The box's own IPv4 addresses on interfaces that are up, loopback left out.</summary>
    public static IEnumerable<IPAddress> OwnAddresses()
    {
        try
        {
            return [.. NetworkInterface.GetAllNetworkInterfaces()
                .Where(nic => nic.OperationalStatus == OperationalStatus.Up && nic.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(nic => nic.GetIPProperties().UnicastAddresses)
                .Select(address => address.Address)
                .Where(address => address.AddressFamily == AddressFamily.InterNetwork)];
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    private static readonly string[] VirtualPrefixes = ["docker", "veth", "br-", "virbr", "cni", "flannel", "tailscale", "zt"];

    /// <summary>True for the name of an interface that Docker, a VM host, a cluster network or a VPN made.</summary>
    public static bool IsVirtualInterface(string? name) =>
        name is not null && VirtualPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>The box's own IPv4 interfaces that are up, loopback and virtual ones left out, each with its real prefix length, the one with the default gateway first.</summary>
    public static IEnumerable<OwnInterface> OwnInterfaces()
    {
        try
        {
            // Docker, VM, overlay and VPN interfaces are not the cameras' LAN. The interface with the
            // default gateway comes first; .NET does not give a route metric, so the system's own order
            // of the interfaces breaks a tie, which is the same on every call.
            return [.. NetworkInterface.GetAllNetworkInterfaces()
                .Select((nic, order) => (Nic: nic, Order: order))
                .Where(item => item.Nic.OperationalStatus == OperationalStatus.Up
                    && item.Nic.NetworkInterfaceType != NetworkInterfaceType.Loopback
                    && !IsVirtualInterface(item.Nic.Name))
                .SelectMany(item =>
                {
                    IPInterfaceProperties properties = item.Nic.GetIPProperties();
                    bool gateway = properties.GatewayAddresses.Any(route => route.Address.AddressFamily == AddressFamily.InterNetwork && !route.Address.Equals(IPAddress.Any));
                    return properties.UnicastAddresses
                        .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork)
                        .Select(address => new OwnInterface(address.Address, address.PrefixLength, item.Nic.Name, gateway, item.Order));
                })
                .OrderByDescending(own => own.HasGateway)
                .ThenBy(own => own.Order)];
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    private static uint ToNumber(IPAddress address) => BinaryPrimitives.ReadUInt32BigEndian(address.GetAddressBytes());

    private static IPAddress FromNumber(uint number)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, number);
        return new IPAddress(bytes);
    }
}
