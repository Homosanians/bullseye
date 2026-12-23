using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;

namespace Bullseye.Ai.Host;

/// <summary>
/// The way from a lowered thread to the thread pool. A pool with no free thread starts one from whichever thread queues work to it, and on
/// Linux a thread inherits the nice value of the one that started it and cannot come back up: a lowered thread that queued work itself could
/// leave the live cameras a pool below their detector. So whatever a lowered thread does that may queue to the pool (completing a task someone
/// waits for, starting an asynchronous read, cancelling) goes through here and runs on one thread of normal priority.
/// </summary>
/// <remarks>Only short work: every lowered thread shares the one thread. On a thread that is not lowered the work runs in place.</remarks>
public static class PoolHandover
{
    [ThreadStatic]
    private static bool _lowered;

    /// <summary>Marks the calling thread as about to be lowered. Called while it still has its normal priority, which the handover's thread inherits.</summary>
    internal static void LeaveToOthers()
    {
        Handover.Start();
        _lowered = true;
    }

    /// <summary>Runs <paramref name="work"/> where it may queue to the pool, and returns once it has; what it threw comes back here.</summary>
    public static void Run(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        Run(() =>
        {
            work();
            return true;
        });
    }

    /// <inheritdoc cref="Run(Action)"/>
    public static T Run<T>(Func<T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return _lowered ? Handover.Run(work) : work();
    }

    // Its own class, so its thread starts with the first lowered thread and not before.
    private static class Handover
    {
        private static readonly BlockingCollection<Action> Work = [];

        // Unsafe: it serves every job, and must not carry the first one's log scopes and activity.
        static Handover() => new Thread(Serve) { IsBackground = true, Name = "pool-handover" }.UnsafeStart();

        public static void Start()
        {
            // The static constructor has started the thread.
        }

        public static T Run<T>(Func<T> work)
        {
            T result = default!;
            ExceptionDispatchInfo? failure = null;
            using var done = new ManualResetEventSlim();
            Work.Add(() =>
            {
                try
                {
                    result = work();
                }
#pragma warning disable CA1031 // Whatever the work threw is its caller's, handed back to it.
                catch (Exception error)
#pragma warning restore CA1031
                {
                    failure = ExceptionDispatchInfo.Capture(error);
                }

                done.Set();
            });
            done.Wait();
            failure?.Throw();
            return result;
        }

        private static void Serve()
        {
            foreach (Action work in Work.GetConsumingEnumerable())
            {
                work();
            }
        }
    }
}
