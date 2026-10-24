using System.Diagnostics;
using System.Text.RegularExpressions;
using Bullseye.Media.Domain;
using Bullseye.Media.Storage;
using Microsoft.Data.Sqlite;
using Xunit.Abstractions;

namespace Bullseye.Tests.Unit.Storage;

/// <summary>
/// The index at a size near the one it is built for: 64 cameras, two streams and thirty days of
/// one-minute segments are about 5.5 million rows. These tests fill a few hundred thousand, bound
/// the time of every read generously, and pin the plan SQLite chooses for each statement, so that
/// a read that walks the whole table cannot come in unnoticed.
/// </summary>
public sealed partial class SegmentIndexScaleTests(ITestOutputHelper output) : IDisposable
{
    private const int Cameras = 16;
    private const int SegmentsPerStream = 10_000;
    private const int Rows = Cameras * 2 * SegmentsPerStream;
    private const long Minute = 60L * MediaTime.ClockRate;
    private const int RunMinutes = 60;
    private const int RunEveryMinutes = 270;
    private static readonly DateTimeOffset T0 = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();

    private string IndexPath => Path.Combine(_directory.Path, SegmentIndex.FileName);

    public void Dispose() => _directory.Dispose();

    private SqliteConnection Connect()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = IndexPath, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    /// <summary>
    /// Writes the rows of a week of sixteen cameras straight into the file, each with the keyframe offsets of a 2 s GOP.
    /// The i-th segment of a stream starts <paramref name="minuteOf"/>(i) minutes after <see cref="T0"/>; one after the other by default.
    /// </summary>
    private void Seed(Func<int, int>? minuteOf = null)
    {
        SegmentIndex.OpenOrRebuild(IndexPath, new InMemorySegmentStore(), TimeProvider.System, out _).Dispose();
        using SqliteConnection connection = Connect();
        using SqliteTransaction transaction = connection.BeginTransaction();
        using SqliteCommand segment = connection.CreateCommand();
        segment.Transaction = transaction;
        segment.CommandText = "INSERT INTO segments (camera, stream, start_ms, duration_ticks, size_bytes) VALUES ($camera, $stream, $start, $duration, $size);";
        using SqliteCommand keyframes = connection.CreateCommand();
        keyframes.Transaction = transaction;
        keyframes.CommandText = "INSERT INTO keyframes (camera, stream, start_ms, entries) VALUES ($camera, $stream, $start, $entries);";
        foreach (SqliteCommand command in (SqliteCommand[])[segment, keyframes])
        {
            command.Parameters.Add("$camera", SqliteType.Text);
            command.Parameters.Add("$stream", SqliteType.Integer);
            command.Parameters.Add("$start", SqliteType.Integer);
        }

        segment.Parameters.Add("$duration", SqliteType.Integer).Value = Minute;
        segment.Parameters.Add("$size", SqliteType.Integer).Value = 4_000_000L;
        keyframes.Parameters.Add("$entries", SqliteType.Blob).Value = new byte[30 * 8];
        for (int camera = 0; camera < Cameras; camera++)
        {
            for (int stream = 0; stream < 2; stream++)
            {
                for (int i = 0; i < SegmentsPerStream; i++)
                {
                    foreach (SqliteCommand command in (SqliteCommand[])[segment, keyframes])
                    {
                        command.Parameters["$camera"].Value = $"camera-{camera:00}";
                        command.Parameters["$stream"].Value = stream;
                        command.Parameters["$start"].Value = T0.AddMinutes(minuteOf?.Invoke(i) ?? i).ToUnixTimeMilliseconds();
                        command.ExecuteNonQuery();
                    }
                }
            }
        }

        transaction.Commit();
    }

    private T Timed<T>(string what, TimeSpan atMost, Func<T> read)
    {
        read(); // Once to open the connection and fill the page cache; the bound is for the read itself.
        var watch = Stopwatch.StartNew();
        T result = read();
        watch.Stop();
        output.WriteLine($"{what}: {watch.Elapsed.TotalMilliseconds:F1} ms");
        Assert.True(watch.Elapsed < atMost, $"{what} took {watch.Elapsed.TotalMilliseconds:F0} ms; the bound is {atMost.TotalMilliseconds:F0} ms.");
        return result;
    }

    [Fact]
    public void Every_read_stays_fast_with_a_few_hundred_thousand_rows()
    {
        Seed();
        output.WriteLine($"{Rows} rows, index file of {new FileInfo(IndexPath).Length / 1024} KiB");
        var watch = Stopwatch.StartNew();
        using SegmentIndex index = SegmentIndex.OpenOrRebuild(IndexPath, new InMemorySegmentStore(), TimeProvider.System, out IndexRecovery recovery, fill: false);
        output.WriteLine($"Opening, with its integrity check: {watch.Elapsed.TotalMilliseconds:F1} ms");
        Assert.False(recovery.Rebuilt);
        DateTimeOffset middle = T0.AddMinutes(SegmentsPerStream / 2);

        // Playback: the segments of one hour of one stream.
        IReadOnlyList<IndexedSegment> hour = Timed("Segments of one hour", TimeSpan.FromMilliseconds(500), () => index.Segments("camera-07", StreamRole.Sub, middle, middle.AddHours(1)));
        Assert.Equal(60, hour.Count);

        Assert.NotNull(Timed("One segment by its id", TimeSpan.FromMilliseconds(500), () => index.Find(new SegmentId("camera-15", StreamRole.Sub, middle))));

        // The timeline: everything one stream has, a week of it, joined into one range.
        IReadOnlyList<TimeRange> week = Timed("Coverage of the whole week of one stream", TimeSpan.FromSeconds(2), () => index.Coverage("camera-07", StreamRole.Main, T0.AddDays(-1), T0.AddDays(30), TimeSpan.FromSeconds(1)));
        Assert.Equal([new TimeRange(T0, T0.AddMinutes(SegmentsPerStream))], week);

        IReadOnlyList<TimeRange> day = Timed("Coverage of one day of one stream", TimeSpan.FromMilliseconds(500), () => index.Coverage("camera-00", StreamRole.Main, T0.AddDays(2), T0.AddDays(3), TimeSpan.FromSeconds(1)));
        Assert.Equal([new TimeRange(T0.AddDays(2), T0.AddDays(3))], day);

        // Finding footage from inside a run of a week: one bounded read, its far end as far as that read reached.
        IReadOnlyList<TimeRange> inRun = Timed("Next footage from inside a week-long run", TimeSpan.FromMilliseconds(50), () => index.NextFootage("camera-07", StreamRole.Main, middle, 10, TimeSpan.FromSeconds(1)));
        Assert.Equal([new TimeRange(middle, middle.AddMinutes(SegmentIndex.FootageRows))], inRun);
        IReadOnlyList<TimeRange> backInRun = Timed("Previous footage from inside a week-long run", TimeSpan.FromMilliseconds(50), () => index.PreviousFootage("camera-07", StreamRole.Main, middle, 10, TimeSpan.FromSeconds(1)));
        Assert.Equal([new TimeRange(middle.AddMinutes(-SegmentIndex.FootageRows), middle)], backInRun);

        Assert.Equal(new IndexTotals(Rows, Rows * 4_000_000L, 0), Timed("Totals", TimeSpan.FromMilliseconds(200), index.Totals));

        // Retention: every closed segment, read as a stream, in order.
        long count = Timed("All closed segments, streamed", TimeSpan.FromSeconds(20), () =>
        {
            long read = 0;
            IndexedSegment? last = null;
            foreach (IndexedSegment segment in index.ClosedSegments())
            {
                if (last is not null)
                {
                    Assert.True(Compare(last.Id, segment.Id) < 0, $"{segment.Id} came after {last.Id}.");
                }

                last = segment;
                read++;
            }

            return read;
        });
        Assert.Equal(Rows, count);

        // Retention, by space: the oldest segments of all cameras that add up to 1 GB, which is 250 of these.
        List<IndexedSegment> oldest = Timed("The oldest segments worth 1 GB, across cameras", TimeSpan.FromMilliseconds(500), () => index.OldestClosed(maxBytes: 1_000_000_000L).ToList());
        Assert.Equal(250, oldest.Count);
        Assert.All(oldest, segment => Assert.True(segment.Id.StartUtc < T0.AddMinutes(8)));

        long walked = Timed("All closed segments, oldest first across cameras", TimeSpan.FromSeconds(30), () =>
        {
            long read = 0;
            DateTimeOffset last = DateTimeOffset.MinValue;
            foreach (IndexedSegment segment in index.OldestClosed())
            {
                Assert.True(segment.Id.StartUtc >= last, $"{segment.Id} came after a segment that starts at {last:O}.");
                last = segment.Id.StartUtc;
                read++;
            }

            return read;
        });
        Assert.Equal(Rows, walked);

        // Retention, by age: what one stream holds from before a cutoff, here all but its last day.
        int aged = Timed("One stream's segments before a cutoff", TimeSpan.FromSeconds(2), () => index.ClosedBefore("camera-03", StreamRole.Main, T0.AddMinutes(SegmentsPerStream).AddDays(-1)).Count());
        Assert.Equal(SegmentsPerStream - 1_440, aged);

        watch.Restart();
        Assert.True(index.Verify());
        output.WriteLine($"Verify, off the start path: {watch.Elapsed.TotalMilliseconds:F1} ms");
    }

    /// <summary>The median of some reads, after one to open the connection and fill the page cache.</summary>
    private double Median<T>(string what, Func<T> read)
    {
        read();
        var times = new List<double>();
        for (int i = 0; i < 25; i++)
        {
            var watch = Stopwatch.StartNew();
            read();
            times.Add(watch.Elapsed.TotalMilliseconds);
        }

        times.Sort();
        double median = times[times.Count / 2];
        output.WriteLine($"{what}: median {median:F2} ms, slowest {times[^1]:F2} ms");
        return median;
    }

    /// <summary>The fixture's rows spread over a month: runs of an hour, one every four and a half hours, as a camera that records on a schedule.</summary>
    private static int Scheduled(int i) => (i / RunMinutes * RunEveryMinutes) + (i % RunMinutes);

    [Fact]
    public void Finding_footage_costs_the_same_a_month_back_as_a_day_back_and_coverage_does_not()
    {
        Seed(Scheduled);
        using SegmentIndex index = SegmentIndex.OpenOrRebuild(IndexPath, new InMemorySegmentStore(), TimeProvider.System, out _, fill: false);
        DateTimeOffset newest = T0.AddMinutes(Scheduled(SegmentsPerStream - 1) + 1);
        output.WriteLine($"{Rows} rows over {(newest - T0).TotalDays:F1} days, runs of {RunMinutes} min every {RunEveryMinutes} min");

        // In a gap, 30 days and one day before the newest footage.
        DateTimeOffset monthBack = GapNear(newest.AddDays(-30));
        DateTimeOffset dayBack = GapNear(newest.AddDays(-1));
        TimeSpan join = TimeSpan.FromSeconds(1);

        TimeRange next = Assert.Single(index.NextFootage("camera-07", StreamRole.Main, monthBack, 1, join));
        Assert.True(next.Start > monthBack && next.Start - monthBack < TimeSpan.FromMinutes(RunEveryMinutes), $"Next footage at {next.Start:O} after {monthBack:O}.");
        Assert.Equal(TimeSpan.FromMinutes(RunMinutes), next.End - next.Start);
        TimeRange before = Assert.Single(index.PreviousFootage("camera-07", StreamRole.Main, monthBack, 1, join));
        Assert.Equal(TimeSpan.FromMinutes(RunMinutes), before.End - before.Start);
        Assert.Equal(10, index.NextFootage("camera-07", StreamRole.Main, monthBack, 10, join).Count);
        Assert.Equal([new FootageExtent(StreamRole.Main, T0, newest), new FootageExtent(StreamRole.Sub, T0, newest)], index.Extent("camera-07"));

        // Deterministic, unlike the times: a lookup in a gap reads the run beside it and the one row that shows the run
        // ended, however far back, and neither the rows up to now nor the whole bounded read.
        foreach (DateTimeOffset moment in (DateTimeOffset[])[monthBack, dayBack])
        {
            index.NextFootage("camera-07", StreamRole.Main, moment, 1, join);
            Assert.Equal(RunMinutes + 1, index.LastFootageRows);
            index.PreviousFootage("camera-07", StreamRole.Main, moment, 1, join);
            Assert.Equal(RunMinutes + 1, index.LastFootageRows);
        }

        index.NextFootage("camera-07", StreamRole.Main, monthBack, 10, join);
        Assert.Equal((10 * RunMinutes) + 1, index.LastFootageRows);

        double nextFar = Median("Next footage 30 days back", () => index.NextFootage("camera-07", StreamRole.Main, monthBack, 1, join));
        double nextNear = Median("Next footage 1 day back", () => index.NextFootage("camera-07", StreamRole.Main, dayBack, 1, join));
        double nextTen = Median("Next footage 30 days back, ten ranges", () => index.NextFootage("camera-07", StreamRole.Main, monthBack, 10, join));
        double previousFar = Median("Previous footage 30 days back", () => index.PreviousFootage("camera-07", StreamRole.Main, monthBack, 1, join));
        double previousNear = Median("Previous footage 1 day back", () => index.PreviousFootage("camera-07", StreamRole.Main, dayBack, 1, join));
        double extent = Median("Extent of one camera", () => index.Extent("camera-07"));
        double coverageFar = Median("Coverage from 30 days back to the newest footage (the old way)", () => index.Coverage("camera-07", StreamRole.Main, monthBack, newest, join));
        Median("Coverage from 1 day back to the newest footage (the old way)", () => index.Coverage("camera-07", StreamRole.Main, dayBack, newest, join));

        foreach ((string what, double time) in (List<(string, double)>)[("next, 30 days", nextFar), ("next, 1 day", nextNear), ("next, ten ranges", nextTen), ("previous, 30 days", previousFar), ("previous, 1 day", previousNear), ("extent", extent)])
        {
            Assert.True(time < 50, $"The lookup ({what}) took {time:F1} ms; the bound is 50 ms.");
        }

        // About as long however far back: a lookup reads the rows near the moment, never those up to now.
        Assert.True(nextFar < (3 * nextNear) + 2, $"Next footage took {nextFar:F2} ms 30 days back and {nextNear:F2} ms one day back.");
        Assert.True(previousFar < (3 * previousNear) + 2, $"Previous footage took {previousFar:F2} ms 30 days back and {previousNear:F2} ms one day back.");
        Assert.True(coverageFar > nextFar, $"Coverage over 30 days took {coverageFar:F2} ms, next footage {nextFar:F2} ms.");

        DateTimeOffset GapNear(DateTimeOffset moment)
        {
            // The middle of the gap after the run that holds or precedes the moment.
            int minute = (int)(moment - T0).TotalMinutes;
            return T0.AddMinutes((minute / RunEveryMinutes * RunEveryMinutes) + RunMinutes + ((RunEveryMinutes - RunMinutes) / 2));
        }
    }

    [Fact]
    public void Thirty_one_days_of_one_stream_in_days()
    {
        Seed(Scheduled);

        // A few thousand drops of the stream (5 s inside every third segment), so that the budget covers the cuts too.
        const int Drops = 3_000;
        using (SqliteConnection connection = Connect())
        {
            using SqliteTransaction transaction = connection.BeginTransaction();
            using SqliteCommand drop = connection.CreateCommand();
            drop.Transaction = transaction;
            drop.CommandText = "INSERT INTO drops (camera, start_ms, stream, cause, end_ms) VALUES ('camera-07', $start, 0, 2, $end);";
            SqliteParameter start = drop.Parameters.Add("$start", SqliteType.Integer);
            SqliteParameter end = drop.Parameters.Add("$end", SqliteType.Integer);
            for (int k = 0; k < Drops; k++)
            {
                DateTimeOffset at = T0.AddMinutes(Scheduled(k * 3)).AddSeconds(10);
                start.Value = at.ToUnixTimeMilliseconds();
                end.Value = at.AddSeconds(5).ToUnixTimeMilliseconds();
                drop.ExecuteNonQuery();
            }

            transaction.Commit();
        }

        using SegmentIndex index = SegmentIndex.OpenOrRebuild(IndexPath, new InMemorySegmentStore(), TimeProvider.System, out _, fill: false);
        DateTimeOffset first = new(T0.Year, T0.Month, T0.Day, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset[] boundaries = [.. Enumerable.Range(0, 32).Select(day => first.AddDays(day))];

        IReadOnlyList<DayStream> days = Timed("Footage days of one stream over 31 days", TimeSpan.FromSeconds(2), () => index.Days("camera-07", StreamRole.Main, boundaries, TimeSpan.FromSeconds(1)));

        // The rows are one minute each and the runs are whole minutes, so what is recorded is what the rows add up to.
        int offset = (int)(T0 - first).TotalMinutes;
        long inside = Enumerable.Range(0, SegmentsPerStream).Count(i => offset + Scheduled(i) < 31 * 1_440);
        Assert.Equal(31, days.Count);
        long dropped = Enumerable.Range(0, Drops).Count(k => offset + Scheduled(k * 3) < 31 * 1_440) * 5_000L;
        Assert.Equal(dropped, days.Sum(day => day.DroppedMs));
        Assert.Equal((inside * 60_000L) - dropped, days.Sum(day => day.RecordedMs));
        Assert.True(days.Sum(day => day.Holes) > 100, "The runs have a gap between them, and each gap is a hole.");
        Assert.Equal(inside, index.LastDaysRows);
    }

    [Fact]
    public void Opening_without_the_check_does_not_read_the_whole_file()
    {
        Seed();
        var watch = Stopwatch.StartNew();
        using SegmentIndex index = SegmentIndex.OpenOrRebuild(IndexPath, new InMemorySegmentStore(), TimeProvider.System, out _, fill: false, verify: false);
        output.WriteLine($"Opening without the integrity check: {watch.Elapsed.TotalMilliseconds:F1} ms");

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"Opening took {watch.Elapsed.TotalMilliseconds:F0} ms.");
        Assert.Equal(Rows, index.Totals().Segments);
    }

    [Fact]
    public void Reading_every_closed_segment_as_a_stream_keeps_one_page_of_rows_alive()
    {
        Seed();
        using SegmentIndex index = SegmentIndex.OpenOrRebuild(IndexPath, new InMemorySegmentStore(), TimeProvider.System, out _, fill: false);

        // Not a measure of the heap, which the test classes running beside this one share: every row is
        // watched through a weak reference, and near the end the collector is asked which are still held.
        var rows = new List<WeakReference>(Rows);
        int alive = -1;
        foreach (IndexedSegment segment in index.ClosedSegments())
        {
            rows.Add(new WeakReference(segment));
            if (rows.Count == Rows - 1)
            {
                GC.Collect();
                alive = rows.Count(row => row.IsAlive);
            }
        }

        output.WriteLine($"Rows still held after {Rows - 1} of {Rows} were read: {alive}");
        Assert.Equal(Rows, rows.Count);
        Assert.InRange(alive, 1, SegmentIndexSql.PageSize);
    }

    public static TheoryData<string, string, string> Plans => new()
    {
        { nameof(SegmentIndexSql.Range), SegmentIndexSql.Range, "SEARCH segments USING PRIMARY KEY (camera=? AND stream=? AND start_ms>? AND start_ms<?)" },
        { nameof(SegmentIndexSql.Find), SegmentIndexSql.Find, "SEARCH segments USING PRIMARY KEY (camera=? AND stream=? AND start_ms=?)" },
        { nameof(SegmentIndexSql.Exists), SegmentIndexSql.Exists, "SEARCH segments USING PRIMARY KEY (camera=? AND stream=? AND start_ms=?)" },
        { nameof(SegmentIndexSql.ClosedFirstPage), SegmentIndexSql.ClosedFirstPage, "SCAN segments" },
        { nameof(SegmentIndexSql.ClosedNextPage), SegmentIndexSql.ClosedNextPage, "SEARCH segments USING PRIMARY KEY ((camera,stream,start_ms)>(?,?,?))" },
        { nameof(SegmentIndexSql.Totals), SegmentIndexSql.Totals, "SEARCH totals USING INTEGER PRIMARY KEY (rowid=?)" },
        { nameof(SegmentIndexSql.Keyframes), SegmentIndexSql.Keyframes, "SEARCH keyframes USING PRIMARY KEY (camera=? AND stream=? AND start_ms=?)" },
        { nameof(SegmentIndexSql.Drops), SegmentIndexSql.Drops, "SEARCH drops USING PRIMARY KEY (camera=? AND start_ms>? AND start_ms<?)" },
        { nameof(SegmentIndexSql.ForgetDrops), SegmentIndexSql.ForgetDrops, "SEARCH drops USING COVERING INDEX drops_by_end (end_ms<?)" },
        { nameof(SegmentIndexSql.ClosedBefore), SegmentIndexSql.ClosedBefore, "SEARCH segments USING PRIMARY KEY (camera=? AND stream=? AND start_ms>? AND start_ms<?)" },
        { nameof(SegmentIndexSql.OldestFirstPage), SegmentIndexSql.OldestFirstPage, "SCAN segments USING INDEX segments_by_start" },
        { nameof(SegmentIndexSql.OldestNextPage), SegmentIndexSql.OldestNextPage, "SEARCH segments USING INDEX segments_by_start ((start_ms,camera,stream)>(?,?,?))" },
        { nameof(SegmentIndexSql.Next), SegmentIndexSql.Next, "SEARCH segments USING PRIMARY KEY (camera=? AND stream=? AND start_ms>?)" },
        { nameof(SegmentIndexSql.Previous), SegmentIndexSql.Previous, "SEARCH segments USING PRIMARY KEY (camera=? AND stream=? AND start_ms<?)" },
        { nameof(SegmentIndexSql.Oldest), SegmentIndexSql.Oldest, "SEARCH segments USING PRIMARY KEY (camera=? AND stream=?)" },
        { nameof(SegmentIndexSql.Newest), SegmentIndexSql.Newest, "SEARCH segments USING PRIMARY KEY (camera=? AND stream=?)" },
        { nameof(SegmentIndexSql.NewestEnd), SegmentIndexSql.NewestEnd, "SEARCH segments USING PRIMARY KEY (camera=? AND stream=? AND start_ms>?)" },
        { nameof(SegmentIndexSql.FirstStream), SegmentIndexSql.FirstStream, "SCAN segments" },
        { nameof(SegmentIndexSql.NextStream), SegmentIndexSql.NextStream, "SEARCH segments USING PRIMARY KEY ((camera,stream)>(?,?))" },
        { nameof(SegmentIndexSql.DeleteSegment), SegmentIndexSql.DeleteSegment, "SEARCH segments USING PRIMARY KEY (camera=? AND stream=? AND start_ms=?)" },
        { nameof(SegmentIndexSql.DeleteKeyframes), SegmentIndexSql.DeleteKeyframes, "SEARCH keyframes USING PRIMARY KEY (camera=? AND stream=? AND start_ms=?)" },
    };

    [Theory]
    [MemberData(nameof(Plans))]
    public void Each_statement_is_answered_from_the_primary_key_without_sorting(string name, string sql, string expected)
    {
        SegmentIndex.OpenOrRebuild(IndexPath, new InMemorySegmentStore(), TimeProvider.System, out _).Dispose();
        using SqliteConnection connection = Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + sql;
        foreach (string parameter in Parameter().Matches(sql).Select(match => match.Value).Distinct())
        {
            command.Parameters.AddWithValue(parameter, 0);
        }

        var steps = new List<string>();
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                steps.Add(reader.GetString(3));
            }
        }

        output.WriteLine($"{name}: {string.Join(" | ", steps)}");

        // One step: no sort in a temporary b-tree, no second table, no subquery.
        Assert.Equal([expected], steps);
    }

    private static int Compare(SegmentId left, SegmentId right)
    {
        int byCamera = string.CompareOrdinal(left.CameraId, right.CameraId);
        if (byCamera != 0)
        {
            return byCamera;
        }

        int byStream = left.Stream.CompareTo(right.Stream);
        return byStream != 0 ? byStream : left.StartUtc.CompareTo(right.StartUtc);
    }

    [GeneratedRegex(@"\$[a-z_]+")]
    private static partial Regex Parameter();
}
