using Bullseye.Control.Domain.Search;

namespace Bullseye.Tests.Unit.Control;

public class FootageDayBucketsTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    [Fact]
    public void A_day_when_the_clocks_go_back_is_twenty_five_hours()
    {
        IReadOnlyList<DateTimeOffset> b = FootageDayBuckets.Boundaries(new DateOnly(2026, 10, 25), new DateOnly(2026, 10, 25), Berlin);
        Assert.Equal(TimeSpan.FromHours(25), b[1] - b[0]);
        Assert.Equal(new DateTimeOffset(2026, 10, 24, 22, 0, 0, TimeSpan.Zero), b[0]);
    }

    [Fact]
    public void A_day_when_the_clocks_go_forward_is_twenty_three_hours()
    {
        IReadOnlyList<DateTimeOffset> b = FootageDayBuckets.Boundaries(new DateOnly(2026, 3, 29), new DateOnly(2026, 3, 29), Berlin);
        Assert.Equal(TimeSpan.FromHours(23), b[1] - b[0]);
        Assert.Equal(new DateTimeOffset(2026, 3, 28, 23, 0, 0, TimeSpan.Zero), b[0]);
    }

    [Fact]
    public void Days_follow_each_other_without_a_gap_and_only_the_change_day_is_longer()
    {
        IReadOnlyList<DateTimeOffset> b = FootageDayBuckets.Boundaries(new DateOnly(2026, 10, 23), new DateOnly(2026, 10, 26), Berlin);

        Assert.Equal(5, b.Count);
        Assert.Equal([TimeSpan.FromHours(24), TimeSpan.FromHours(24), TimeSpan.FromHours(25), TimeSpan.FromHours(24)], [.. b.Zip(b.Skip(1), (a, c) => c - a)]);
    }

    [Fact]
    public void Thirty_one_days_give_thirty_two_boundaries()
    {
        IReadOnlyList<DateTimeOffset> b = FootageDayBuckets.Boundaries(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), TimeZoneInfo.Utc);

        Assert.Equal(32, b.Count);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero), b[^1]);
    }

    [Fact]
    public void A_date_the_zone_skips_entirely_has_no_day_and_no_two_boundaries_are_equal()
    {
        // Samoa moved across the date line and had no 2011-12-30: two boundaries would be equal.
        TimeZoneInfo apia = TimeZoneInfo.FindSystemTimeZoneById("Pacific/Apia");

        IReadOnlyList<FootageDayBucket> days = FootageDayBuckets.Days(new DateOnly(2011, 12, 29), new DateOnly(2011, 12, 31), apia);
        IReadOnlyList<DateTimeOffset> b = FootageDayBuckets.Boundaries(new DateOnly(2011, 12, 29), new DateOnly(2011, 12, 31), apia);

        // Which of the three dates the runtime's zone data drops may differ between platforms; that one is dropped is what counts.
        Assert.Equal(2, days.Count);
        Assert.Equal(days[0].End, days[1].Start);
        Assert.Equal(3, b.Count);
        Assert.Equal(b.Count, b.Distinct().Count());
        Assert.Equal(b, [days[0].Start, days[0].End, days[1].End]);
    }

    [Fact]
    public void More_than_thirty_one_days_are_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => FootageDayBuckets.Boundaries(new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 1), TimeZoneInfo.Utc));
    }

    [Fact]
    public void A_last_day_before_the_first_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => FootageDayBuckets.Boundaries(new DateOnly(2026, 10, 2), new DateOnly(2026, 10, 1), TimeZoneInfo.Utc));
    }
}
