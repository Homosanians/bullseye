using Bullseye.Media.Domain;
using Bullseye.Media.Storage;

namespace Bullseye.Tests.Unit.Storage;

/// <summary>The nearest-from-a-time lookups: next footage, previous footage, and the extent of a camera's footage.</summary>
public sealed class SegmentIndexFootageTests : IDisposable
{
    private const long Minute = 60L * MediaTime.ClockRate;
    private static readonly DateTimeOffset T0 = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Join = TimeSpan.FromSeconds(1);

    private readonly TempDirectory _directory = new();
    private readonly SegmentIndex _index;

    public SegmentIndexFootageTests()
    {
        _index = SegmentIndex.OpenOrRebuild(Path.Combine(_directory.Path, SegmentIndex.FileName), new InMemorySegmentStore(), TimeProvider.System, out _);
    }

    public void Dispose()
    {
        _index.Dispose();
        _directory.Dispose();
    }

    private static SegmentId Id(double minutes, string camera = "gate", StreamRole stream = StreamRole.Sub) =>
        new(camera, stream, T0.AddMinutes(minutes));

    private static TimeRange Range(double fromMinutes, double toMinutes) => new(T0.AddMinutes(fromMinutes), T0.AddMinutes(toMinutes));

    private void Record(SegmentId id, long ticks = Minute)
    {
        _index.Opened(id, 100);
        _index.Grown(id, 1_000, ticks, new KeyframeEntry(0, 100));
        _index.Closed(id);
    }

    /// <summary>Segments of a minute at these minutes after T0.</summary>
    private void Record(params double[] minutes)
    {
        foreach (double minute in minutes)
        {
            Record(Id(minute));
        }
    }

    private IReadOnlyList<TimeRange> Next(double afterMinutes, int count = 1) => _index.NextFootage("gate", StreamRole.Sub, T0.AddMinutes(afterMinutes), count, Join);

    private IReadOnlyList<TimeRange> Previous(double beforeMinutes, int count = 1) => _index.PreviousFootage("gate", StreamRole.Sub, T0.AddMinutes(beforeMinutes), count, Join);

    [Fact]
    public void Next_footage_is_where_footage_starts_again_after_the_gap()
    {
        Record(0, 1, 2, 10, 11);

        Assert.Equal([Range(10, 12)], Next(3));
        Assert.Equal([Range(10, 12)], Next(5));
    }

    [Fact]
    public void A_moment_inside_footage_is_its_own_next_footage_and_the_run_is_not_cut_at_the_next_segment()
    {
        Record(0, 1, 2, 10, 11);

        // Not the next segment (minute 1): the run goes on to minute 3, and the footage after it starts at 10.
        Assert.Equal([Range(0.5, 3), Range(10, 12)], Next(0.5, count: 2));
    }

    [Fact]
    public void Previous_footage_is_where_footage_ended_before_the_gap()
    {
        Record(0, 1, 2, 10, 11);

        Assert.Equal([Range(0, 3)], Previous(9));
        Assert.Equal([Range(0, 3)], Previous(10));

        // A moment inside footage: the range ends there.
        Assert.Equal([Range(10, 10.5)], Previous(10.5));
        Assert.Equal([Range(0, 3), Range(10, 10.5)], Previous(10.5, count: 2));
    }

    [Fact]
    public void Segments_across_a_gap_shorter_than_the_join_are_one_range_both_ways()
    {
        Record(Id(0));
        Record(new SegmentId("gate", StreamRole.Sub, T0.AddMilliseconds(60_500)));
        Record(Id(5));

        TimeRange joined = new(T0, T0.AddMilliseconds(120_500));
        Assert.Equal([joined, Range(5, 6)], Next(-1, count: 2));
        Assert.Equal([joined], Previous(4));
    }

    [Fact]
    public void Nothing_after_the_last_footage_and_nothing_before_the_first()
    {
        Record(0, 1);

        Assert.Empty(Next(2));
        Assert.Empty(Next(60));
        Assert.Empty(Previous(0));
        Assert.Empty(Previous(-60));

        // Another stream, another camera: none of this footage.
        Assert.Empty(_index.NextFootage("gate", StreamRole.Main, T0.AddHours(-1), 10, Join));
        Assert.Empty(_index.PreviousFootage("yard", StreamRole.Sub, T0.AddHours(1), 10, Join));
    }

    [Fact]
    public void Count_bounds_the_ranges_given_and_they_come_oldest_first()
    {
        Record(0, 2, 4, 6, 8);

        Assert.Equal([Range(2, 3), Range(4, 5), Range(6, 7)], Next(1.5, count: 3));
        Assert.Equal([Range(4, 5), Range(6, 7)], Previous(7.5, count: 2));
        Assert.Equal([Range(0, 1), Range(2, 3), Range(4, 5), Range(6, 7), Range(8, 9)], Next(-1, count: 10));
        Assert.Equal([Range(0, 1), Range(2, 3), Range(4, 5), Range(6, 7), Range(8, 9)], Previous(60, count: 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => Next(0, count: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Previous(0, count: 0));
    }

    [Fact]
    public void The_segment_being_written_is_footage_with_what_it_holds_so_far()
    {
        Record(0, 1);
        SegmentId growing = Id(10);
        _index.Opened(growing, 100);

        // Opened, nothing written yet: no footage there.
        Assert.Empty(Next(2));

        _index.Grown(growing, 2_000, 30L * MediaTime.ClockRate, new KeyframeEntry(0, 100));
        Assert.Equal([Range(10, 10.5)], Next(2));
        Assert.Equal([Range(10, 10.5)], Previous(60));
        Assert.Equal([Range(0, 2), Range(10, 10.5)], Previous(60, count: 2));

        // A segment that follows the closed ones without a gap is the same run.
        SegmentId following = Id(2);
        _index.Opened(following, 100);
        _index.Grown(following, 2_000, Minute / 2, new KeyframeEntry(0, 100));
        Assert.Equal([Range(0.5, 2.5)], Next(0.5));
    }

    [Fact]
    public void A_run_longer_than_one_read_ends_where_the_read_reached_and_hides_no_gap_past_it()
    {
        int rows = SegmentIndex.FootageRows + 100;
        for (int i = 0; i < rows; i++)
        {
            Record(Id(i));
        }

        // Far past the run, in memory: past what one read reaches, so it is not put after a gap that is not known.
        SegmentId growing = Id(rows + 1_000);
        _index.Opened(growing, 100);
        _index.Grown(growing, 2_000, Minute, new KeyframeEntry(0, 100));

        Assert.Equal([Range(0, SegmentIndex.FootageRows)], Next(-1, count: 2));
        Assert.Equal([Range(rows + 1_000, rows + 1_001)], Next(rows));

        // Back from the end of the run: its end is exact, its start as far back as the read reached.
        Assert.Equal([Range(rows - SegmentIndex.FootageRows, rows)], Previous(rows + 1, count: 2));
    }

    [Fact]
    public void A_lookup_from_far_back_reads_the_rows_near_the_moment_and_not_the_rows_up_to_now()
    {
        // Two runs a month apart: next from before the first does not read through the second.
        Record(0, 1);
        Record(Id(TimeSpan.FromDays(30).TotalMinutes));

        Assert.Equal([Range(0, 2)], Next(-60));
        Assert.Equal([Range(0, 2), Range(TimeSpan.FromDays(30).TotalMinutes, TimeSpan.FromDays(30).TotalMinutes + 1)], Next(-60, count: 2));
    }

    [Fact]
    public void Overlapping_segments_of_one_stream_widen_both_ends_and_the_extent_takes_the_largest_end()
    {
        // A clock step at a reconnect: a segment starts before the one before it ended.
        Record(Id(0), ticks: 3 * Minute);
        Record(Id(1));

        Assert.Equal([Range(0, 3)], Previous(60));
        Assert.Equal([Range(0, 3)], Next(-1));
        Assert.Equal(new FootageExtent(StreamRole.Sub, T0, T0.AddMinutes(3)), Assert.Single(_index.Extent("gate")));
    }

    [Fact]
    public void Extent_is_the_oldest_start_and_the_newest_end_of_each_stream()
    {
        Assert.Empty(_index.Extent("gate"));

        Record(Id(5, stream: StreamRole.Main));
        Record(Id(0, stream: StreamRole.Sub));
        Record(Id(1, stream: StreamRole.Sub));
        Record(Id(20, stream: StreamRole.Sub));
        Record(Id(100, camera: "yard", stream: StreamRole.Sub));

        Assert.Equal(
            [new FootageExtent(StreamRole.Main, T0.AddMinutes(5), T0.AddMinutes(6)), new FootageExtent(StreamRole.Sub, T0, T0.AddMinutes(21))],
            _index.Extent("gate"));

        // The segment being written moves the newest end as it grows; an empty one does not count.
        SegmentId growing = Id(30, stream: StreamRole.Main);
        _index.Opened(growing, 100);
        Assert.Equal(T0.AddMinutes(6), _index.Extent("gate")[0].Newest);
        _index.Grown(growing, 2_000, Minute / 2, new KeyframeEntry(0, 100));
        Assert.Equal(new FootageExtent(StreamRole.Main, T0.AddMinutes(5), T0.AddMinutes(30.5)), _index.Extent("gate")[0]);
    }
}
