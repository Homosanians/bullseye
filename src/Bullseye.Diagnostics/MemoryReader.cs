using System.Globalization;

namespace Bullseye.Diagnostics;

/// <summary>Memory and swap in bytes; any figure the host does not give is null.</summary>
public readonly record struct MemoryReading(long? UsedBytes, long? CacheBytes, long? TotalBytes, long? SwapUsedBytes, long? SwapTotalBytes);

/// <summary>
/// Memory of the box, from the container's cgroup v2 files where it has them and from <c>/proc/meminfo</c> otherwise.
/// Used memory leaves out the file cache, which the kernel gives back when asked.
/// </summary>
public static class MemoryReader
{
    private const string CgroupDirectory = "/sys/fs/cgroup";

    /// <summary>Works out the reading from the text of the files; a missing, empty or malformed one is null.</summary>
    public static MemoryReading Parse(string? cgroupCurrent, string? cgroupMax, string? cgroupStat, string? cgroupSwapCurrent, string? cgroupSwapMax, string? procMeminfo)
    {
        long? memTotal = MeminfoBytes(procMeminfo, "MemTotal");
        long? limit = ParseNumber(cgroupMax);
        long? total = MinOf(limit, memTotal);

        long? used;
        long? cache;
        if (ParseNumber(cgroupCurrent) is { } current)
        {
            cache = StatBytes(cgroupStat, "file");
            used = Math.Max(current - (cache ?? 0), 0);
        }
        else
        {
            used = memTotal is { } t && MeminfoBytes(procMeminfo, "MemAvailable") is { } available ? Math.Max(t - available, 0) : null;
            cache = MeminfoBytes(procMeminfo, "Cached");
        }

        long? swapTotal = MinOf(ParseNumber(cgroupSwapMax), MeminfoBytes(procMeminfo, "SwapTotal"));
        long? swapUsed = ParseNumber(cgroupSwapCurrent)
            ?? (MeminfoBytes(procMeminfo, "SwapTotal") is { } st && MeminfoBytes(procMeminfo, "SwapFree") is { } free ? Math.Max(st - free, 0) : null);

        return new MemoryReading(used, cache, total, swapUsed, swapTotal);
    }

    /// <summary>Reads the host's files; all-null where there are none (a Windows dev box).</summary>
    public static MemoryReading Read() => Parse(
        HostFiles.Read($"{CgroupDirectory}/memory.current"),
        HostFiles.Read($"{CgroupDirectory}/memory.max"),
        HostFiles.Read($"{CgroupDirectory}/memory.stat"),
        HostFiles.Read($"{CgroupDirectory}/memory.swap.current"),
        HostFiles.Read($"{CgroupDirectory}/memory.swap.max"),
        HostFiles.Read("/proc/meminfo"));

    private static long? MinOf(long? a, long? b) => (a, b) switch
    {
        ({ } x, { } y) => Math.Min(x, y),
        ({ } x, null) => x,
        (null, var y) => y,
    };

    private static long? ParseNumber(string? text) =>
        text is not null && long.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long value) ? value : null;

    private static long? StatBytes(string? stat, string key)
    {
        foreach (string line in (stat ?? string.Empty).Split('\n'))
        {
            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts is [var name, var value] && name == key)
            {
                return ParseNumber(value);
            }
        }

        return null;
    }

    private static long? MeminfoBytes(string? meminfo, string key)
    {
        foreach (string line in (meminfo ?? string.Empty).Split('\n'))
        {
            if (!line.StartsWith(key + ":", StringComparison.Ordinal))
            {
                continue;
            }

            string[] parts = line[(key.Length + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return parts is [var value, "kB"] && ParseNumber(value) is { } kilobytes ? kilobytes * 1024 : null;
        }

        return null;
    }
}
