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

    /// <summary>Writes the rows of a week of sixteen cameras straight into the file, each with the keyframe offsets of a 2 s GOP.</summary>
    private void Seed()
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
                        command.Parameters["$start"].Value = T0.AddMinutes(i).ToUnixTimeMilliseconds();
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
