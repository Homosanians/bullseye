using System.Diagnostics.Metrics;
using Bullseye.Media.Domain;
using Bullseye.Media.Recording;
using Bullseye.Media.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.Recording;

/// <summary>What the reporter delivers is always a subsequence, in order, of what was reported, whatever the receiver does meanwhile.</summary>
public class SegmentReporterTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
    private static readonly DateTimeOffset T0 = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);

    private static SegmentId Id(int n) => new("gate", StreamRole.Main, T0.AddSeconds(n * 100));

    private static SegmentGrowth Growth(long size, long ordinal) => new(size, size * 10, size, size, ordinal);

    /// <summary>A receiver that takes one permit before it records each call, so that a test decides how many calls get through.</summary>
    private sealed class ScriptedSink : IDisposable
    {
        private readonly SemaphoreSlim _permits = new(0);
        private int _entered;

        public List<string> Delivered { get; } = [];

        public List<(int Segment, long Size, long Ordinal)> Growths { get; } = [];

        public SegmentEvents Events => new()
        {
            Opened = (id, _) => Pass($"opened {Number(id)}"),
            Grown = (id, growth) =>
            {
                Pass($"grown {Number(id)} {growth.SizeBytes}");
                lock (Growths)
                {
                    Growths.Add((Number(id), growth.SizeBytes, growth.FragmentOrdinal));
                }
            },
            Closed = (id, completed) => Pass($"closed {Number(id)}"),
            Dropped = drop => Pass("dropped"),
        };

        public int Entered => Volatile.Read(ref _entered);

        public void Dispose() => _permits.Dispose();

        public void Release(int count) => _permits.Release(count);

        /// <summary>Waits until the receiver is inside its <paramref name="calls"/>-th call (waiting for a permit or past it).</summary>
        public async Task Inside(int calls)
        {
            using var cancel = new CancellationTokenSource(Limit);
            while (Entered < calls)
            {
                await Task.Delay(1, cancel.Token);
            }
        }

        private static int Number(SegmentId id) => (int)((id.StartUtc - T0).TotalSeconds / 100);

        private void Pass(string line)
        {
            Interlocked.Increment(ref _entered);
            _permits.Wait();
            lock (Delivered)
            {
                Delivered.Add(line);
            }
        }
    }

    private static SegmentReporter Reporter(ScriptedSink sink, int maxGrowth, int maxReports = 4096) =>
        new(sink.Events, NullLogger.Instance, "gate", StreamRole.Main, maxGrowth, maxReports);

    [Fact]
    public async Task A_growth_held_apart_is_not_overtaken_by_a_newer_one_when_room_comes_back()
    {
        using var sink = new ScriptedSink();
        SegmentReporter reporter = Reporter(sink, maxGrowth: 3);

        reporter.Opened(Id(0), 100);
        await sink.Inside(1);
        for (int i = 1; i <= 5; i++)
        {
            reporter.Grown(Id(0), Growth(i, i - 1));
        }

        // Two calls get through; the receiver is now inside the third, so there is room in the queue again.
        sink.Release(2);
        await sink.Inside(3);
        reporter.Grown(Id(0), Growth(6, 5));
        reporter.Closed(Id(0), true);
        sink.Release(100);
        await reporter.Delivered().WaitAsync(Limit);

        // 1..3 were queued; 4 was held and replaced by 5, which went in before 6.
        Assert.Equal(["opened 0", "grown 0 1", "grown 0 2", "grown 0 3", "grown 0 5", "grown 0 6", "closed 0"], sink.Delivered);
    }

    [Fact]
    public async Task Whatever_the_receiver_does_what_it_gets_is_in_order_and_the_last_word_and_every_open_and_close_arrive()
    {
        for (int seed = 0; seed < 150; seed++)
        {
            var random = new Random(seed);
            using var sink = new ScriptedSink();
            SegmentReporter reporter = Reporter(sink, maxGrowth: random.Next(1, 6));
            int segments = random.Next(1, 4);
            long made = 0;
            for (int segment = 0; segment < segments; segment++)
            {
                reporter.Opened(Id(segment), 100);
                int fragments = random.Next(1, 40);
                for (int fragment = 0; fragment < fragments; fragment++)
                {
                    reporter.Grown(Id(segment), Growth(100 + (fragment * 10), fragment));
                    made++;
                    if (random.Next(4) == 0)
                    {
                        sink.Release(random.Next(1, 4));
                        if (random.Next(2) == 0)
                        {
                            await Task.Yield();
                        }
                    }
                }

                reporter.Closed(Id(segment), true);
            }

            sink.Release(1_000_000);
            await reporter.Delivered().WaitAsync(Limit);

            for (int segment = 0; segment < segments; segment++)
            {
                (int Segment, long Size, long Ordinal)[] mine = [.. sink.Growths.Where(item => item.Segment == segment)];
                Assert.True(mine.Length > 0, $"seed {seed}: no growth of segment {segment}");
                Assert.Equal(mine.OrderBy(item => item.Size).ToArray(), mine);
                Assert.Equal(mine.OrderBy(item => item.Ordinal).ToArray(), mine);
                Assert.Equal(mine.Distinct().Count(), mine.Length);

                // The last growth before the close is the last one made.
                int closed = sink.Delivered.IndexOf($"closed {segment}");
                Assert.True(closed > 0, $"seed {seed}: segment {segment} never closed");
                string lastGrown = sink.Delivered.Take(closed).Last(line => line.StartsWith($"grown {segment} ", StringComparison.Ordinal));
                Assert.EndsWith($" {mine[^1].Size}", lastGrown, StringComparison.Ordinal);
                Assert.Equal(mine[^1].Ordinal, mine.Max(item => item.Ordinal));
                Assert.True(sink.Delivered.IndexOf($"opened {segment}") < sink.Delivered.IndexOf($"grown {segment} {mine[0].Size}"));
            }

            // Segments follow one another.
            int[] order = [.. sink.Delivered.Where(line => line.StartsWith("opened", StringComparison.Ordinal) || line.StartsWith("closed", StringComparison.Ordinal)).Select(line => int.Parse(line.Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture))];
            Assert.Equal(order.Order().ToArray(), order);
        }
    }

    [Fact]
    public async Task Past_the_total_cap_the_oldest_reports_that_are_not_growth_are_left_out_counted_by_kind_and_flagged()
    {
        long opened = 0;
        long closed = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Name == "bullseye.recorder.reports_dropped")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            KeyValuePair<string, object?>[] all = tags.ToArray();
            if (!all.Any(tag => tag.Key == "camera" && Equals(tag.Value, "cap-gate")))
            {
                return;
            }

            object? kind = all.Single(tag => tag.Key == "kind").Value;
            Interlocked.Add(ref kind is "opened" ? ref opened : ref closed, value);
        });
        listener.Start();

        using var sink = new ScriptedSink();
        var reporter = new SegmentReporter(sink.Events, NullLogger.Instance, "cap-gate", StreamRole.Main, maxGrowth: 4, maxReports: 6);
        reporter.Opened(Id(0), 1);
        await sink.Inside(1);
        for (int segment = 1; segment <= 5; segment++)
        {
            reporter.Opened(Id(segment), 1);
            reporter.Closed(Id(segment), true);
        }

        Assert.True(reporter.ReportsLost);
        sink.Release(1_000);
        await reporter.Delivered().WaitAsync(Limit);

        // Ten reports queued behind the stuck one, six kept: the four oldest are gone.
        Assert.Equal(7, sink.Delivered.Count);
        Assert.Equal("opened 0", sink.Delivered[0]);
        Assert.Equal(["opened 3", "closed 3", "opened 4", "closed 4", "opened 5", "closed 5"], sink.Delivered.Skip(1));
        Assert.Equal(2, Interlocked.Read(ref opened));
        Assert.Equal(2, Interlocked.Read(ref closed));
        Assert.True(reporter.TakeReportsLost());
        Assert.False(reporter.TakeReportsLost());
    }
}
