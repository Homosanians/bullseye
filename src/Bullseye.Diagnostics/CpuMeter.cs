using System.Globalization;

namespace Bullseye.Diagnostics;

/// <summary>The CPU time a container (its cgroup) has used, and how many CPUs it may use.</summary>
public readonly record struct ContainerCpu(long UsageMicroseconds, double Cpus);

/// <summary>
/// The CPU use of this process and of the box, as a share of the whole box, worked out from two readings at least a second
/// apart (the stats overlay asks every two seconds, and a second reader gets the same figures).
/// <para>
/// The box is the container the process runs in, where Linux gives it a cgroup v2 (<c>/sys/fs/cgroup/cpu.stat</c>): its
/// CPU time over the CPUs it may use. Inside an LXC or a container, <c>/proc/stat</c> shows the whole host, so it is read
/// only where there is no cgroup. A reading costs one read of the process's CPU time and a few small files; nothing is
/// done per frame (task 88).
/// </para>
/// </summary>
public sealed class CpuMeter
{
    private static readonly TimeSpan MinWindow = TimeSpan.FromSeconds(1);
    private const string CgroupDirectory = "/sys/fs/cgroup";

    private readonly TimeProvider _time;
    private readonly Func<TimeSpan> _processTime;
    private readonly Func<(long Idle, long Total)?> _systemTimes;
    private readonly Func<ContainerCpu?> _containerTimes;
    private readonly int _processors;
    private readonly Lock _gate = new();
    private DateTimeOffset? _at;
    private TimeSpan _processBefore;
    private (long Idle, long Total)? _systemBefore;
    private ContainerCpu? _containerBefore;
    private double? _process;
    private double? _system;

    /// <summary>A meter of this process and of the box: its container's cgroup where there is one, else <c>/proc/stat</c>.</summary>
    public CpuMeter(TimeProvider time)
        : this(time, static () => Environment.CpuUsage.TotalTime, ReadProcStat, ReadCgroup, Environment.ProcessorCount)
    {
    }

    /// <summary>A meter fed by the given readings, with no container; for tests.</summary>
    public CpuMeter(TimeProvider time, Func<TimeSpan> processTime, Func<(long Idle, long Total)?> systemTimes, int processors)
        : this(time, processTime, systemTimes, static () => null, processors)
    {
    }

    /// <summary>A meter fed by the given readings; for tests.</summary>
    public CpuMeter(TimeProvider time, Func<TimeSpan> processTime, Func<(long Idle, long Total)?> systemTimes, Func<ContainerCpu?> containerTimes, int processors)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(processTime);
        ArgumentNullException.ThrowIfNull(systemTimes);
        ArgumentNullException.ThrowIfNull(containerTimes);
        _time = time;
        _processTime = processTime;
        _systemTimes = systemTimes;
        _containerTimes = containerTimes;
        _processors = Math.Max(1, processors);
    }

    /// <summary>The process's and the machine's CPU use in percent (0 to 100); null where there are not two readings yet, or the machine's cannot be read.</summary>
    public (double? Process, double? System) Read()
    {
        DateTimeOffset now = _time.GetUtcNow();
        lock (_gate)
        {
            if (_at is not { } before)
            {
                _at = now;
                _processBefore = _processTime();
                _containerBefore = _containerTimes();
                _systemBefore = _containerBefore is null ? _systemTimes() : null;
                return (null, null);
            }

            TimeSpan window = now - before;
            if (window < MinWindow)
            {
                return (_process, _system);
            }

            TimeSpan processNow = _processTime();
            _process = Math.Clamp((processNow - _processBefore).TotalSeconds / window.TotalSeconds / _processors * 100, 0, 100);
            _processBefore = processNow;

            ContainerCpu? containerNow = _containerTimes();
            if (containerNow is { } container)
            {
                // The container's own CPU time; the host's /proc/stat would count every other guest on it.
                _system = _containerBefore is { } earlier && container.UsageMicroseconds >= earlier.UsageMicroseconds && container.Cpus > 0
                    ? Math.Clamp((container.UsageMicroseconds - earlier.UsageMicroseconds) / 1e6 / window.TotalSeconds / container.Cpus * 100, 0, 100)
                    : null;
                _systemBefore = null;
            }
            else
            {
                (long Idle, long Total)? systemNow = _systemTimes();
                _system = systemNow is { } current && _systemBefore is { } earlier && current.Total > earlier.Total
                    ? Math.Clamp((1 - ((double)(current.Idle - earlier.Idle) / (current.Total - earlier.Total))) * 100, 0, 100)
                    : null;
                _systemBefore = systemNow;
            }

            _containerBefore = containerNow;
            _at = now;
            return (_process, _system);
        }
    }

    /// <summary>The <c>usage_usec</c> line of a cgroup v2 <c>cpu.stat</c>: the CPU time the cgroup has used. Null when absent.</summary>
    public static long? ParseCgroupUsage(string? text)
    {
        if (text is null)
        {
            return null;
        }

        foreach (string line in text.Split('\n'))
        {
            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts is ["usage_usec", var value])
            {
                return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long usage) ? usage : null;
            }
        }

        return null;
    }

    /// <summary>The CPUs a cgroup v2 <c>cpu.max</c> allows (<c>quota period</c>); null for <c>max</c> (no limit) or a bad line.</summary>
    public static double? ParseCpuMax(string? text)
    {
        string[] parts = (text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts is [var quota, var period]
            && long.TryParse(quota, NumberStyles.None, CultureInfo.InvariantCulture, out long q)
            && long.TryParse(period, NumberStyles.None, CultureInfo.InvariantCulture, out long p)
            && q > 0 && p > 0
            ? (double)q / p
            : null;
    }

    /// <summary>How many CPUs a cpuset list names (<c>0-3,5</c> is five); null when it is empty or cannot be read.</summary>
    public static int? CountCpuset(string? text)
    {
        string list = (text ?? string.Empty).Trim();
        if (list.Length == 0)
        {
            return null;
        }

        int count = 0;
        foreach (string part in list.Split(','))
        {
            string[] ends = part.Split('-');
            if (ends.Length is < 1 or > 2
                || !int.TryParse(ends[0], NumberStyles.None, CultureInfo.InvariantCulture, out int first)
                || !int.TryParse(ends[^1], NumberStyles.None, CultureInfo.InvariantCulture, out int last)
                || last < first)
            {
                return null;
            }

            count += last - first + 1;
        }

        return count;
    }

    /// <summary>The CPUs a container may use: its quota, never more than its cpuset, else its cpuset, else the processors.</summary>
    public static double AllowedCpus(string? cpuMax, string? cpuset, int processors)
    {
        double? quota = ParseCpuMax(cpuMax);
        int? set = CountCpuset(cpuset);
        double cpus = quota is { } q ? (set is { } s ? Math.Min(q, s) : q) : set ?? processors;
        return Math.Max(cpus, 0.01);
    }

    private static ContainerCpu? ReadCgroup()
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        try
        {
            string stat = Path.Combine(CgroupDirectory, "cpu.stat");
            if (!File.Exists(stat) || ParseCgroupUsage(File.ReadAllText(stat)) is not { } usage)
            {
                return null;
            }

            string max = Path.Combine(CgroupDirectory, "cpu.max");
            string set = Path.Combine(CgroupDirectory, "cpuset.cpus.effective");
            return new ContainerCpu(
                usage,
                AllowedCpus(File.Exists(max) ? File.ReadAllText(max) : null, File.Exists(set) ? File.ReadAllText(set) : null, Environment.ProcessorCount));
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Reads the aggregate <c>cpu</c> line of <c>/proc/stat</c>: idle time (idle and iowait) and all time. Null when it cannot be read.</summary>
    public static (long Idle, long Total)? ParseProcStat(string? firstLine)
    {
        if (firstLine is null || !firstLine.StartsWith("cpu ", StringComparison.Ordinal))
        {
            return null;
        }

        string[] parts = firstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 5)
        {
            return null;
        }

        long total = 0;
        long idle = 0;

        // user nice system idle iowait irq softirq steal; guest time is already inside user.
        for (int i = 1; i < parts.Length && i <= 8; i++)
        {
            if (!long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out long value))
            {
                return null;
            }

            total += value;
            if (i is 4 or 5)
            {
                idle += value;
            }
        }

        return (idle, total);
    }

    private static (long Idle, long Total)? ReadProcStat()
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        try
        {
            using var reader = new StreamReader("/proc/stat");
            return ParseProcStat(reader.ReadLine());
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
