using Bullseye.Media.Domain;
using Bullseye.Media.Storage;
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
        var drop = new DropRange("gate", StreamRole.Main, T0.AddSeconds(10), T0.AddSeconds(14));
        _index.Dropped(drop);
        _index.Dropped(new DropRange("yard", StreamRole.Main, T0, T0.AddSeconds(1)));

        Assert.Equal([drop], _index.Drops("gate", T0, T0.AddMinutes(1)));
        Assert.Empty(_index.Drops("gate", T0.AddMinutes(1), T0.AddMinutes(2)));
    }

    [Fact]
    public void Drops_that_ended_before_a_time_can_be_forgotten()
    {
        var old = new DropRange("gate", StreamRole.Main, T0, T0.AddSeconds(4));
        var recent = new DropRange("gate", StreamRole.Sub, T0.AddMinutes(10), T0.AddMinutes(11));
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

        // Not filled: this test keeps no files, and a fill would rightly drop a row that has none.
        using SegmentIndex again = SegmentIndex.OpenOrRebuild(IndexPath, new InMemorySegmentStore(), TimeProvider.System, out IndexRecovery recovery, fill: false);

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
        Assert.Throws<ArgumentException>(() => _index.Dropped(new DropRange("NUL", StreamRole.Main, T0, T0.AddSeconds(1))));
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
}
