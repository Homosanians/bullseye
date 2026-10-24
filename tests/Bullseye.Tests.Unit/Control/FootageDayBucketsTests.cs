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
