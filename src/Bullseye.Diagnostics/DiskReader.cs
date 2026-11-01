using System.Globalization;

namespace Bullseye.Diagnostics;

/// <summary>A disk's running totals from <c>/proc/diskstats</c>: operations, 512-byte sectors and time spent busy.</summary>
public readonly record struct DiskCounters(long ReadOps, long ReadSectors, long WriteOps, long WriteSectors, long IoMilliseconds);

/// <summary>What a disk did a second, between two readings.</summary>
public readonly record struct DiskRates(double ReadBytesPerSecond, double WriteBytesPerSecond, double OpsPerSecond, double BusyPercent);

/// <summary>The disk under the recordings path: which device it is (<c>/proc/self/mountinfo</c>) and what it did (<c>/proc/diskstats</c>).</summary>
public static class DiskReader
{
    private const int SectorBytes = 512;

    /// <summary>
    /// The <c>major:minor</c> of the device that holds a path: the longest mount point that prefixes it. Null where there is
    /// no mountinfo, no such mount, or the mount is virtual (an overlay or tmpfs has major 0).
    /// </summary>
    public static string? DeviceFor(string path, string? mountinfo)
    {
        if (!path.StartsWith('/'))
        {
            return null;
        }

        string? best = null;
        int bestLength = -1;
        foreach (string line in (mountinfo ?? string.Empty).Split('\n'))
        {
            // id parent major:minor root mountpoint options ... - fstype source options
            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length < 5 || !parts[2].Contains(':', StringComparison.Ordinal))
            {
                continue;
            }

            string mount = Unescape(parts[4]);
            bool covers = mount == "/" || path == mount || path.StartsWith(mount + "/", StringComparison.Ordinal);
            if (covers && mount.Length >= bestLength)
            {
                best = parts[2];
                bestLength = mount.Length;
            }
        }

        return best is not null && best.Split(':')[0] != "0" ? best : null;
    }

    /// <summary>The counters of the device <c>major:minor</c> in <c>/proc/diskstats</c>; null when it is not listed or its line is malformed.</summary>
    public static DiskCounters? Parse(string? diskstats, string device)
    {
        foreach (string line in (diskstats ?? string.Empty).Split('\n'))
        {
            // major minor name reads merged sectors ms writes merged sectors ms in-flight io-ms weighted-ms
            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length < 13 || $"{parts[0]}:{parts[1]}" != device)
            {
                continue;
            }

            return Number(parts[3]) is { } readOps
                && Number(parts[5]) is { } readSectors
                && Number(parts[7]) is { } writeOps
                && Number(parts[9]) is { } writeSectors
                && Number(parts[12]) is { } io
                ? new DiskCounters(readOps, readSectors, writeOps, writeSectors, io)
                : null;
        }

        return null;
    }

    /// <summary>The rates between two readings; null when time did not pass or a counter went down (a device that came back).</summary>
    public static DiskRates? Rate(DiskCounters before, DiskCounters after, TimeSpan elapsed)
    {
        if (elapsed <= TimeSpan.Zero
            || after.ReadOps < before.ReadOps
            || after.ReadSectors < before.ReadSectors
            || after.WriteOps < before.WriteOps
            || after.WriteSectors < before.WriteSectors
            || after.IoMilliseconds < before.IoMilliseconds)
        {
            return null;
        }

        double seconds = elapsed.TotalSeconds;
        return new DiskRates(
            (after.ReadSectors - before.ReadSectors) * (double)SectorBytes / seconds,
            (after.WriteSectors - before.WriteSectors) * (double)SectorBytes / seconds,
            ((after.ReadOps - before.ReadOps) + (after.WriteOps - before.WriteOps)) / seconds,
            Math.Min((after.IoMilliseconds - before.IoMilliseconds) / elapsed.TotalMilliseconds * 100, 100));
    }

    private static long? Number(string text) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long value) ? value : null;

    // mountinfo writes a space, tab, newline or backslash in a path as a three-digit octal escape.
    private static string Unescape(string path) => path
        .Replace("\\040", " ", StringComparison.Ordinal)
        .Replace("\\011", "\t", StringComparison.Ordinal)
        .Replace("\\012", "\n", StringComparison.Ordinal)
        .Replace("\\134", "\\", StringComparison.Ordinal);
}
