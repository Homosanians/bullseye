using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Bullseye.Diagnostics;

/// <summary>A thread's running totals, in nanoseconds; -1 for a figure this system does not give.</summary>
/// <param name="CpuNanoseconds">The time the thread has run on a CPU.</param>
/// <param name="RunQueueWaitNanoseconds">The time the thread was ready to run and waited for a CPU.</param>
public readonly record struct ThreadClockReading(long CpuNanoseconds, long RunQueueWaitNanoseconds);

/// <summary>The clocks of the one thread that opened it: read it on that thread only.</summary>
public interface IThreadClock : IDisposable
{
    ThreadClockReading Read();
}

/// <summary>
/// Linux's clocks of the calling thread: its CPU clock (<c>CLOCK_THREAD_CPUTIME_ID</c>) and the wait in <c>/proc/thread-self/schedstat</c>, a
/// file opened once and read again from its start, which the kernel writes afresh each time. A reading allocates nothing. Work that runs on
/// other threads (a model run with several intra-op threads) is not in it.
/// </summary>
public sealed class LinuxThreadClock : IThreadClock
{
    private const int ThreadCpuClock = 3;

    private readonly SafeFileHandle? _schedstat;
    private readonly byte[] _line = new byte[96];
    private readonly bool _cpu;

    private LinuxThreadClock(SafeFileHandle? schedstat, bool cpu)
    {
        _schedstat = schedstat;
        _cpu = cpu;
    }

    /// <summary>The calling thread's clocks; null where neither can be read (any system but Linux, a kernel without them).</summary>
    public static IThreadClock? TryOpen()
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        var clock = new LinuxThreadClock(OpenSchedstat(), ReadCpu() >= 0);
        ThreadClockReading first = clock.Read();
        if (first.CpuNanoseconds >= 0 || first.RunQueueWaitNanoseconds >= 0)
        {
            return clock;
        }

        clock.Dispose();
        return null;
    }

    public ThreadClockReading Read() => new(_cpu ? ReadCpu() : -1, ReadWait());

    public void Dispose() => _schedstat?.Dispose();

    /// <summary>
    /// The wait in a <c>schedstat</c> line (<c>on-cpu waited timeslices</c>); -1 for a line that is not one, and for all zeros: a kernel that
    /// does not keep these figures writes that, and a thread that is running has never run for no time.
    /// </summary>
    public static long ParseWait(ReadOnlySpan<byte> line)
    {
        if (!Number(ref line, out long onCpu) || !Number(ref line, out long waited))
        {
            return -1;
        }

        return onCpu == 0 && waited == 0 ? -1 : waited;
    }

    private static bool Number(ref ReadOnlySpan<byte> line, out long value)
    {
        value = 0;
        int digits = 0;
        while (digits < line.Length && line[digits] is >= (byte)'0' and <= (byte)'9')
        {
            value = (value * 10) + (line[digits] - (byte)'0');
            digits++;
        }

        if (digits == 0 || digits == line.Length)
        {
            return false;
        }

        line = line[(digits + 1)..];
        return true;
    }

    private static SafeFileHandle? OpenSchedstat()
    {
        try
        {
            return File.OpenHandle("/proc/thread-self/schedstat", FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private long ReadWait()
    {
        if (_schedstat is null)
        {
            return -1;
        }

        try
        {
            int read = RandomAccess.Read(_schedstat, _line, 0);
            return ParseWait(_line.AsSpan(0, read));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return -1;
        }
    }

    private static long ReadCpu()
    {
        try
        {
            return GetTime(ThreadCpuClock, out TimeSpec time) == 0 ? (time.Seconds * 1_000_000_000) + time.Nanoseconds : -1;
        }
        catch (Exception error) when (error is EntryPointNotFoundException or DllNotFoundException)
        {
            return -1;
        }
    }

    [DllImport("libc.so.6", EntryPoint = "clock_gettime")]
    private static extern int GetTime(int clock, out TimeSpec time);

    [StructLayout(LayoutKind.Sequential)]
    private struct TimeSpec
    {
        public long Seconds;
        public long Nanoseconds;
    }
}
