using System.Collections.Concurrent;
using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Media;

/// <summary>
/// The budget under any order of calls and under many threads. Every call on the budget is one
/// step under one lock, so what many threads can do to it is some order of whole calls: the first
/// test walks random orders against a model of the rule, the others race real threads.
/// <para>
/// No test here depends on threads really running at once: each thread alone asks for more than the
/// budget holds, so every "it was full" below is reached on one processor too.
/// </para>
/// </summary>
public class WriteQueueBudgetConcurrencyTests
{
    private static readonly WriteQueuePriority[] Priorities = [WriteQueuePriority.ProtectLowQuality, WriteQueuePriority.ProtectHighQuality, WriteQueuePriority.Equal];

    private static bool GivesWay(WriteQueuePriority priority, StreamRole role) =>
        (priority == WriteQueuePriority.ProtectLowQuality && role == StreamRole.Main)
        || (priority == WriteQueuePriority.ProtectHighQuality && role == StreamRole.Sub);

    /// <summary>The most a class may hold itself: the rule, written a second time with whole numbers only.</summary>
    private static long Share(long total, WriteQueuePriority priority, StreamRole role) =>
        GivesWay(priority, role) ? total - ((total + 3) / 4) : total;

    [Fact]
    public void Any_order_of_reserving_releasing_and_reconfiguring_follows_the_rule()
    {
        for (int seed = 1; seed <= 300; seed++)
        {
            var random = new Random(seed);
            long total = random.Next(1, 200);
            WriteQueuePriority priority = Priorities[random.Next(3)];
            long usedMain = 0;
            long usedSub = 0;
            long doubleReleases = 0;
            var held = new List<WriteQueueReservation>();
            var released = new List<WriteQueueReservation>();
            var budget = new WriteQueueBudget(total, priority);

            for (int step = 0; step < 1_500; step++)
            {
                string where = $"seed {seed}, step {step}, total {total}, {priority}, main {usedMain}, sub {usedSub}";
                switch (random.Next(10))
                {
                    case < 5:
                        StreamRole role = random.Next(2) == 0 ? StreamRole.Main : StreamRole.Sub;
                        long bytes = random.Next(50) == 0 ? long.MaxValue - random.Next(3) : random.Next(1, 60);
                        long own = role == StreamRole.Main ? usedMain : usedSub;
                        long share = Share(total, priority, role);
                        WriteQueueRefusal expected =
                            bytes > share ? WriteQueueRefusal.NeverFits
                            : bytes > total - usedMain - usedSub ? WriteQueueRefusal.BudgetFull
                            : bytes > share - own ? WriteQueueRefusal.ClassAtItsShare
                            : WriteQueueRefusal.None;

                        bool taken = budget.TryReserve(role, bytes, out WriteQueueReservation? reservation, out WriteQueueRefusal refusal);

                        Assert.True(expected == refusal, $"{where}: {role} asked for {bytes}, expected {expected} and got {refusal}");
                        Assert.Equal(expected == WriteQueueRefusal.None, taken);
                        Assert.Equal(taken, reservation is not null);
                        if (reservation is not null)
                        {
                            Assert.Equal((role, bytes, false), (reservation.Role, reservation.Bytes, reservation.IsReleased));
                            usedMain += role == StreamRole.Main ? bytes : 0;
                            usedSub += role == StreamRole.Sub ? bytes : 0;
                            held.Add(reservation);
                        }

                        break;

                    case < 8 when held.Count > 0:
                        int which = random.Next(held.Count);
                        WriteQueueReservation given = held[which];
                        given.Release();
                        usedMain -= given.Role == StreamRole.Main ? given.Bytes : 0;
                        usedSub -= given.Role == StreamRole.Sub ? given.Bytes : 0;
                        held.RemoveAt(which);
                        released.Add(given);
                        break;

                    case 8 when released.Count > 0:
                        // A second release: nothing changes but the count of them.
                        released[random.Next(released.Count)].Release();
                        doubleReleases++;
                        break;

                    case 9:
                        total = random.Next(1, 200);
                        priority = Priorities[random.Next(3)];
                        budget.Reconfigure(total, priority);
                        break;

                    default:
                        break;
                }

                var model = new WriteQueueUsage(total, usedMain + usedSub, usedMain, usedSub, priority, doubleReleases);
                Assert.True(model == budget.Snapshot(), $"{where}: expected {model} and the budget says {budget.Snapshot()}");
            }

            foreach (WriteQueueReservation reservation in held)
            {
                reservation.Release();
            }

            Assert.Equal(new WriteQueueUsage(total, 0, 0, 0, priority, doubleReleases), budget.Snapshot());
        }
    }

    [Theory]
    [InlineData(WriteQueuePriority.Equal, StreamRole.Main, StreamRole.Sub, 4)]
    [InlineData(WriteQueuePriority.ProtectLowQuality, StreamRole.Sub, StreamRole.Sub, 4)]
    [InlineData(WriteQueuePriority.ProtectLowQuality, StreamRole.Main, StreamRole.Sub, 4)]   // main gets three at most, and a sub thread always has the rest
    [InlineData(WriteQueuePriority.ProtectLowQuality, StreamRole.Main, StreamRole.Main, 3)]
    [InlineData(WriteQueuePriority.ProtectHighQuality, StreamRole.Sub, StreamRole.Sub, 3)]
    public void When_threads_race_for_the_last_room_exactly_as_many_win_as_fit(WriteQueuePriority priority, StreamRole even, StreamRole odd, int winners)
    {
        // Room for four frames of ten bytes; a class that gives way may have three of them.
        const int Threads = 8;
        const int Rounds = 200;
        var budget = new WriteQueueBudget(40, priority);
        var wrong = new ConcurrentQueue<string>();
        int wins = 0;
        using var line = new Barrier(Threads, barrier =>
        {
            WriteQueueUsage usage = budget.Snapshot();
            long givingWay = GivesWay(priority, StreamRole.Main) ? usage.MainBytes : GivesWay(priority, StreamRole.Sub) ? usage.SubBytes : 0;
            if (barrier.CurrentPhaseNumber % 2 == 0)
            {
                // Everyone is back at the start: the winners of the last round have released.
                if (usage.UsedBytes != 0)
                {
                    wrong.Enqueue($"round {barrier.CurrentPhaseNumber / 2} began with {usage}");
                }

                Volatile.Write(ref wins, 0);
            }
            else if (Volatile.Read(ref wins) != winners || usage.UsedBytes != winners * 10 || givingWay > 30)
            {
                wrong.Enqueue($"round {barrier.CurrentPhaseNumber / 2}: {Volatile.Read(ref wins)} won and the budget says {usage}");
            }
        });

        RunThreads(Threads, index =>
        {
            StreamRole role = index % 2 == 0 ? even : odd;
            for (int round = 0; round < Rounds; round++)
            {
                Meet(line);
                if (budget.TryReserve(role, 10, out WriteQueueReservation? won))
                {
                    Interlocked.Increment(ref wins);
                }

                Meet(line);
                won?.Release();
            }
        });

        Assert.Empty(wrong);
        Assert.Equal(new WriteQueueUsage(40, 0, 0, 0, priority, 0), budget.Snapshot());
    }

    [Fact]
    public void When_threads_race_to_release_one_reservation_it_is_given_back_once()
    {
        const int Threads = 8;
        const int Rounds = 200;
        var budget = new WriteQueueBudget(100, WriteQueuePriority.ProtectLowQuality);
        var wrong = new ConcurrentQueue<string>();
        WriteQueueReservation? contested = null;
        WriteQueueReservation? other = null;
        using var line = new Barrier(Threads, barrier =>
        {
            int round = (int)(barrier.CurrentPhaseNumber / 2);
            if (barrier.CurrentPhaseNumber % 2 == 0)
            {
                // Before the race: one frame every thread will release, one nobody touches.
                if (!budget.TryReserve(StreamRole.Main, 30, out contested) || !budget.TryReserve(StreamRole.Sub, 20, out other))
                {
                    wrong.Enqueue($"round {round}: there was no room, the budget says {budget.Snapshot()}");
                }

                return;
            }

            var expected = new WriteQueueUsage(100, 20, 0, 20, WriteQueuePriority.ProtectLowQuality, (round + 1) * (Threads - 1));
            if (budget.Snapshot() != expected)
            {
                wrong.Enqueue($"round {round}: expected {expected} and the budget says {budget.Snapshot()}");
            }

            other?.Release();
        });

        RunThreads(Threads, _ =>
        {
            for (int round = 0; round < Rounds; round++)
            {
                Meet(line);
                Volatile.Read(ref contested)?.Release();
                Meet(line);
            }
        });

        Assert.Empty(wrong);
        Assert.Equal(new WriteQueueUsage(100, 0, 0, 0, WriteQueuePriority.ProtectLowQuality, Rounds * (Threads - 1)), budget.Snapshot());
    }

    [Theory]
    [InlineData(WriteQueuePriority.Equal, true, true)]
    [InlineData(WriteQueuePriority.ProtectLowQuality, true, true)]
    [InlineData(WriteQueuePriority.ProtectHighQuality, true, true)]
    [InlineData(WriteQueuePriority.ProtectLowQuality, true, false)]    // only the class that gives way
    [InlineData(WriteQueuePriority.ProtectHighQuality, false, true)]
    [InlineData(WriteQueuePriority.ProtectLowQuality, false, true)]    // only the protected class
    public void Stress_many_threads_reserving_and_releasing_never_pass_the_budget_and_end_at_nothing(WriteQueuePriority priority, bool main, bool sub)
    {
        const long Total = 64_000;
        long mainMost = main ? Share(Total, priority, StreamRole.Main) : 0;
        long subMost = sub ? Share(Total, priority, StreamRole.Sub) : 0;
        long usedMost = Math.Min(Total, mainMost + subMost);
        var budget = new WriteQueueBudget(Total, priority);

        StressResult result = Stress(budget, main, sub, reconfigure: null);

        Assert.Empty(result.Errors);
        Assert.Equal(0, result.Inconsistent);
        Assert.InRange(result.HighestUsed, 1, usedMost);
        Assert.InRange(result.HighestMain, main ? 1 : 0, mainMost);
        Assert.InRange(result.HighestSub, sub ? 1 : 0, subMost);
        Assert.Equal(0, result.Lowest);
        Assert.Equal(new WriteQueueUsage(Total, 0, 0, 0, priority, result.SecondReleases), budget.Snapshot());
        Assert.Equal(result.ReservedBytes, result.ReleasedBytes);
        Assert.Equal(result.Attempts, result.Successes + result.Refusals);
        Assert.Equal(result.Successes, result.Releases);
        Assert.True(result.SecondReleases > 0);
        Assert.True(result.Oversized > 0);
        Assert.Equal(result.Oversized, result.RefusedAsNeverFitting);
        Assert.True(result.Refusals > result.Oversized, "the budget was never full, so the test proved nothing");
        Assert.Equal(main, result.MainSuccesses > 0);
        Assert.Equal(sub, result.SubSuccesses > 0);

        // Nothing leaked and nothing was given back twice: each class can have its whole share once more, and no more.
        StreamRole last = sub && !GivesWay(priority, StreamRole.Sub) ? StreamRole.Sub : main ? StreamRole.Main : StreamRole.Sub;
        long all = Share(Total, priority, last);
        Assert.True(budget.TryReserve(last, all, out WriteQueueReservation? everything));
        Assert.False(budget.TryReserve(last, 1, out _));
        everything.Release();
        Assert.Equal(0, budget.UsedBytes);
    }

    [Fact]
    public void Stress_with_the_setting_changing_under_the_threads_the_count_stays_true()
    {
        const long Largest = 64_000;
        var budget = new WriteQueueBudget(Largest, WriteQueuePriority.ProtectLowQuality);
        (long Total, WriteQueuePriority Priority)[] settings =
        [
            (16_000, WriteQueuePriority.Equal),
            (Largest, WriteQueuePriority.ProtectHighQuality),
            (1, WriteQueuePriority.ProtectLowQuality),
            (32_000, WriteQueuePriority.ProtectLowQuality),
            (Largest, WriteQueuePriority.Equal),
        ];
        int changes = 0;

        StressResult result = Stress(budget, main: true, sub: true, () =>
        {
            (long total, WriteQueuePriority priority) = settings[Interlocked.Increment(ref changes) % settings.Length];
            budget.Reconfigure(total, priority);
        });

        Assert.Empty(result.Errors);
        Assert.Equal(0, result.Inconsistent);
        Assert.True(changes > 1_000);

        // A budget made smaller leaves what is queued counted, so the most ever configured is the bound.
        Assert.InRange(result.HighestUsed, 1, Largest);
        Assert.Equal(0, result.Lowest);
        WriteQueueUsage atTheEnd = budget.Snapshot();
        Assert.Equal((0L, 0L, 0L, result.SecondReleases), (atTheEnd.UsedBytes, atTheEnd.MainBytes, atTheEnd.SubBytes, atTheEnd.DoubleReleases));
        Assert.Equal(result.ReservedBytes, result.ReleasedBytes);
        Assert.Equal(result.Attempts, result.Successes + result.Refusals);
        Assert.Equal(result.Successes, result.Releases);
        Assert.True(result.Refusals > result.Oversized, "the budget was never full, so the test proved nothing");
        Assert.True(result.MainSuccesses > 0);
        Assert.True(result.SubSuccesses > 0);

        budget.Reconfigure(Largest, WriteQueuePriority.Equal);
        Assert.True(budget.TryReserve(StreamRole.Main, Largest, out _));
        Assert.False(budget.TryReserve(StreamRole.Sub, 1, out _));
    }

    /// <summary>
    /// Twelve threads, each a stream that reserves frames of random sizes and gives back only what it
    /// reserved, in a random order, now and then a second time, while one more thread watches the count
    /// the whole time. One thread may hold eight frames of up to 16 000 bytes, twice the budget, so each
    /// fills the budget on its own. The work is bounded by a number of steps, not by the clock, so a slow
    /// machine takes longer and proves the same.
    /// </summary>
    private static StressResult Stress(WriteQueueBudget budget, bool main, bool sub, Action? reconfigure)
    {
        const int Threads = 12;
        const int Steps = 40_000;
        const int MostHeld = 8;
        const long Largest = 64_000;
        var result = new StressResult();
        using var start = new Barrier(Threads);
        bool done = false;

        var watcher = new Thread(() =>
        {
            while (!Volatile.Read(ref done))
            {
                result.See(budget.Snapshot());
                Thread.Yield();
            }
        });
        watcher.Start();

        try
        {
            result.Errors.AddRange(RunThreads(Threads, index =>
            {
                StreamRole role = (main, sub) switch
                {
                    (true, true) => index % 2 == 0 ? StreamRole.Main : StreamRole.Sub,
                    (true, false) => StreamRole.Main,
                    _ => StreamRole.Sub,
                };
                var random = new Random(9_000 + index);
                var held = new List<WriteQueueReservation>(MostHeld);
                WriteQueueReservation? lastReleased = null;
                var mine = new StressResult();
                Meet(start);

                for (int step = 0; step < Steps; step++)
                {
                    if (reconfigure is not null && step % 97 == index)
                    {
                        reconfigure();
                    }

                    if (lastReleased is not null && random.Next(20) == 0)
                    {
                        lastReleased.Release();
                        mine.SecondReleases++;
                        continue;
                    }

                    if (held.Count == MostHeld || (held.Count > 0 && random.Next(2) == 0))
                    {
                        int which = random.Next(held.Count);
                        lastReleased = held[which];
                        lastReleased.Release();
                        mine.Releases++;
                        mine.ReleasedBytes += lastReleased.Bytes;
                        held.RemoveAt(which);
                        continue;
                    }

                    bool oversized = random.Next(50) == 0;
                    long bytes = oversized ? Largest + random.Next(1, 1_000) : random.Next(1, 16_000);
                    mine.Attempts++;
                    mine.Oversized += oversized ? 1 : 0;
                    if (budget.TryReserve(role, bytes, out WriteQueueReservation? reservation, out WriteQueueRefusal refusal))
                    {
                        result.See(budget.Snapshot());
                        mine.Successes++;
                        mine.MainSuccesses += role == StreamRole.Main ? 1 : 0;
                        mine.SubSuccesses += role == StreamRole.Sub ? 1 : 0;
                        mine.ReservedBytes += bytes;
                        held.Add(reservation);
                    }
                    else
                    {
                        mine.Refusals++;
                        mine.RefusedAsNeverFitting += oversized && refusal == WriteQueueRefusal.NeverFits ? 1 : 0;
                    }
                }

                foreach (WriteQueueReservation reservation in held)
                {
                    reservation.Release();
                    mine.Releases++;
                    mine.ReleasedBytes += reservation.Bytes;
                }

                result.Add(mine);
            }));
        }
        finally
        {
            Volatile.Write(ref done, true);
            watcher.Join();
        }

        result.See(budget.Snapshot());
        return result;
    }

    /// <summary>Waits for the other threads at the barrier, and gives up when one of them is gone: a failed test, never a hung one.</summary>
    private static void Meet(Barrier barrier)
    {
        if (!barrier.SignalAndWait(TimeSpan.FromSeconds(30)))
        {
            throw new TimeoutException("The other threads never came to the barrier.");
        }
    }

    /// <summary>Runs the work on that many threads of its own and returns what they threw.</summary>
    private static List<string> RunThreads(int count, Action<int> work)
    {
        var errors = new ConcurrentQueue<string>();
        var threads = new Thread[count];
        for (int i = 0; i < count; i++)
        {
            int index = i;
            threads[i] = new Thread(() =>
            {
                try
                {
                    work(index);
                }
#pragma warning disable CA1031 // Whatever a thread throws must fail the test, not end the test process.
                catch (Exception error)
#pragma warning restore CA1031
                {
                    errors.Enqueue($"thread {index}: {error}");
                }
            });
            threads[i].Start();
        }

        foreach (Thread thread in threads)
        {
            thread.Join();
        }

        return [.. errors];
    }

    /// <summary>What the threads of a stress run counted on their own side, and what the budget was seen to say.</summary>
    private sealed class StressResult
    {
        private readonly Lock _gate = new();
        private long _highestUsed;
        private long _highestMain;
        private long _highestSub;
        private long _lowest;
        private long _inconsistent;

        public List<string> Errors { get; } = [];

        public long Attempts { get; set; }

        public long Successes { get; set; }

        public long MainSuccesses { get; set; }

        public long SubSuccesses { get; set; }

        public long Refusals { get; set; }

        public long Oversized { get; set; }

        public long RefusedAsNeverFitting { get; set; }

        public long Releases { get; set; }

        public long SecondReleases { get; set; }

        public long ReservedBytes { get; set; }

        public long ReleasedBytes { get; set; }

        public long HighestUsed => Interlocked.Read(ref _highestUsed);

        public long HighestMain => Interlocked.Read(ref _highestMain);

        public long HighestSub => Interlocked.Read(ref _highestSub);

        /// <summary>The lowest count of any kind seen: below zero if the budget ever gave back more than it had.</summary>
        public long Lowest => Interlocked.Read(ref _lowest);

        /// <summary>Snapshots whose parts did not add up.</summary>
        public long Inconsistent => Interlocked.Read(ref _inconsistent);

        /// <summary>Notes one snapshot of the budget. Any thread.</summary>
        public void See(WriteQueueUsage usage)
        {
            if (usage.UsedBytes != usage.MainBytes + usage.SubBytes)
            {
                Interlocked.Increment(ref _inconsistent);
            }

            Raise(ref _highestUsed, usage.UsedBytes);
            Raise(ref _highestMain, usage.MainBytes);
            Raise(ref _highestSub, usage.SubBytes);
            Raise(ref _lowest, Math.Min(usage.UsedBytes, Math.Min(usage.MainBytes, usage.SubBytes)), lower: true);
        }

        /// <summary>Adds what one thread counted. Any thread.</summary>
        public void Add(StressResult thread)
        {
            lock (_gate)
            {
                Attempts += thread.Attempts;
                Successes += thread.Successes;
                MainSuccesses += thread.MainSuccesses;
                SubSuccesses += thread.SubSuccesses;
                Refusals += thread.Refusals;
                Oversized += thread.Oversized;
                RefusedAsNeverFitting += thread.RefusedAsNeverFitting;
                Releases += thread.Releases;
                SecondReleases += thread.SecondReleases;
                ReservedBytes += thread.ReservedBytes;
                ReleasedBytes += thread.ReleasedBytes;
            }
        }

        private static void Raise(ref long extreme, long value, bool lower = false)
        {
            long seen;
            while ((lower ? value < (seen = Interlocked.Read(ref extreme)) : value > (seen = Interlocked.Read(ref extreme)))
                && Interlocked.CompareExchange(ref extreme, value, seen) != seen)
            {
            }
        }
    }
}
