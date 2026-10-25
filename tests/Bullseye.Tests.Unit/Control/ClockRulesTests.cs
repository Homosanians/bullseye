using Bullseye.Control.Domain.Time;

namespace Bullseye.Tests.Unit.Control;

public class ClockRulesTests
{
    private static readonly DateTimeOffset Noon = new(2026, 10, 24, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_offset_takes_the_round_trip_off_by_using_the_midpoint()
    {
        // The camera reads 12:00:10; the request left at 12:00:00 and the answer came at 12:00:02, so the camera read its clock at about 12:00:01.
        TimeSpan offset = ClockRules.Offset(Noon.AddSeconds(10), Noon, Noon.AddSeconds(2));

        Assert.Equal(TimeSpan.FromSeconds(9), offset);
    }

    [Fact]
    public void The_offset_is_rounded_to_a_hundred_milliseconds()
    {
        TimeSpan offset = ClockRules.Offset(Noon.AddMilliseconds(12_340), Noon, Noon);

        Assert.Equal(TimeSpan.FromMilliseconds(12_300), offset);
    }

    [Fact]
    public void An_offset_of_exactly_five_seconds_is_in_sync_and_one_hundred_milliseconds_more_is_drifting()
    {
        Assert.Equal(ClockState.InSync, ClockRules.Classify(TimeSpan.FromSeconds(5)));
        Assert.Equal(ClockState.InSync, ClockRules.Classify(TimeSpan.FromSeconds(-5)));
        Assert.Equal(ClockState.Drifting, ClockRules.Classify(TimeSpan.FromMilliseconds(5_100)));
        Assert.Equal(ClockState.Drifting, ClockRules.Classify(TimeSpan.FromMilliseconds(-5_100)));
    }

    [Fact]
    public void An_event_time_is_the_cameras_time_minus_the_offset()
    {
        DateTimeOffset corrected = ClockRules.CorrectEventTime(Noon.AddSeconds(12), TimeSpan.FromSeconds(12), Noon) ?? default;

        Assert.Equal(Noon, corrected);
    }

    [Fact]
    public void An_event_with_an_unknown_offset_or_a_time_a_day_away_is_dated_by_its_arrival()
    {
        Assert.Null(ClockRules.CorrectEventTime(Noon, offset: null, Noon));
        Assert.Null(ClockRules.CorrectEventTime(Noon.AddDays(-1).AddSeconds(-1), TimeSpan.Zero, Noon));
        Assert.Null(ClockRules.CorrectEventTime(Noon.AddDays(2), TimeSpan.Zero, Noon));
        Assert.Equal(Noon.AddDays(-1), ClockRules.CorrectEventTime(Noon.AddDays(-1), TimeSpan.Zero, Noon));
    }
}
