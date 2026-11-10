using Bullseye.Control.Domain.Search;

namespace Bullseye.Tests.Unit.Control;

public sealed class TimeOfDayWindowTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private static TimeOfDayWindow Window(string from, string to)
    {
        Assert.True(TimeOfDayWindow.TryParse(from, to, out TimeOfDayWindow? window, out _));
        return window!;
    }

    /// <summary>An instant given as Berlin's wall clock with its offset, as a person reads it.</summary>
    private static DateTimeOffset At(string local) => DateTimeOffset.Parse(local, System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    // 20:00 to 02:30 crosses midnight: late evening and small hours are in, the afternoon is not.
    [InlineData("2026-11-05T21:00:00+01:00", "2026-11-05T21:00:10+01:00", true)]
    [InlineData("2026-11-06T01:59:00+01:00", "2026-11-06T02:00:00+01:00", true)]
    [InlineData("2026-11-06T02:30:00+01:00", "2026-11-06T02:40:00+01:00", false)]
    [InlineData("2026-11-06T14:00:00+01:00", "2026-11-06T14:05:00+01:00", false)]
    [InlineData("2026-11-06T19:59:59+01:00", "2026-11-06T19:59:59+01:00", false)]
    [InlineData("2026-11-06T20:00:00+01:00", "2026-11-06T20:00:00+01:00", true)]
    // Started before the window and still going in it: it overlaps.
    [InlineData("2026-11-06T19:50:00+01:00", "2026-11-06T20:05:00+01:00", true)]
    // Ended just as the window opened: the end counts, as a range's start does.
    [InlineData("2026-11-06T19:00:00+01:00", "2026-11-06T20:00:00+01:00", true)]
    public void A_window_across_midnight_takes_what_overlaps_it(string start, string end, bool expected) =>
        Assert.Equal(expected, Window("20:00", "02:30").Overlaps(At(start), At(end), Berlin));

    [Fact]
    public void A_window_within_a_day_and_an_event_longer_than_a_day()
    {
        TimeOfDayWindow lunch = Window("12:00", "13:00");
        Assert.True(lunch.Overlaps(At("2026-11-06T12:30:00+01:00"), At("2026-11-06T12:31:00+01:00"), Berlin));
        Assert.False(lunch.Overlaps(At("2026-11-06T13:00:00+01:00"), At("2026-11-06T13:30:00+01:00"), Berlin));
        Assert.False(lunch.Overlaps(At("2026-11-06T13:01:00+01:00"), At("2026-11-07T11:59:00+01:00"), Berlin));
        Assert.True(lunch.Overlaps(At("2026-11-06T13:01:00+01:00"), At("2026-11-08T09:00:00+01:00"), Berlin));
    }

    [Fact]
    public void On_the_day_the_clocks_go_forward_the_window_is_read_on_the_wall_clock()
    {
        // 29 March 2026: 02:00 becomes 03:00 in Berlin. 01:00 to 04:00 is two hours of real time that day.
        TimeOfDayWindow night = Window("01:00", "04:00");
        Assert.True(night.Overlaps(At("2026-03-29T03:30:00+02:00"), At("2026-03-29T03:31:00+02:00"), Berlin));
        Assert.False(night.Overlaps(At("2026-03-29T04:00:00+02:00"), At("2026-03-29T04:10:00+02:00"), Berlin));
        Assert.True(night.Overlaps(At("2026-03-29T01:00:00+01:00"), At("2026-03-29T01:00:00+01:00"), Berlin));

        // A window that starts in the skipped hour starts where the clocks land: 03:00.
        TimeOfDayWindow skipped = Window("02:30", "05:00");
        Assert.True(skipped.Overlaps(At("2026-03-29T03:00:00+02:00"), At("2026-03-29T03:00:00+02:00"), Berlin));
        Assert.False(skipped.Overlaps(At("2026-03-29T01:59:00+01:00"), At("2026-03-29T01:59:30+01:00"), Berlin));
    }

    [Fact]
    public void On_the_day_the_clocks_go_back_the_repeated_hour_is_in_both_times()
    {
        // 25 October 2026: 03:00 becomes 02:00 again. 02:00 to 02:30 holds both passes of that half hour.
        TimeOfDayWindow repeated = Window("02:00", "02:30");
        Assert.True(repeated.Overlaps(At("2026-10-25T02:10:00+02:00"), At("2026-10-25T02:11:00+02:00"), Berlin));
        Assert.True(repeated.Overlaps(At("2026-10-25T02:10:00+01:00"), At("2026-10-25T02:11:00+01:00"), Berlin));
        Assert.False(repeated.Overlaps(At("2026-10-25T02:40:00+01:00"), At("2026-10-25T02:50:00+01:00"), Berlin));
    }

    [Theory]
    [InlineData("20:00", null, "timeOfDayTo")]
    [InlineData(null, "02:30", "timeOfDayFrom")]
    [InlineData("8pm", "02:30", "timeOfDayFrom")]
    [InlineData("20:00", "24:00", "timeOfDayTo")]
    [InlineData("20:00", "20:00", "timeOfDayTo")]
    public void A_window_needs_two_different_times_of_day(string? from, string? to, string field)
    {
        Assert.False(TimeOfDayWindow.TryParse(from, to, out _, out string? refused));
        Assert.Equal(field, refused);
    }

    [Fact]
    public void No_times_is_no_window()
    {
        Assert.True(TimeOfDayWindow.TryParse(null, null, out TimeOfDayWindow? window, out _));
        Assert.Null(window);
    }
}
