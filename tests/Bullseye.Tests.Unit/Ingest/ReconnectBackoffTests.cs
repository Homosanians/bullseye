using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Unit.Ingest;

public class ReconnectBackoffTests
{
    private static double[] Take(ReconnectBackoff backoff, int count) =>
        [.. Enumerable.Range(0, count).Select(_ => backoff.Next().TotalSeconds)];

    [Fact]
    public void Starts_at_one_second_doubles_and_stops_at_the_cap()
    {
        var backoff = new ReconnectBackoff(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5));

        Assert.Equal([1, 2, 4, 5, 5, 5], Take(backoff, 6));
    }

    [Fact]
    public void Reset_starts_the_sequence_over()
    {
        var backoff = new ReconnectBackoff(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5));
        Take(backoff, 5);

        backoff.Reset();

        Assert.Equal([1, 2, 4, 5], Take(backoff, 4));
    }

    [Fact]
    public void A_start_above_the_cap_is_held_to_the_cap()
    {
        var backoff = new ReconnectBackoff(TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(5));

        Assert.Equal([5, 5], Take(backoff, 2));
    }

    [Fact]
    public void It_never_overflows_however_long_the_camera_is_away()
    {
        var backoff = new ReconnectBackoff(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5));

        Assert.Equal(5, Take(backoff, 10_000)[^1]);
    }

    [Fact]
    public void A_start_of_zero_or_less_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ReconnectBackoff(TimeSpan.Zero, TimeSpan.FromSeconds(5)));
    }
}

public class KeepAliveTests
{
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(20);

    [Theory]
    [InlineData(60, 20)] // a long session timeout: the configured interval stands
    [InlineData(40, 20)]
    [InlineData(30, 15)] // half the camera's timeout once that is shorter
    [InlineData(10, 5)]
    [InlineData(2, 1)]
    [InlineData(1, 1)] // never faster than once a second
    [InlineData(0, 20)] // the camera gave no timeout
    public void The_interval_is_half_the_session_timeout_but_never_longer_than_configured(int sessionTimeoutSeconds, int expectedSeconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), KeepAlive.IntervalFor(Longest, sessionTimeoutSeconds));
    }

    [Theory]
    [InlineData("12345678;timeout=10", 10)]
    [InlineData("12345678; timeout=10", 10)] // a space after the semicolon, as several cameras send it
    [InlineData("12345678 ; Timeout = 30 ", 30)]
    [InlineData("12345678;foo=bar;timeout=7", 7)]
    [InlineData("12345678", null)]
    [InlineData("12345678;timeout=", null)]
    [InlineData("12345678;timeout=soon", null)]
    [InlineData("12345678;timeout=0", null)]
    [InlineData("12345678;timeout=-5", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void The_session_timeout_is_read_from_the_session_header(string? header, int? expected)
    {
        Assert.Equal(expected, KeepAlive.SessionTimeoutSeconds(header));
    }

    [Fact]
    public void A_camera_that_names_no_timeout_gets_the_protocol_default_of_a_minute()
    {
        Assert.Equal(60, KeepAlive.DefaultSessionTimeoutSeconds);
        Assert.Equal(Longest, KeepAlive.IntervalFor(Longest, KeepAlive.DefaultSessionTimeoutSeconds));
    }
}
