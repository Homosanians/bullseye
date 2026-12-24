using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Bullseye.Ai.Host.Tier2;

/// <summary>
/// Puts the calling thread below the detector, for good. The AI host runs at nice 10 as a whole, the detector's thread with it; a tier-2
/// thread goes to nice 19 on Linux and to the lowest priority elsewhere. .NET's <see cref="Thread.Priority"/> does nothing on Linux, and a
/// Linux thread cannot come back up without a capability, so only a thread of its own is ever lowered, never a pool thread.
/// Threads it starts afterwards inherit it on Linux, so it queues to the thread pool only through <see cref="PoolHandover"/>.
/// Measured for the CPU runtime, whose work runs on the calling thread; an accelerator's own driver threads are not known to follow it.
/// </summary>
public static class BackgroundPriority
{
    /// <summary>The nice value of a tier-2 thread on Linux: the lowest there is, and still never starved outright.</summary>
    public const int LinuxNice = 19;

    private const int PrioProcess = 0;

    /// <summary>Lowers the calling thread; false when the system refused or has no such call.</summary>
    public static bool LowerCurrentThread()
    {
        PoolHandover.LeaveToOthers();
        Thread.CurrentThread.Priority = ThreadPriority.Lowest;
        if (!OperatingSystem.IsLinux())
        {
            return true;
        }

        try
        {
            return SetPriority(PrioProcess, GetThreadId(), LinuxNice) == 0;
        }
        catch (Exception error) when (error is EntryPointNotFoundException or DllNotFoundException)
        {
            return false;
        }
    }

    /// <summary>The calling thread's nice value on Linux; null elsewhere.</summary>
    public static int? NiceOfCurrentThread() => OperatingSystem.IsLinux() ? GetPriority(PrioProcess, GetThreadId()) : null;

    [DllImport("libc.so.6", EntryPoint = "gettid")]
    private static extern int GetThreadId();

    [DllImport("libc.so.6", EntryPoint = "setpriority")]
    private static extern int SetPriority(int which, int who, int priority);

    [DllImport("libc.so.6", EntryPoint = "getpriority")]
    private static extern int GetPriority(int which, int who);
}

/// <summary>
/// One tier-2 job's own thread, below the detector (<see cref="BackgroundPriority"/>): the job's decoding, models and pictures run on it,
/// one piece at a time, while its reads wait on the thread pool. It ends with the job; one stuck in a native call takes only itself.
/// </summary>
public sealed class Tier2JobThread : IDisposable
{
    private readonly BlockingCollection<Action> _work = [];
    private readonly Action? _notLowered;

    /// <param name="notLowered">Told, on the thread, when the system refused to lower it.</param>
    public Tier2JobThread(Action? notLowered = null)
    {
        _notLowered = notLowered;
        var thread = new Thread(Run) { IsBackground = true, Name = "tier2-job" };
        thread.Start();
    }

    /// <summary>Runs the piece on the job's thread; its exception comes back here.</summary>
    public Task RunAsync(Action piece, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(piece);
        cancellation.ThrowIfCancellationRequested();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _work.Add(
            () =>
        {
            try
            {
                piece();
                PoolHandover.Run(() => done.TrySetResult());
            }
            catch (OperationCanceledException)
            {
                PoolHandover.Run(() => done.TrySetCanceled(cancellation.IsCancellationRequested ? cancellation : new CancellationToken(true)));
            }
#pragma warning disable CA1031 // Whatever the piece threw is the job's, handed back to it.
            catch (Exception error)
#pragma warning restore CA1031
            {
                PoolHandover.Run(() => done.TrySetException(error));
            }
        },
            CancellationToken.None);
        return done.Task;
    }

    public void Dispose() => _work.CompleteAdding();

    private void Run()
    {
        if (!BackgroundPriority.LowerCurrentThread())
        {
            _notLowered?.Invoke();
        }

        foreach (Action piece in _work.GetConsumingEnumerable())
        {
            piece();
        }

        _work.Dispose();
    }
}

/// <summary>
/// How much tier-2 work the AI host takes now (only the detector is real time; describing runs whenever compute is
/// free). The detector is <see cref="DetectorBusy"/> for <see cref="QuietAfter"/> after it last replaced a frame it had no time for (a busy
/// skip). While it is, one job at a time; otherwise a job more for every whole core the box has idle, up to <see cref="MaxJobs"/> and what
/// the family allows, all on the one copy of its models.
/// </summary>
public sealed class Tier2Capacity(Func<long> shedFrames, Func<double?> busyPercent, int processors, TimeProvider time)
{
    /// <summary>How long after the detector's last busy skip it still counts as busy.</summary>
    public static readonly TimeSpan QuietAfter = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(1);

    private readonly Lock _gate = new();
    private long? _shed;
    private DateTimeOffset _looked = DateTimeOffset.MinValue;
    private DateTimeOffset _lastSkip = DateTimeOffset.MinValue;

    /// <summary>The most jobs at once on this box: half its cores, at most 3, each holding decoded frames of its own.</summary>
    public int MaxJobs { get; } = Math.Clamp(processors / 2, 1, 3);

    /// <summary>Whether the detector skipped a frame for want of time just now.</summary>
    public bool DetectorBusy
    {
        get
        {
            DateTimeOffset now = time.GetUtcNow();
            lock (_gate)
            {
                if (now - _looked >= LookEvery)
                {
                    _looked = now;
                    long shed = shedFrames();
                    if (_shed is { } before && shed > before)
                    {
                        _lastSkip = now;
                    }

                    _shed = shed;
                }

                return now - _lastSkip < QuietAfter;
            }
        }
    }

    /// <summary>How many jobs of a family may run now, with <paramref name="running"/> of them running; at least one.</summary>
    public int ParallelJobs(int familyLimit, int running)
    {
        int limit = Math.Min(familyLimit, MaxJobs);
        if (limit <= 1 || DetectorBusy || busyPercent() is not { } busy)
        {
            return 1;
        }

        int idleCores = (int)Math.Floor((100 - busy) / 100 * processors);
        return Math.Clamp(running + idleCores, 1, limit);
    }
}
