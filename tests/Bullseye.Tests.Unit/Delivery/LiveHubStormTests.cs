using System.Diagnostics;
using System.Runtime.InteropServices;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Delivery;

/// <summary>Tests that measure time run by themselves, not beside the rest of the assembly.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class MeasuredAlone
{
    public const string Name = "Measured alone";
}

/// <summary>
/// Viewers that join and leave without pause, from several threads, while frames are published:
/// what the receive thread pays for it, and what the viewers get. Run on all processors and with
/// every thread kept on one, where a thread that holds the hub's lock is often not running at
/// all, which is the worst case for anyone who waits for it.
/// </summary>
[Collection(MeasuredAlone.Name)]
public class LiveHubStormTests
{
    private const int TestTimeout = 120_000;

    [Theory(Timeout = TestTimeout)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task While_viewers_join_and_leave_without_pause_no_frame_waits_and_every_viewers_frames_are_in_order(bool onOneProcessor)
    {
        // Bounded in steps, not in time: so many frames, and the storm lasts as long as they do.
        int frames = onOneProcessor ? 100 : 20_000;
        int stormerCount = onOneProcessor ? 3 : 6;
        var hub = new LiveHub(1024 * 1024);
        hub.BeginSession(VideoCodec.H264);
        hub.Publish(Key(0));
        using LiveSubscription steady = hub.Subscribe()!;
        long[] took = new long[frames];
        int joined = 0;
        bool done = false;
        var failures = new List<Exception>();

        var publisher = new Thread(() =>
        {
            if (onOneProcessor)
            {
                OneProcessor.PinThisThread();
            }

            AccessUnit delta = Delta(0);
            for (int i = 1; i <= frames; i++)
            {
                // The storm gets its turn between frames, as it would between a camera's. A pause of
                // microseconds is still thousands of times a camera's frame rate.
                Thread.SpinWait(200);
                Thread.Yield();
                AccessUnit unit = i % 25 == 0 ? Key(i * F) : delta with { Time = At(i * F) };
                long before = Stopwatch.GetTimestamp();
                hub.Publish(unit);
                took[i - 1] = Stopwatch.GetTimestamp() - before;
            }

            Volatile.Write(ref done, true);
        });
        Thread[] stormers =
        [
            .. Enumerable.Range(0, stormerCount).Select(_ => new Thread(() =>
            {
                if (onOneProcessor)
                {
                    OneProcessor.PinThisThread();
                }

                try
                {
                    while (!Volatile.Read(ref done))
                    {
                        using LiveSubscription? subscription = hub.Subscribe();
                        if (subscription is null)
                        {
                            continue;
                        }

                        Interlocked.Increment(ref joined);
                        Assert.True(subscription.Backlog[0].IsKeyframe);
                        AssertInOrder([.. subscription.Backlog, .. Drain(subscription)]);
                    }
                }
#pragma warning disable CA1031 // Carried to the test's thread, which fails with it.
                catch (Exception error)
#pragma warning restore CA1031
                {
                    lock (failures)
                    {
                        failures.Add(error);
                    }
                }
            })),
        ];

        foreach (Thread thread in stormers)
        {
            thread.Start();
        }

        publisher.Start();
        await Task.Run(() =>
        {
            publisher.Join();
            foreach (Thread thread in stormers)
            {
                thread.Join();
            }
        });

        Assert.Empty(failures);
        Assert.True(joined >= stormerCount, $"{joined} joins.");
        Assert.Equal(0, hub.Faults);

        // The viewer that stayed has the frames once and in order from the first, whoever handed
        // each one on: all of them, unless a thread was kept from running while it held the lock
        // for so long that the hub broke live view off, which then ended this viewer in order too.
        List<AccessUnit> stayed = Drain(steady);
        AssertInOrder(stayed);
        Assert.Equal(At(F), stayed[0].Time);
        if (hub.PendingOverflows == 0)
        {
            Assert.Equal(LiveEnd.None, steady.End);
            Assert.Equal(frames, stayed.Count);
        }
        else
        {
            Assert.Equal(LiveEnd.Restarted, steady.End);
        }

        // No frame waited. A publish is microseconds of work; one that waits for a lock whose
        // holder is not running takes that thread's turn at the processor, milliseconds at least.
        // The bound is on a percentile and not on the slowest: the system may take the processor
        // from the publishing thread itself at any moment, and that is not the hub's doing.
        // Measured on one processor: 0.007 ms here, and 300 ms with a hub that waits for its lock.
        Array.Sort(took);
        double Milliseconds(double share) => took[(int)(frames * share)] * 1000.0 / Stopwatch.Frequency;
        string measured = $"median {Milliseconds(0.5):F4} ms, p90 {Milliseconds(0.9):F4} ms, p99 {Milliseconds(0.99):F4} ms, max {took[^1] * 1000.0 / Stopwatch.Frequency:F4} ms over {frames} frames, {joined} joins, {hub.PendingOverflows} overflows";
        Assert.True(Milliseconds(0.9) < 1, measured);
    }

    [Fact(Timeout = TestTimeout)]
    public async Task When_the_shared_budget_is_spent_during_the_storm_no_frame_waits_and_it_is_all_given_back()
    {
        const int Frames = 20_000;
        const int StormerCount = 6;
        int frame = Delta(0).Data.Length;

        // Small enough that the viewer which never reads spends it within a second of frames, and the refusal path runs.
        var budget = new LiveMemoryBudget(30L * frame);
        var hub = new LiveHub(1024 * 1024, budget: budget);
        var other = new LiveHub(1024 * 1024, budget: budget);
        hub.BeginSession(VideoCodec.H264);
        hub.Publish(Key(0));
        other.BeginSession(VideoCodec.H264);
        other.Publish(Key(0));
        LiveSubscription stalled = hub.Subscribe()!;
        LiveSubscription stalledElsewhere = other.Subscribe()!;
        for (int i = 1; i <= 20; i++)
        {
            other.Publish(Delta(i * F));
        }

        long[] took = new long[Frames];
        int joined = 0;
        bool done = false;
        var failures = new List<Exception>();
        var publisher = new Thread(() =>
        {
            AccessUnit delta = Delta(0);
            for (int i = 1; i <= Frames; i++)
            {
                Thread.SpinWait(200);
                Thread.Yield();
                AccessUnit unit = i % 25 == 0 ? Key(i * F) : delta with { Time = At(i * F) };
                long before = Stopwatch.GetTimestamp();
                hub.Publish(unit);
                took[i - 1] = Stopwatch.GetTimestamp() - before;
            }

            Volatile.Write(ref done, true);
        });
        Thread[] stormers =
        [
            .. Enumerable.Range(0, StormerCount).Select(_ => new Thread(() =>
            {
                try
                {
                    while (!Volatile.Read(ref done))
                    {
                        using LiveSubscription? subscription = hub.Subscribe();
                        if (subscription is null)
                        {
                            continue;
                        }

                        Interlocked.Increment(ref joined);
                        AssertInOrder([.. subscription.Backlog, .. Drain(subscription)]);
                    }
                }
#pragma warning disable CA1031 // Carried to the test's thread, which fails with it.
                catch (Exception error)
#pragma warning restore CA1031
                {
                    lock (failures)
                    {
                        failures.Add(error);
                    }
                }
            })),
        ];

        foreach (Thread thread in stormers)
        {
            thread.Start();
        }

        publisher.Start();
        await Task.Run(() =>
        {
            publisher.Join();
            foreach (Thread thread in stormers)
            {
                thread.Join();
            }
        });

        Assert.Empty(failures);
        Assert.Equal(0, hub.Faults);
        Assert.True(budget.Refusals > 0, "the refusal path never ran");
        Assert.Equal(LiveEnd.TooSlow, stalled.End);
        Assert.True(budget.UsedBytes <= budget.TotalBytes, $"{budget.UsedBytes} of {budget.TotalBytes} bytes charged");
        stalled.Dispose();
        stalledElsewhere.Dispose();
        Assert.Equal(0, budget.UsedBytes);

        Array.Sort(took);
        double Milliseconds(double share) => took[(int)(Frames * share)] * 1000.0 / Stopwatch.Frequency;
        string measured = $"median {Milliseconds(0.5):F4} ms, p90 {Milliseconds(0.9):F4} ms, p99 {Milliseconds(0.99):F4} ms over {Frames} frames, {joined} joins, {budget.Refusals} refusals, {budget.ViewersEnded} ended";
        Assert.True(Milliseconds(0.9) < 1, measured);
    }

    private static List<AccessUnit> Drain(LiveSubscription subscription)
    {
        var read = new List<AccessUnit>();
        while (subscription.Frames.TryRead(out AccessUnit? unit))
        {
            subscription.Taken(unit);
            read.Add(unit);
        }

        return read;
    }

    private static void AssertInOrder(List<AccessUnit> units)
    {
        for (int i = 1; i < units.Count; i++)
        {
            Assert.Equal(F, units[i].Time.Ticks - units[i - 1].Time.Ticks);
        }
    }

    /// <summary>Keeps the calling thread on the first processor, where the system lets a thread say so.</summary>
    private static class OneProcessor
    {
        public static void PinThisThread()
        {
            Thread.BeginThreadAffinity();
            if (OperatingSystem.IsWindows())
            {
                _ = SetThreadAffinityMask(GetCurrentThread(), 1);
            }
            else if (OperatingSystem.IsLinux())
            {
                ulong mask = 1;
                _ = sched_setaffinity(0, sizeof(ulong), ref mask);
            }
        }

        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern nint GetCurrentThread();

        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern nuint SetThreadAffinityMask(nint thread, nuint mask);

        [DllImport("libc")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        private static extern int sched_setaffinity(int pid, nuint size, ref ulong mask);
    }
}
