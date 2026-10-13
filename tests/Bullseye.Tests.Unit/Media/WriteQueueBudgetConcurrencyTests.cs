using System.Collections.Concurrent;
using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Media;

/// <summary>
/// The budget under any order of calls and under many threads. Every call on the budget is one
/// step under one lock, so what many threads can do to it is some order of whole calls: the first
/// test walks random orders against a model of the rule, the others race real threads.
/// </summary>
public class WriteQueueBudgetConcurrencyTests
{
    private static readonly WriteQueuePriority[] Priorities = [WriteQueuePriority.ProtectLowQuality, WriteQueuePriority.ProtectHighQuality, WriteQueuePriority.Equal];

    /// <summary>The rule, written a second time with whole numbers only.</summary>
    private static long Ceiling(long total, WriteQueuePriority priority, StreamRole role)
    {
        bool givesWay = (priority == WriteQueuePriority.ProtectLowQuality && role == StreamRole.Main)
            || (priority == WriteQueuePriority.ProtectHighQuality && role == StreamRole.Sub);
        return givesWay ? total - ((total + 3) / 4) : total;
    }

    [Fact]
    public void Any_order_of_reserving_releasing_and_reconfiguring_follows_the_rule()
    {
        for (int seed = 1; seed <= 300; seed++)
        {
            var random = new Random(seed);
            long total = random.Next(1, 200);
            WriteQueuePriority priority = Priorities[random.Next(3)];
            long used = 0;
            var held = new List<long>();
            var budget = new WriteQueueBudget(total, priority);

            for (int step = 0; step < 1_500; step++)
            {
                string where = $"seed {seed}, step {step}, total {total}, {priority}, used {used}";
                switch (random.Next(10))
                {
                    case < 5:
                        StreamRole role = random.Next(2) == 0 ? StreamRole.Main : StreamRole.Sub;
                        long bytes = random.Next(50) == 0 ? long.MaxValue - random.Next(3) : random.Next(1, 60);
                        bool fits = bytes <= Ceiling(total, priority, role) - used;
                        Assert.True(fits == budget.TryReserve(role, bytes), $"{where}: {role} asked for {bytes}");
                        if (fits)
                        {
                            used += bytes;
                            held.Add(bytes);
                        }

                        break;

                    case < 8 when held.Count > 0:
                        int which = random.Next(held.Count);
                        budget.Release(held[which]);
                        used -= held[which];
                        held.RemoveAt(which);
                        break;

                    case 8:
                        // More than is reserved: refused, and nothing changes.
                        long tooMuch = used + random.Next(1, 5);
                        Assert.Throws<InvalidOperationException>(() => budget.Release(tooMuch));
                        break;

                    case 9:
                        total = random.Next(1, 200);
                        priority = Priorities[random.Next(3)];
                        budget.Reconfigure(total, priority);
                        break;

                    default:
                        break;
                }

                Assert.True(used == budget.UsedBytes, $"{where}: the budget counts {budget.UsedBytes}");
                Assert.Equal((total, priority), (budget.TotalBytes, budget.Priority));
            }

            foreach (long bytes in held)
            {
                budget.Release(bytes);
            }

            Assert.Equal(0, budget.UsedBytes);
        }
    }

    [Theory]
    [InlineData(WriteQueuePriority.Equal, StreamRole.Main, StreamRole.Sub, 4)]
    [InlineData(WriteQueuePriority.ProtectLowQuality, StreamRole.Sub, StreamRole.Sub, 4)]
    [InlineData(WriteQueuePriority.ProtectLowQuality, StreamRole.Main, StreamRole.Sub, 4)]   // four sub threads: the quarter main may not have is always taken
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
            if (barrier.CurrentPhaseNumber % 2 == 0)
            {
                // Everyone is back at the start: the winners of the last round have released.
                if (budget.UsedBytes != 0)
                {
                    wrong.Enqueue($"round {barrier.CurrentPhaseNumber / 2} began with {budget.UsedBytes} bytes reserved");
                }

                Volatile.Write(ref wins, 0);
            }
            else if (Volatile.Read(ref wins) != winners || budget.UsedBytes != winners * 10)
            {
                wrong.Enqueue($"round {barrier.CurrentPhaseNumber / 2}: {Volatile.Read(ref wins)} won and {budget.UsedBytes} bytes are reserved");
            }
        });

        RunThreads(Threads, index =>
        {
            StreamRole role = index % 2 == 0 ? even : odd;
            for (int round = 0; round < Rounds; round++)
            {
                Meet(line);
                bool won = budget.TryReserve(role, 10);
                if (won)
                {
                    Interlocked.Increment(ref wins);
                }

                Meet(line);
                if (won)
                {
                    budget.Release(10);
                }
            }
        });

        Assert.Empty(wrong);
        Assert.Equal(0, budget.UsedBytes);
    }

    [Theory]
    [InlineData(WriteQueuePriority.Equal, true, true, 64_000)]
    [InlineData(WriteQueuePriority.ProtectLowQuality, true, true, 64_000)]
    [InlineData(WriteQueuePriority.ProtectHighQuality, true, true, 64_000)]
    [InlineData(WriteQueuePriority.ProtectLowQuality, true, false, 48_000)]    // only the class that gives way
    [InlineData(WriteQueuePriority.ProtectHighQuality, false, true, 48_000)]
    [InlineData(WriteQueuePriority.ProtectLowQuality, false, true, 64_000)]    // only the protected class
    public void Stress_many_threads_reserving_and_releasing_never_pass_the_budget_and_end_at_nothing(WriteQueuePriority priority, bool main, bool sub, long mostEver)
    {
        const long Total = 64_000;
        var budget = new WriteQueueBudget(Total, priority);

        StressResult result = Stress(budget, main, sub, reconfigure: null);

        Assert.Empty(result.Errors);
        Assert.InRange(result.HighestSeen, 1, mostEver);
        Assert.Equal(0, result.LowestSeen);
        Assert.True(result.Samples > 0);
        Assert.Equal(0, budget.UsedBytes);
        Assert.Equal(result.ReservedBytes, result.ReleasedBytes);
        Assert.Equal(result.Attempts, result.Successes + result.Refusals);
        Assert.Equal(result.Successes, result.Releases);
        Assert.True(result.Oversized > 0);
        Assert.Equal(0, result.OversizedTaken);
        Assert.True(result.Refusals > result.Oversized, "the budget was never full, so the test proved nothing");
        if (main)
        {
            Assert.True(result.MainSuccesses > 0);
        }

        if (sub)
        {
            Assert.True(result.SubSuccesses > 0);
        }

        // Nothing leaked and nothing was given back twice: all of it can be reserved once more, and no more.
        StreamRole last = priority == WriteQueuePriority.ProtectHighQuality ? (main ? StreamRole.Main : StreamRole.Sub) : (sub ? StreamRole.Sub : StreamRole.Main);
        Assert.True(budget.TryReserve(last, mostEver));
        Assert.False(budget.TryReserve(last, 1));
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

        StressResult result = Stress(budget, main: true, sub: true, turn => budget.Reconfigure(settings[turn % settings.Length].Total, settings[turn % settings.Length].Priority));

        Assert.Empty(result.Errors);

        // A budget made smaller leaves what is queued counted, so the most ever configured is the bound.
        Assert.InRange(result.HighestSeen, 1, Largest);
        Assert.Equal(0, result.LowestSeen);
        Assert.Equal(0, budget.UsedBytes);
        Assert.Equal(result.ReservedBytes, result.ReleasedBytes);
        Assert.Equal(result.Attempts, result.Successes + result.Refusals);
        Assert.Equal(result.Successes, result.Releases);
        Assert.Equal(0, result.OversizedTaken);
        Assert.True(result.MainSuccesses > 0);
        Assert.True(result.SubSuccesses > 0);

        budget.Reconfigure(Largest, WriteQueuePriority.Equal);
        Assert.True(budget.TryReserve(StreamRole.Main, Largest));
        Assert.False(budget.TryReserve(StreamRole.Sub, 1));
    }

    /// <summary>
    /// Twelve threads, each a stream that reserves frames of random sizes and gives back only what it
    /// reserved, in a random order, while one more thread watches the count the whole time. The work is
    /// bounded by a number of steps, not by the clock, so a slow machine takes longer and proves the same.
    /// </summary>
    private static StressResult Stress(WriteQueueBudget budget, bool main, bool sub, Action<int>? reconfigure)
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
            int turn = 0;
            while (!Volatile.Read(ref done))
            {
                long used = budget.UsedBytes;
                result.See(used);
                if (reconfigure is not null && turn % 64 == 0)
                {
                    reconfigure(turn / 64);
                }

                turn++;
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
                var held = new List<long>(MostHeld);
                var mine = new StressResult();
                Meet(start);

                for (int step = 0; step < Steps; step++)
                {
                    if (held.Count == MostHeld || (held.Count > 0 && random.Next(2) == 0))
                    {
                        int which = random.Next(held.Count);
                        budget.Release(held[which]);
                        mine.Releases++;
                        mine.ReleasedBytes += held[which];
                        held.RemoveAt(which);
                        continue;
                    }

                    bool oversized = random.Next(50) == 0;
                    long bytes = oversized ? Largest + random.Next(1, 1_000) : random.Next(1, 8_000);
                    mine.Attempts++;
                    mine.Oversized += oversized ? 1 : 0;
                    if (budget.TryReserve(role, bytes))
                    {
                        result.See(budget.UsedBytes);
                        mine.Successes++;
                        mine.MainSuccesses += role == StreamRole.Main ? 1 : 0;
                        mine.SubSuccesses += role == StreamRole.Sub ? 1 : 0;
                        mine.OversizedTaken += oversized ? 1 : 0;
                        mine.ReservedBytes += bytes;
                        held.Add(bytes);
                    }
                    else
                    {
                        mine.Refusals++;
                    }
                }

                foreach (long bytes in held)
                {
                    budget.Release(bytes);
                    mine.Releases++;
                    mine.ReleasedBytes += bytes;
                }

                result.Add(mine);
            }));
        }
        finally
        {
            Volatile.Write(ref done, true);
            watcher.Join();
        }

        result.See(budget.UsedBytes);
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

    /// <summary>What the threads of a stress run counted on their own side, and what the count was seen to be.</summary>
    private sealed class StressResult
    {
        private readonly Lock _gate = new();
        private long _highestSeen = long.MinValue;
        private long _lowestSeen = long.MaxValue;
        private long _samples;

        public List<string> Errors { get; } = [];

        public long Attempts { get; set; }

        public long Successes { get; set; }

        public long MainSuccesses { get; set; }

        public long SubSuccesses { get; set; }

        public long Refusals { get; set; }

        public long Oversized { get; set; }

        public long OversizedTaken { get; set; }

        public long Releases { get; set; }

        public long ReservedBytes { get; set; }

        public long ReleasedBytes { get; set; }

        public long HighestSeen => Interlocked.Read(ref _highestSeen);

        public long LowestSeen => Interlocked.Read(ref _lowestSeen);

        public long Samples => Interlocked.Read(ref _samples);

        /// <summary>Notes one reading of the count. Any thread.</summary>
        public void See(long used)
        {
            Interlocked.Increment(ref _samples);
            long seen;
            while (used > (seen = Interlocked.Read(ref _highestSeen)) && Interlocked.CompareExchange(ref _highestSeen, used, seen) != seen)
            {
            }

            while (used < (seen = Interlocked.Read(ref _lowestSeen)) && Interlocked.CompareExchange(ref _lowestSeen, used, seen) != seen)
            {
            }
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
                OversizedTaken += thread.OversizedTaken;
                Releases += thread.Releases;
                ReservedBytes += thread.ReservedBytes;
                ReleasedBytes += thread.ReleasedBytes;
            }
        }
    }
}
