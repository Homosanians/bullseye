using Bullseye.Media.Domain;
using Bullseye.Media.Storage;

namespace Bullseye.Tests.Unit.Storage;

/// <summary>The footage of a stream per bucket of time (Phase 1c, D9): one pass over the rows, joined and cut as coverage is.</summary>
public sealed class SegmentIndexDaysTests : IDisposable
{
    private const long Minute = 60L * MediaTime.ClockRate;
    private static readonly DateTimeOffset Midnight = new(2026, 10, 12, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Join = TimeSpan.FromSeconds(1);

    private readonly TempDirectory _directory = new();
    private readonly SegmentIndex _index;

    public SegmentIndexDaysTests()
    {
        _index = SegmentIndex.OpenOrRebuild(Path.Combine(_directory.Path, SegmentIndex.FileName), new InMemorySegmentStore(), TimeProvider.System, out _);
    }

    public void Dispose()
    {
        _index.Dispose();
        _directory.Dispose();
    }

    private static DateTimeOffset[] Days(int count) => [.. Enumerable.Range(0, count + 1).Select(day => Midnight.AddDays(day))];

    private void Record(DateTimeOffset start, long ticks = Minute)
    {
        var id = new SegmentId("gate", StreamRole.Sub, start);
        _index.Opened(id, 100);
        _index.Grown(id, 1_000, ticks, new KeyframeEntry(0, 100));
        _index.Closed(id);
    }

    private DayStream One() => _index.Days("gate", StreamRole.Sub, Days(1), Join)[0];

    [Fact]
    public void A_full_day_of_one_minute_segments_is_recorded_for_the_whole_day_with_no_hole()
    {
        for (int minute = 0; minute < 1_440; minute++)
        {
            Record(Midnight.AddMinutes(minute));
        }

        Assert.Equal(new DayStream(StreamRole.Sub, 86_400_000, 0, 0, Midnight, Midnight.AddDays(1)), One());
    }

    [Fact]
    public void A_gap_of_three_minutes_is_one_hole_and_three_minutes_less()
    {
        for (int minute = 0; minute < 100; minute++)
        {
            if (minute is < 50 or > 52)
            {
                Record(Midnight.AddMinutes(minute));
            }
        }

        DayStream day = One();

        Assert.Equal((97 * 60_000L, 1), (day.RecordedMs, day.Holes));
        Assert.Equal((Midnight, Midnight.AddMinutes(100)), (day.First, day.Last));
    }

    [Fact]
    public void A_gap_of_half_a_second_is_joined_and_is_not_a_hole()
    {
        Record(Midnight, Minute - (MediaTime.ClockRate / 2));
        Record(Midnight.AddMinutes(1));

        DayStream day = One();

        Assert.Equal((120_000L, 0), (day.RecordedMs, day.Holes));
    }

    [Fact]
    public void A_segment_across_midnight_counts_in_both_days()
    {
        Record(Midnight.AddDays(1).AddSeconds(-30));

        IReadOnlyList<DayStream> days = _index.Days("gate", StreamRole.Sub, Days(2), Join);

        Assert.Equal(new DayStream(StreamRole.Sub, 30_000, 0, 0, Midnight.AddDays(1).AddSeconds(-30), Midnight.AddDays(1)), days[0]);
        Assert.Equal(new DayStream(StreamRole.Sub, 30_000, 0, 0, Midnight.AddDays(1), Midnight.AddDays(1).AddSeconds(30)), days[1]);
    }

    [Fact]
    public void A_drop_is_counted_as_dropped_and_not_as_recorded()
    {
        for (int minute = 0; minute < 10; minute++)
        {
            Record(Midnight.AddMinutes(minute));
        }

        _index.Dropped(new DropRange("gate", StreamRole.Sub, Midnight.AddMinutes(4), Midnight.AddMinutes(5), DropCause.WriterBehind));
        _index.Dropped(new DropRange("gate", StreamRole.Main, Midnight.AddMinutes(1), Midnight.AddMinutes(2), DropCause.WriterBehind));

        DayStream day = One();

        Assert.Equal((9 * 60_000L, 60_000L, 1), (day.RecordedMs, day.DroppedMs, day.Holes));
    }

    [Fact]
    public void The_segment_being_written_counts_with_the_footage_it_holds()
    {
        Record(Midnight);
        var open = new SegmentId("gate", StreamRole.Sub, Midnight.AddMinutes(1));
        _index.Opened(open, 100);
        _index.Grown(open, 1_000, 30 * MediaTime.ClockRate, new KeyframeEntry(0, 100));

        DayStream day = One();

        Assert.Equal((90_000L, 0, Midnight, Midnight.AddSeconds(90)), (day.RecordedMs, day.Holes, day.First, day.Last));
    }

    [Fact]
    public void A_stall_is_a_hole_and_not_a_drop()
    {
        for (int minute = 0; minute < 10; minute++)
        {
            Record(Midnight.AddMinutes(minute));
        }

        _index.Dropped(new DropRange("gate", StreamRole.Sub, Midnight.AddMinutes(4), Midnight.AddMinutes(5), DropCause.Stall));

        DayStream day = One();

        Assert.Equal((9 * 60_000L, 0L, 1), (day.RecordedMs, day.DroppedMs, day.Holes));
    }

    [Fact]
    public void A_day_without_footage_has_zero_and_no_first_or_last()
    {
        Record(Midnight.AddDays(2));

        IReadOnlyList<DayStream> days = _index.Days("gate", StreamRole.Sub, Days(3), Join);

        Assert.Equal(new DayStream(StreamRole.Sub, 0, 0, 0, null, null), days[0]);
        Assert.Equal(new DayStream(StreamRole.Sub, 0, 0, 0, null, null), days[1]);
        Assert.Equal(60_000, days[2].RecordedMs);
    }

    [Fact]
    public void A_hole_counts_in_the_day_where_it_starts_even_when_the_footage_after_it_is_in_the_next_day()
    {
        Record(Midnight.AddHours(23));
        Record(Midnight.AddDays(1).AddHours(1));
        Record(Midnight.AddDays(1).AddHours(2));

        IReadOnlyList<DayStream> days = _index.Days("gate", StreamRole.Sub, Days(2), Join);

        Assert.Equal((1, 1), (days[0].Holes, days[1].Holes));
    }

    [Fact]
    public void A_hole_that_starts_at_midnight_is_not_counted_in_the_day_it_opens()
    {
        Record(Midnight.AddDays(1).AddMinutes(-1));
        Record(Midnight.AddDays(1).AddHours(2));

        IReadOnlyList<DayStream> days = _index.Days("gate", StreamRole.Sub, Days(2), Join);

        Assert.Equal((0, 0), (days[0].Holes, days[1].Holes));
    }

    [Fact]
    public void Footage_days_read_only_the_rows_of_the_range()
    {
        for (int slot = 0; slot < 3 * 144; slot++)
        {
            Record(Midnight.AddMinutes(slot * 10));
        }

        IReadOnlyList<DayStream> days = _index.Days("gate", StreamRole.Sub, [Midnight.AddDays(1), Midnight.AddDays(2)], Join);

        Assert.Equal(144, _index.LastDaysRows);
        Assert.Equal(144 * 60_000L, days[0].RecordedMs);
    }

    [Fact]
    public void Boundaries_that_are_few_or_not_ascending_are_refused()
    {
        Assert.Throws<ArgumentException>(() => _index.Days("gate", StreamRole.Sub, [Midnight], Join));
        Assert.Throws<ArgumentException>(() => _index.Days("gate", StreamRole.Sub, [Midnight, Midnight], Join));
        Assert.Throws<ArgumentException>(() => _index.Days("gate", StreamRole.Sub, [Midnight, Midnight.AddDays(1), Midnight.AddDays(1)], Join));
    }
}
