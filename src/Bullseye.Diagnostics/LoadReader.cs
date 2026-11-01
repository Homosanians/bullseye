using System.Globalization;

namespace Bullseye.Diagnostics;

/// <summary>The one-minute load average and the processor's name; either is null where the host does not give it.</summary>
public readonly record struct LoadReading(double? Load1, string? Processor);

/// <summary>Load average, processor name and I/O wait of the host, from <c>/proc</c>.</summary>
public static class LoadReader
{
    /// <summary>Reads the load average and the processor name; all-null where there are no such files.</summary>
    public static LoadReading Read() => new(ParseLoad1(HostFiles.Read("/proc/loadavg")), ParseProcessor(HostFiles.Read("/proc/cpuinfo")));

    /// <summary>The aggregate <c>cpu</c> line of <c>/proc/stat</c> as read now; null where it cannot be read.</summary>
    public static long[]? ReadCpuLine() => ParseCpuLine(HostFiles.Read("/proc/stat"));

    /// <summary>The first figure of <c>/proc/loadavg</c>; null when it is absent or not a number.</summary>
    public static double? ParseLoad1(string? procLoadavg)
    {
        string[] parts = (procLoadavg ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length > 0 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double load) && double.IsFinite(load) && load >= 0
            ? load
            : null;
    }

    /// <summary>The first <c>model name</c> of <c>/proc/cpuinfo</c>; null when there is none (some ARM kernels give no name).</summary>
    public static string? ParseProcessor(string? procCpuinfo)
    {
        foreach (string line in (procCpuinfo ?? string.Empty).Split('\n'))
        {
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0 && line[..colon].Trim() == "model name")
            {
                string name = line[(colon + 1)..].Trim();
                return name.Length > 0 ? name : null;
            }
        }

        return null;
    }

    /// <summary>The figures of the aggregate <c>cpu</c> line (user, nice, system, idle, iowait, ...); null when there is none or it is malformed.</summary>
    public static long[]? ParseCpuLine(string? procStatFirstLine)
    {
        foreach (string line in (procStatFirstLine ?? string.Empty).Split('\n'))
        {
            if (!line.StartsWith("cpu ", StringComparison.Ordinal))
            {
                continue;
            }

            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length < 6)
            {
                return null;
            }

            var figures = new long[parts.Length - 1];
            for (int i = 1; i < parts.Length; i++)
            {
                if (!long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out figures[i - 1]))
                {
                    return null;
                }
            }

            return figures;
        }

        return null;
    }

    /// <summary>The share of the time between two <c>cpu</c> lines spent waiting for I/O, in percent; null when there are not two good readings.</summary>
    public static double? ParseIoWaitShare((long[] Before, long[] After)? cpuLines)
    {
        if (cpuLines is not { } lines || lines.Before.Length < 5 || lines.After.Length < 5)
        {
            return null;
        }

        // user nice system idle iowait irq softirq steal; guest time is already inside user.
        long total = Sum(lines.After) - Sum(lines.Before);
        long ioWait = lines.After[4] - lines.Before[4];
        return total > 0 && ioWait >= 0 ? Math.Clamp((double)ioWait / total * 100, 0, 100) : null;
    }

    private static long Sum(long[] figures) => figures.Take(8).Sum();
}
