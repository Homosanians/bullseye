using System.Globalization;

namespace Bullseye.Diagnostics;

/// <summary>The running totals of the counted network interfaces (never loopback), summed, from <c>/proc/net/dev</c>.</summary>
public readonly record struct NetworkCounters(long ReceivedBytes, long ReceivedPackets, long SentBytes, long SentPackets, long Errors, long Drops);

/// <summary>What the network did a second, between two readings, and how many errors and drops came in that time.</summary>
public readonly record struct NetworkRates(double InBitsPerSecond, double OutBitsPerSecond, double PacketsPerSecond, long ErrorsAdded, long DropsAdded);

/// <summary>Network throughput, packets, errors and drops of the box from <c>/proc/net/dev</c>, and the link speed from <c>/sys</c>.</summary>
public static class NetworkReader
{
    /// <summary>Reads the host's counters over its physical interfaces only (those with a <c>/sys/class/net/NAME/device</c>), so bridges and veth pairs do not count traffic twice; null where there is no <c>/proc/net/dev</c>.</summary>
    public static NetworkCounters? Read() => Parse(HostFiles.Read("/proc/net/dev"), static name => Directory.Exists($"/sys/class/net/{name}/device"));

    /// <summary>Sums every interface <paramref name="include"/> accepts (every one when it is null), never <c>lo</c>; null where there is no text, no such interface or only malformed lines.</summary>
    public static NetworkCounters? Parse(string? procNetDev, Func<string, bool>? include = null)
    {
        bool any = false;
        long receivedBytes = 0, receivedPackets = 0, sentBytes = 0, sentPackets = 0, errors = 0, drops = 0;
        foreach (string line in (procNetDev ?? string.Empty).Split('\n'))
        {
            // iface: rx bytes packets errs drop fifo frame compressed multicast, tx bytes packets errs drop ...
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0 || line[..colon].Trim() is not { Length: > 0 } name || name == "lo" || include?.Invoke(name) == false)
            {
                continue;
            }

            string[] f = line[(colon + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (f.Length < 12
                || Number(f[0]) is not { } rxBytes || Number(f[1]) is not { } rxPackets
                || Number(f[2]) is not { } rxErrors || Number(f[3]) is not { } rxDrops
                || Number(f[8]) is not { } txBytes || Number(f[9]) is not { } txPackets
                || Number(f[10]) is not { } txErrors || Number(f[11]) is not { } txDrops)
            {
                continue;
            }

            any = true;
            receivedBytes += rxBytes;
            receivedPackets += rxPackets;
            sentBytes += txBytes;
            sentPackets += txPackets;
            errors += rxErrors + txErrors;
            drops += rxDrops + txDrops;
        }

        return any ? new NetworkCounters(receivedBytes, receivedPackets, sentBytes, sentPackets, errors, drops) : null;
    }

    /// <summary>The rates between two readings; null when time did not pass or a counter went down (an interface that went away).</summary>
    public static NetworkRates? Rate(NetworkCounters before, NetworkCounters after, TimeSpan elapsed)
    {
        if (elapsed <= TimeSpan.Zero
            || after.ReceivedBytes < before.ReceivedBytes
            || after.ReceivedPackets < before.ReceivedPackets
            || after.SentBytes < before.SentBytes
            || after.SentPackets < before.SentPackets
            || after.Errors < before.Errors
            || after.Drops < before.Drops)
        {
            return null;
        }

        double seconds = elapsed.TotalSeconds;
        return new NetworkRates(
            (after.ReceivedBytes - before.ReceivedBytes) * 8.0 / seconds,
            (after.SentBytes - before.SentBytes) * 8.0 / seconds,
            ((after.ReceivedPackets - before.ReceivedPackets) + (after.SentPackets - before.SentPackets)) / seconds,
            after.Errors - before.Errors,
            after.Drops - before.Drops);
    }

    /// <summary>The link speed in bits a second from a <c>/sys/class/net/*/speed</c> file (megabits there); null for <c>-1</c>, zero, a missing file or text.</summary>
    public static long? ParseLinkBitsPerSecond(string? sysSpeed) =>
        sysSpeed is not null && long.TryParse(sysSpeed.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long megabits) && megabits > 0
            ? megabits * 1_000_000
            : null;

    private static long? Number(string text) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long value) ? value : null;
}
