using System.Diagnostics;
using Bullseye.Media.Domain;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Mp4;
using Microsoft.Data.Sqlite;

namespace Bullseye.Tests.Unit.Storage;

public sealed class SegmentIndexTests : IDisposable
{
    private const long Minute = 60L * MediaTime.ClockRate;
    private static readonly DateTimeOffset T0 = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();
    private readonly SegmentIndex _index;

    public SegmentIndexTests()
    {
        _index = SegmentIndex.OpenOrRebuild(IndexPath, new InMemorySegmentStore(), TimeProvider.System, out _);
    }

    private string IndexPath => Path.Combine(_directory.Path, SegmentIndex.FileName);

    public void Dispose()
    {
        _index.Dispose();
        _directory.Dispose();
    }

    private static SegmentId Id(double minutes, string camera = "gate", StreamRole stream = StreamRole.Sub) =>
        new(camera, stream, T0.AddMinutes(minutes));

    /// <summary>Records one whole segment of a minute, as the recorder reports it.</summary>
    private void Record(SegmentId id, long ticks = Minute, long bytes = 1_000)
    {
        _index.Opened(id, 100);
        _index.Grown(id, bytes, ticks, new KeyframeEntry(0, 100));
        _index.Closed(id);
    }

    private static readonly KeyframeEntry FirstKeyframe = new(0, 100);

    /// <summary>Runs a statement on a connection of the test's own, as a foreign program would.</summary>
    private static void Execute(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static SqliteConnection Foreign(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    /// <summary>What the segments table itself adds up to, read past the index.</summary>
    private (long Segments, long Bytes) Counted()
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = IndexPath, Pooling = false, Mode = SqliteOpenMode.ReadOnly }.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*), COALESCE(SUM(size_bytes), 0) FROM segments;";
        using SqliteDataReader reader = command.ExecuteReader();
        Assert.True(reader.Read());
        return (reader.GetInt64(0), reader.GetInt64(1));
    }

    [Fact]
    public void A_closed_segment_is_found_by_a_range_that_touches_it_and_by_no_other()
    {
        Record(Id(0));
        Record(Id(1));

        Assert.Equal([Id(0)], _index.Segments("gate", StreamRole.Sub, T0, T0.AddSeconds(30)).Select(segment => segment.Id));
        Assert.Equal([Id(0), Id(1)], _index.Segments("gate", StreamRole.Sub, T0.AddSeconds(59), T0.AddSeconds(61)).Select(segment => segment.Id));
        // Half-open: a range that begins where a segment ends does not touch it.
        Assert.Equal([Id(1)], _index.Segments("gate", StreamRole.Sub, T0.AddMinutes(1), T0.AddMinutes(5)).Select(segment => segment.Id));
        Assert.Empty(_index.Segments("gate", StreamRole.Main, T0, T0.AddHours(1)));
        Assert.Empty(_index.Segments("yard", StreamRole.Sub, T0, T0.AddHours(1)));
    }

    [Fact]
    public void A_range_that_ends_where_a_segment_starts_or_is_empty_or_backwards_finds_nothing()
    {
        Record(Id(1));

        Assert.Empty(_index.Segments("gate", StreamRole.Sub, T0, T0.AddMinutes(1)));
        Assert.Empty(_index.Segments("gate", StreamRole.Sub, T0.AddSeconds(90), T0.AddSeconds(90)));
        Assert.Empty(_index.Segments("gate", StreamRole.Sub, T0.AddMinutes(5), T0));
        // A range that ends a fraction of a millisecond after the start does touch it.
        Assert.Single(_index.Segments("gate", StreamRole.Sub, T0, T0.AddMinutes(1).AddTicks(1)));
    }

    [Fact]
    public void An_open_segment_is_listed_with_what_it_holds_so_far_and_last()
    {
        Record(Id(0));
        _index.Opened(Id(1), 100);
        _index.Grown(Id(1), 400, 10L * MediaTime.ClockRate, new KeyframeEntry(0, 100));

        IReadOnlyList<IndexedSegment> found = _index.Segments("gate", StreamRole.Sub, T0, T0.AddHours(1));

        Assert.Equal(new IndexedSegment(Id(1), 10L * MediaTime.ClockRate, 400, Open: true), found[^1]);
        Assert.Equal(T0.AddMinutes(1).AddSeconds(10), found[^1].EndUtc);
        Assert.Equal(new IndexTotals(1, 1_000, 400), _index.Totals());
        Assert.Equal([Id(0)], _index.AllClosed().Select(segment => segment.Id));
        Assert.Equal(new IndexedSegment(Id(1), 10L * MediaTime.ClockRate, 400, Open: true), _index.Find(Id(1)));
    }

    [Fact]
    public void A_segment_keeps_its_start_to_the_millisecond_like_its_file_name()
    {
        SegmentId exact = new("gate", StreamRole.Sub, T0.AddTicks(1_234_567)); // 123.4567 ms
        Record(exact);

        IndexedSegment found = Assert.Single(_index.Segments("gate", StreamRole.Sub, T0, T0.AddMinutes(1)));

        Assert.Equal(T0.AddMilliseconds(123), found.Id.StartUtc);
        Assert.NotNull(_index.Find(exact));
    }

    [Fact]
    public void A_start_given_in_another_time_zone_is_the_same_segment()
    {
        Record(Id(0));

        var elsewhere = new SegmentId("gate", StreamRole.Sub, T0.ToOffset(TimeSpan.FromHours(3)));

        Assert.Equal(Id(0), _index.Find(elsewhere)?.Id);
        Assert.Equal(TimeSpan.Zero, _index.Find(elsewhere)!.Id.StartUtc.Offset);
    }

    [Fact]
    public void Coverage_joins_segments_that_follow_each_other_and_shows_the_holes()
    {
        Record(Id(0));
        Record(Id(1));
        Record(Id(2), ticks: 30L * MediaTime.ClockRate); // ends at 2:30
        Record(Id(5));                                    // 2.5 minutes missing

        IReadOnlyList<TimeRange> coverage = _index.Coverage("gate", StreamRole.Sub, T0.AddSeconds(30), T0.AddHours(1), TimeSpan.FromSeconds(1));

        Assert.Equal(
            [new TimeRange(T0.AddSeconds(30), T0.AddSeconds(150)), new TimeRange(T0.AddMinutes(5), T0.AddMinutes(6))],
            coverage);
    }

    [Fact]
    public void Coverage_reaches_into_the_open_segment_and_is_cut_at_the_range_asked_for()
    {
        Record(Id(0));
        _index.Opened(Id(1), 100);
        _index.Grown(Id(1), 400, 20L * MediaTime.ClockRate, new KeyframeEntry(0, 100));

        Assert.Equal([new TimeRange(T0, T0.AddSeconds(70))], _index.Coverage("gate", StreamRole.Sub, T0.AddHours(-1), T0.AddSeconds(70), TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void Removed_segments_are_gone_and_removing_what_is_not_there_does_nothing()
    {
        Record(Id(0));
        Record(Id(1));

        _index.Removed([Id(0), Id(9)]);

        Assert.Equal([Id(1)], _index.AllClosed().Select(segment => segment.Id));
        Assert.Equal(1, _index.Totals().Segments);
        Assert.Null(_index.Keyframes(Id(0)));
    }

    [Fact]
    public void Closing_twice_or_closing_what_was_never_opened_does_nothing()
    {
        Record(Id(0));
        _index.Closed(Id(0));
        _index.Closed(Id(3));

        Assert.Single(_index.AllClosed());
    }

    [Fact]
    public void A_segment_that_was_opened_and_never_grew_is_still_indexed_so_retention_can_remove_its_file()
    {
        _index.Opened(Id(0), 100);
        _index.Closed(Id(0));

        Assert.Equal(new IndexedSegment(Id(0), 0, 100, Open: false), Assert.Single(_index.AllClosed()));
    }

    [Fact]
    public void Drops_are_kept_per_camera_and_found_by_range()
    {
        var drop = new DropRange("gate", StreamRole.Main, T0.AddSeconds(10), T0.AddSeconds(14), DropCause.StorageFailure);
        _index.Dropped(drop);
        _index.Dropped(new DropRange("yard", StreamRole.Main, T0, T0.AddSeconds(1), DropCause.StorageFailure));

        Assert.Equal([drop], _index.Drops("gate", T0, T0.AddMinutes(1)));
        Assert.Empty(_index.Drops("gate", T0.AddMinutes(1), T0.AddMinutes(2)));
    }

    [Fact]
    public void Drops_with_the_same_start_and_other_causes_are_other_drops_and_a_drop_keeps_its_cause()
    {
        var slow = new DropRange("gate", StreamRole.Main, T0, T0.AddSeconds(4), DropCause.WriterBehind);
        var failed = new DropRange("gate", StreamRole.Main, T0, T0.AddSeconds(2), DropCause.StorageFailure);
        _index.Dropped(slow);
        _index.Dropped(failed);
        _index.Dropped(failed with { End = T0.AddSeconds(3) });

        Assert.Equal([failed with { End = T0.AddSeconds(3) }, slow], _index.Drops("gate", T0.AddDays(-1), T0.AddDays(1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => _index.Dropped(slow with { Cause = (DropCause)99 }));
    }

    [Fact]
    public void Drops_that_ended_before_a_time_can_be_forgotten()
    {
        var old = new DropRange("gate", StreamRole.Main, T0, T0.AddSeconds(4), DropCause.StorageFailure);
        var recent = new DropRange("gate", StreamRole.Sub, T0.AddMinutes(10), T0.AddMinutes(11), DropCause.StorageFailure);
        _index.Dropped(old);
        _index.Dropped(recent);

        Assert.Equal(1, _index.ForgetDropsBefore(T0.AddMinutes(10).AddSeconds(30)));

        Assert.Equal([recent], _index.Drops("gate", T0.AddDays(-1), T0.AddDays(1)));
    }

    [Fact]
    public void What_was_closed_is_there_after_the_index_is_opened_again()
    {
        Record(Id(0));
        _index.Dispose();

        using SegmentIndex again = SegmentIndex.OpenOrRebuild(IndexPath, new InMemorySegmentStore(), TimeProvider.System, out IndexRecovery recovery);

        Assert.False(recovery.Rebuilt);
        Assert.Equal([Id(0)], again.AllClosed().Select(segment => segment.Id));
        Assert.Equal(new IndexTotals(1, 1_000, 0), again.Totals());
    }

    [Fact]
    public void The_keyframes_reported_while_a_segment_grew_are_kept_with_it()
    {
        _index.Opened(Id(0), 100);
        _index.Grown(Id(0), 500, 2L * MediaTime.ClockRate, new KeyframeEntry(0, 100));
        _index.Grown(Id(0), 900, 4L * MediaTime.ClockRate, new KeyframeEntry(180_000, 500));

        Assert.Equal([new KeyframeEntry(0, 100), new KeyframeEntry(180_000, 500)], _index.Keyframes(Id(0)));
        _index.Closed(Id(0));

        Assert.Equal([new KeyframeEntry(0, 100), new KeyframeEntry(180_000, 500)], _index.Keyframes(Id(0)));
        Assert.Null(_index.Keyframes(Id(7)));
    }

    [Fact]
    public void The_totals_are_what_the_rows_add_up_to_after_every_kind_of_change()
    {
        Record(Id(0), bytes: 1_000);
        Record(Id(1), bytes: 2_000);
        Record(Id(1), bytes: 2_500);                       // the same segment again: its row is replaced
        Record(Id(2, camera: "yard"), bytes: 4_000);
        _index.Removed([Id(0), Id(0), Id(8)]);

        IndexTotals totals = _index.Totals();

        Assert.Equal(new IndexTotals(2, 6_500, 0), totals);
        Assert.Equal((totals.Segments, totals.ClosedBytes), Counted());
    }

    [Fact]
    public void A_length_beyond_what_a_segment_can_have_is_cut_to_the_bound_the_range_query_relies_on()
    {
        Record(Id(0), ticks: 100L * 3_600 * MediaTime.ClockRate);

        IndexedSegment found = Assert.Single(_index.AllClosed());

        Assert.Equal(SegmentIndex.MaxSegmentTicks, found.DurationTicks);
        // The range query looks back no further than the bound, so a row must not reach further forward than that.
        Assert.Empty(_index.Segments("gate", StreamRole.Sub, T0.AddHours(3), T0.AddHours(4)));
        Assert.Single(_index.Segments("gate", StreamRole.Sub, T0.AddMinutes(119), T0.AddHours(4)));
    }

    [Fact]
    public void A_camera_id_that_cannot_be_a_directory_is_not_taken()
    {
        Assert.Throws<ArgumentException>(() => _index.Opened(new SegmentId("../escape", StreamRole.Main, T0), 100));
        Assert.Throws<ArgumentException>(() => _index.Dropped(new DropRange("NUL", StreamRole.Main, T0, T0.AddSeconds(1), DropCause.StorageFailure)));
        Assert.Empty(_index.Segments("'; DROP TABLE segments; --", StreamRole.Main, T0, T0.AddHours(1)));
        Assert.Equal(0, _index.Totals().Segments);
    }

    [Fact]
    public async Task Readers_on_other_threads_see_whole_rows_while_the_writer_writes()
    {
        using var stop = new CancellationTokenSource();
        Task reader = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                Assert.All(_index.Segments("gate", StreamRole.Sub, T0, T0.AddDays(1)), segment => Assert.True(segment.SizeBytes is 1_000 or 100 or 400));
            }
        });

        for (int i = 0; i < 300; i++)
        {
            Record(Id(i));
        }

        await stop.CancelAsync();
        await reader;
        Assert.Equal(300, _index.Totals().Segments);
    }

    [Fact]
    public async Task A_segment_never_vanishes_from_a_reader_at_the_moment_it_closes()
    {
        // A segment is in memory while open and a row afterwards; a reader must find it in one place or the other.
        Record(Id(0));
        using var stop = new CancellationTokenSource();
        int seen = 0;
        Task reader = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                int expected = Volatile.Read(ref seen);
                IReadOnlyList<IndexedSegment> found = _index.Segments("gate", StreamRole.Sub, T0, T0.AddDays(1));
                Assert.True(found.Count >= expected + 1, $"A reader found {found.Count} segments after {expected + 1} had been reported.");
                Assert.Equal(found.Count, found.Select(segment => segment.Id).Distinct().Count());
            }
        });

        for (int i = 1; i <= 300; i++)
        {
            _index.Opened(Id(i), 100);
            Volatile.Write(ref seen, i);
            _index.Grown(Id(i), 1_000, Minute, new KeyframeEntry(0, 100));
            _index.Closed(Id(i));
        }

        await stop.CancelAsync();
        await reader;
    }

    [Fact]
    public void An_index_that_was_closed_is_no_longer_used()
    {
        _index.Dispose();
        _index.Dispose();

        Assert.Throws<ObjectDisposedException>(() => _index.Totals());
        Assert.Throws<ObjectDisposedException>(() => _index.Removed([Id(0)]));
        File.Delete(IndexPath); // Nothing holds the file any more.
    }

    [Fact]
    public void A_second_index_on_the_same_file_is_refused_at_once_and_the_first_goes_on()
    {
        var watch = Stopwatch.StartNew();

        SegmentIndexException refused = Assert.Throws<SegmentIndexException>(() =>
            SegmentIndex.OpenOrRebuild(IndexPath, new InMemorySegmentStore(), TimeProvider.System, out _));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"The refusal took {watch.Elapsed.TotalSeconds:F1} s.");
        Assert.Contains(IndexPath, refused.Message, StringComparison.Ordinal);
        Assert.Contains("in use", refused.Message, StringComparison.Ordinal);
        Record(Id(0));
        Assert.Single(_index.AllClosed());

        // Once the first is closed the file is free again.
        _index.Dispose();
        using SegmentIndex next = SegmentIndex.OpenOrRebuild(IndexPath, new InMemorySegmentStore(), TimeProvider.System, out _);
        Assert.Single(next.AllClosed());
    }

    [Fact]
    public void Closing_writes_the_row_and_its_keyframes_together_or_neither()
    {
        using (SqliteConnection foreign = Foreign(IndexPath))
        {
            Execute(foreign, "CREATE TRIGGER refuse_keyframes BEFORE INSERT ON keyframes BEGIN SELECT RAISE(ABORT, 'no keyframes today'); END;");
        }

        Record(Id(0));

        // The keyframes were refused, so the segment's row, written first in the same transaction, is not there either.
        Assert.Equal((0, 0), Counted());
        Assert.Equal(1, _index.PendingWrites);
        Assert.Contains("no keyframes today", _index.LastWriteFailure?.Message, StringComparison.Ordinal);
        Assert.Equal(new IndexedSegment(Id(0), Minute, 1_000, Open: false), _index.Find(Id(0)));

        using (SqliteConnection foreign = Foreign(IndexPath))
        {
            Execute(foreign, "DROP TRIGGER refuse_keyframes;");
        }

        _index.AddMissing(new InMemorySegmentStore());

        Assert.Equal((1, 1_000), Counted());
        Assert.Equal([FirstKeyframe], _index.Keyframes(Id(0)));
        Assert.Equal(0, _index.PendingWrites);
        Assert.Null(_index.LastWriteFailure);
    }

    [Fact]
    public void A_closed_segment_whose_row_cannot_be_written_stays_found_and_does_not_hold_the_writing_thread_for_long()
    {
        var time = new ManualTimeProvider(T0);
        string path = Path.Combine(_directory.Path, "busy", SegmentIndex.FileName);
        using SegmentIndex index = SegmentIndex.OpenOrRebuild(path, new InMemorySegmentStore(), time, out _);
        foreach (int minute in (int[])[0, 1])
        {
            index.Opened(Id(minute), 100);
            index.Grown(Id(minute), 1_000, Minute, FirstKeyframe);
        }

        using (SqliteConnection foreign = Foreign(path))
        {
            // Another program has the database and is in the middle of a write.
            Execute(foreign, "BEGIN IMMEDIATE;");
            var watch = Stopwatch.StartNew();

            index.Closed(Id(0));

            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Closing waited {watch.Elapsed.TotalSeconds:F1} s for the lock.");
            Assert.Equal(1, index.PendingWrites);
            Assert.NotNull(index.LastWriteFailure);
            Assert.Equal(new IndexedSegment(Id(0), Minute, 1_000, Open: false), index.Find(Id(0)));
            Assert.Equal([Id(0), Id(1)], index.Segments("gate", StreamRole.Sub, T0, T0.AddHours(1)).Select(segment => segment.Id));
            Assert.Equal([new TimeRange(T0, T0.AddMinutes(2))], index.Coverage("gate", StreamRole.Sub, T0, T0.AddHours(1), TimeSpan.FromSeconds(1)));
            Assert.Equal(new IndexTotals(0, 0, 2_000), index.Totals());
            Assert.Empty(index.AllClosed());

            // Within the retry interval the next writer calls do not wait for the lock again.
            watch.Restart();
            index.Closed(Id(1));
            index.Closed(Id(0));
            Assert.True(watch.Elapsed < TimeSpan.FromMilliseconds(500), $"Calls inside the retry interval took {watch.Elapsed.TotalMilliseconds:F0} ms.");
            Assert.Equal(2, index.PendingWrites);
            Execute(foreign, "ROLLBACK;");
        }

        // The database is free, but the interval has not passed: nothing is tried yet.
        index.Closed(Id(1));
        Assert.Equal(2, index.PendingWrites);

        time.Advance(SegmentIndex.RetryWritesEvery);
        index.Closed(Id(7)); // Any writer call; this one closes nothing.

        Assert.Equal(0, index.PendingWrites);
        Assert.Null(index.LastWriteFailure);
        Assert.Equal([Id(0), Id(1)], index.AllClosed().Select(segment => segment.Id));
        Assert.Equal(new IndexTotals(2, 2_000, 0), index.Totals());
        Assert.Equal([FirstKeyframe], index.Keyframes(Id(1)));
    }

    [Fact]
    public void A_row_that_is_waiting_is_written_by_the_next_reconcile_without_waiting_for_the_interval()
    {
        _index.Opened(Id(0), 100);
        using (SqliteConnection foreign = Foreign(IndexPath))
        {
            Execute(foreign, "BEGIN IMMEDIATE;");
            _index.Closed(Id(0));
            Assert.Equal(1, _index.PendingWrites);
            Execute(foreign, "ROLLBACK;");
        }

        _index.AddMissing(new InMemorySegmentStore());

        Assert.Equal(0, _index.PendingWrites);
        Assert.Equal([Id(0)], _index.AllClosed().Select(segment => segment.Id));
    }

    [Fact]
    public void A_waiting_segment_that_is_removed_is_not_written_afterwards()
    {
        _index.Opened(Id(0), 100);
        using (SqliteConnection foreign = Foreign(IndexPath))
        {
            Execute(foreign, "BEGIN IMMEDIATE;");
            _index.Closed(Id(0));
            Execute(foreign, "ROLLBACK;");
        }

        _index.Forget(Id(0));
        _index.AddMissing(new InMemorySegmentStore());

        Assert.Equal(0, _index.PendingWrites);
        Assert.Null(_index.Find(Id(0)));
        Assert.Empty(_index.AllClosed());
    }

    [Fact]
    public void Forgetting_one_segment_removes_its_row_and_no_other()
    {
        Record(Id(0));
        Record(Id(1));

        _index.Forget(Id(0));
        _index.Forget(Id(0));

        Assert.Equal([Id(1)], _index.AllClosed().Select(segment => segment.Id));
        Assert.Equal(new IndexTotals(1, 1_000, 0), _index.Totals());
    }

    [Fact]
    public void The_oldest_closed_segments_come_first_across_cameras_up_to_a_number_of_rows_or_bytes()
    {
        Record(Id(3));
        Record(Id(1, camera: "yard"), bytes: 500);
        Record(Id(2, stream: StreamRole.Main));
        Record(Id(1, camera: "dock"), bytes: 700);
        _index.Opened(Id(0), 100); // Older than all of them, and still being written.

        SegmentId[] oldestFirst = [Id(1, camera: "dock"), Id(1, camera: "yard"), Id(2, stream: StreamRole.Main), Id(3)];

        Assert.Equal(oldestFirst, _index.OldestClosed().Select(segment => segment.Id));
        Assert.Equal(oldestFirst[..2], _index.OldestClosed(maxRows: 2).Select(segment => segment.Id));
        // Bytes to free: just enough segments to reach them.
        Assert.Equal(oldestFirst[..2], _index.OldestClosed(maxBytes: 1_200).Select(segment => segment.Id));
        Assert.Equal(oldestFirst[..3], _index.OldestClosed(maxBytes: 1_201).Select(segment => segment.Id));
        Assert.Equal(oldestFirst[..1], _index.OldestClosed(maxBytes: 1).Select(segment => segment.Id));
        Assert.Empty(_index.OldestClosed(maxBytes: 0));
        Assert.Empty(_index.OldestClosed(maxRows: 0));
    }

    [Fact]
    public void The_closed_segments_of_one_stream_before_a_time_are_given_oldest_first()
    {
        for (int minute = 0; minute < 4; minute++)
        {
            Record(Id(minute));
        }

        Record(Id(0, stream: StreamRole.Main));
        Record(Id(0, camera: "yard"));

        Assert.Equal([Id(0), Id(1)], _index.ClosedBefore("gate", StreamRole.Sub, T0.AddMinutes(2)).Select(segment => segment.Id));
        Assert.Equal([Id(0), Id(1), Id(2)], _index.ClosedBefore("gate", StreamRole.Sub, T0.AddMinutes(2).AddTicks(1)).Select(segment => segment.Id));
        Assert.Equal([Id(0, stream: StreamRole.Main)], _index.ClosedBefore("gate", StreamRole.Main, T0.AddDays(1)).Select(segment => segment.Id));
        Assert.Empty(_index.ClosedBefore("gate", StreamRole.Sub, T0));
        Assert.Empty(_index.ClosedBefore("dock", StreamRole.Sub, T0.AddDays(1)));
    }

    [Fact]
    public void The_streams_that_have_closed_rows_are_each_named_once_in_order_and_an_open_segment_names_none()
    {
        Assert.Empty(_index.ClosedStreams());
        for (int minute = 0; minute < 3; minute++)
        {
            Record(Id(minute, camera: "yard"));
            Record(Id(minute, camera: "gate", stream: StreamRole.Main));
        }

        Record(Id(0, camera: "gate"));
        _index.Opened(Id(0, camera: "dock"), 1);

        Assert.Equal(
            [("gate", StreamRole.Main), ("gate", StreamRole.Sub), ("yard", StreamRole.Sub)],
            _index.ClosedStreams());

        _index.Removed([Id(0, camera: "gate")]);
        Assert.Equal([("gate", StreamRole.Main), ("yard", StreamRole.Sub)], _index.ClosedStreams());
    }

    [Fact]
    public void The_length_of_a_segment_is_read_from_its_file_and_is_null_when_the_file_is_gone()
    {
        var store = new InMemorySegmentStore();
        SegmentId id = Id(0);
        using (ISegmentWriter writer = store.Begin(id, Mp4Builder.Segment((0, 50), (180_000, 25))))
        {
            writer.Complete();
        }

        Assert.Equal(3L * 90_000, SegmentIndex.DurationInFile(store, id));
        Assert.Null(SegmentIndex.DurationInFile(store, Id(1)));
    }

    [Fact]
    public void A_drop_longer_than_a_day_is_found_from_any_part_of_it_and_read_back_as_one()
    {
        var days = new DropRange("gate", StreamRole.Main, T0, T0.AddDays(3.5), DropCause.StorageFailure);
        var brief = new DropRange("gate", StreamRole.Sub, T0.AddDays(1), T0.AddDays(1).AddSeconds(4), DropCause.StorageFailure);
        _index.Dropped(days);
        _index.Dropped(brief);

        Assert.Equal([days, brief], _index.Drops("gate", T0.AddDays(-1), T0.AddDays(10)));

        // A read looks back one day and no further, so from the last hours it sees the last piece: enough to say "dropped here".
        DropRange late = Assert.Single(_index.Drops("gate", T0.AddDays(3).AddHours(1), T0.AddDays(3).AddHours(2)));
        Assert.Equal(days.End, late.End);
        Assert.True(late.Start <= T0.AddDays(3).AddHours(1));
        Assert.Empty(_index.Drops("gate", T0.AddDays(3.5), T0.AddDays(4)));

        Assert.Equal(3, _index.ForgetDropsBefore(T0.AddDays(2).AddSeconds(1))); // Two whole days of the long drop, and the brief one.
        Assert.Equal([days with { Start = T0.AddDays(2) }], _index.Drops("gate", T0.AddDays(-1), T0.AddDays(10)));
    }
}
