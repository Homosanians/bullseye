using System.Diagnostics;
using System.Globalization;

namespace Bullseye.Diagnostics;

/// <summary>
/// The CPU use of this process and of the machine, as a share of the whole machine, worked out from two readings at least a
/// second apart (the stats overlay asks every two seconds, and a second reader gets the same figures). A reading costs one
/// read of the process's CPU time and, on Linux, of <c>/proc/stat</c>; nothing is done per frame (task 88).
/// </summary>
public sealed class CpuMeter
{
    private static readonly TimeSpan MinWindow = TimeSpan.FromSeconds(1);

    private readonly TimeProvider _time;
    private readonly Func<TimeSpan> _processTime;
    private readonly Func<(long Idle, long Total)?> _systemTimes;
    private readonly int _processors;
    private readonly Lock _gate = new();
    private DateTimeOffset? _at;
    private TimeSpan _processBefore;
    private (long Idle, long Total)? _systemBefore;
    private double? _process;
    private double? _system;

    /// <summary>A meter of this process and, where <c>/proc/stat</c> exists, of the machine.</summary>
    public CpuMeter(TimeProvider time)
        : this(time, static () => Process.GetCurrentProcess().TotalProcessorTime, ReadProcStat, Environment.ProcessorCount)
    {
    }

    /// <summary>A meter fed by the given readings; for tests.</summary>
    public CpuMeter(TimeProvider time, Func<TimeSpan> processTime, Func<(long Idle, long Total)?> systemTimes, int processors)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(processTime);
        ArgumentNullException.ThrowIfNull(systemTimes);
        _time = time;
        _processTime = processTime;
        _systemTimes = systemTimes;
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
                _systemBefore = _systemTimes();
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

            (long Idle, long Total)? systemNow = _systemTimes();
            _system = systemNow is { } current && _systemBefore is { } earlier && current.Total > earlier.Total
                ? Math.Clamp((1 - ((double)(current.Idle - earlier.Idle) / (current.Total - earlier.Total))) * 100, 0, 100)
                : null;
            _systemBefore = systemNow;
            _at = now;
            return (_process, _system);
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
