using Bullseye.Control.Host.Time;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>A camera clock's offset in words, as the server's alerts say it and the web panel says it (web: clockWords.ts).</summary>
public sealed class ClockWordsTests
{
    [Theory]
    [InlineData(1, "1 second")]
    [InlineData(12, "12 seconds")]
    [InlineData(-6, "6 seconds")]
    [InlineData(119, "119 seconds")]
    [InlineData(120, "2 minutes")]
    [InlineData(7199, "119 minutes")]
    [InlineData(7200, "2 hours")]
    [InlineData(47 * 3600, "47 hours")]
    [InlineData(48 * 3600, "2 days")]
    [InlineData(365 * 86400, "365 days")]
    public void An_offset_is_said_in_the_largest_plain_unit(long seconds, string expected)
    {
        Assert.Equal(expected, ClockWords.Amount(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void An_offset_over_a_year_means_the_clock_is_not_set()
    {
        Assert.False(ClockWords.IsNotSet(TimeSpan.FromDays(365)));
        Assert.True(ClockWords.IsNotSet(TimeSpan.FromDays(366)));
        Assert.True(ClockWords.IsNotSet(TimeSpan.FromDays(-366)));
    }

    [Fact]
    public void A_clock_that_lost_its_time_says_the_date_it_reads()
    {
        // A camera with no clock battery after a restart: the owner's reading, 1795305541 s behind.
        DateTimeOffset measured = DateTimeOffset.FromUnixTimeSeconds(1795305541 + 42);
        TimeSpan offset = TimeSpan.FromSeconds(-1795305541);

        Assert.True(ClockWords.IsNotSet(offset));
        Assert.Equal("not set (it reads 1 January 1970)", ClockWords.NotSet(offset, measured));
        Assert.Equal("not set", ClockWords.NotSet(offset, null));
    }

    [Fact]
    public void The_drift_alert_says_a_plain_offset_or_that_the_clock_is_not_set_with_the_hint()
    {
        DateTimeOffset measured = DateTimeOffset.FromUnixTimeSeconds(1795305541 + 42);

        Assert.Equal(
            "The clock of Gate is 3 hours ahead of the server's. Set the camera's clock from its panel.",
            ClockWords.DriftAlert("Gate", TimeSpan.FromHours(3), measured));
        string notSet = ClockWords.DriftAlert("Gate", TimeSpan.FromSeconds(-1795305541), measured);
        Assert.Equal($"The clock of Gate is not set (it reads 1 January 1970). {ClockProblems.ClockResetsHint}", notSet);
        Assert.DoesNotContain("1795305541", notSet, StringComparison.Ordinal);
        Assert.DoesNotContain("·", ClockProblems.ClockResetsHint, StringComparison.Ordinal);
    }
}
