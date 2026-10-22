using System.Net;

namespace Bullseye.Control.Host.Adoption;

/// <summary>An IPv4 interface of the box, with the length of the network prefix it really has.</summary>
public sealed record OwnInterface(IPAddress Address, int PrefixLength, string? Name = null, bool HasGateway = false, int Order = 0);

/// <summary>
/// Several ranges written as comma-separated CIDRs, which the network scan and the setting
/// <c>discovery.network_scan_range</c> take. Each range is one <see cref="ScanRange.Parse"/> accepts (a
/// private network, at most a /16), and all of them together cover at most <see cref="MaxAddresses"/>.
/// </summary>
public static class ScanRanges
{
    /// <summary>The most ranges in one list.</summary>
    public const int MaxRanges = 16;

    /// <summary>The most addresses a list covers in all: a /16.</summary>
    public const long MaxAddresses = 1L << (32 - ScanRange.LargestPrefix);

    /// <summary>The most characters a list is written in.</summary>
    public const int MaxLength = 256;

    /// <summary>What a list must be, in words for the person who typed it.</summary>
    public const string Rule = "Give a private IPv4 network such as 192.168.1.0/24, or several separated by commas. Each is at most a /16 (65536 addresses), and together they cover at most 65536.";

    /// <summary>
    /// The ranges of <paramref name="text"/>, in order and each once; null when it is empty, when any
    /// entry is not a range <see cref="ScanRange.Parse"/> accepts, or when the list has more than
    /// <see cref="MaxRanges"/> entries or covers more than <see cref="MaxAddresses"/> addresses.
    /// </summary>
    public static IReadOnlyList<ScanRange>? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxLength)
        {
            return null;
        }

        var ranges = new List<ScanRange>();
        foreach (string part in text.Split(','))
        {
            if (ScanRange.Parse(part) is not { } range)
            {
                return null;
            }

            if (!ranges.Contains(range))
            {
                ranges.Add(range);
            }
        }

        // A range inside another is already scanned with it: networks never partly overlap, so only containment happens.
        List<ScanRange> separate = [.. ranges.Where(range => !ranges.Any(other => other != range && other.Prefix <= range.Prefix && ScanRange.Of(range.Network, other.Prefix) == other))];
        return separate.Count <= MaxRanges && separate.Sum(range => range.Size) <= MaxAddresses ? separate : null;
    }
}
