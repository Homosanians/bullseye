using Bullseye.Control.Domain.Time;

namespace Bullseye.Tests.Unit.Control;

public class PosixZoneTests
{
    private static readonly DateTimeOffset Autumn = new(2026, 10, 24, 12, 0, 0, TimeSpan.Zero);

    private static (string Value, bool IsRule) Of(string id, DateTimeOffset? now = null) =>
        PosixZone.For(TimeZoneInfo.FindSystemTimeZoneById(id), now ?? Autumn);

    [Fact]
    public void Berlin_gives_CET_minus_1_CEST_with_the_last_sunday_rules()
    {
        Assert.Equal(("CET-1CEST,M3.5.0,M10.5.0/3", true), Of("Europe/Berlin"));
    }

    [Fact]
    public void New_York_gives_EST5EDT_with_the_second_sunday_and_first_sunday_rules()
    {
        Assert.Equal(("EST5EDT,M3.2.0,M11.1.0", true), Of("America/New_York"));
    }

    [Fact]
    public void Sydney_gives_a_southern_hemisphere_rule_whose_dst_begins_in_october()
    {
        Assert.Equal(("AEST-10AEDT,M10.1.0,M4.1.0/3", true), Of("Australia/Sydney"));
    }

    [Fact]
    public void Kolkata_gives_a_half_hour_offset_without_daylight_saving()
    {
        Assert.Equal(("IST-5:30", true), Of("Asia/Kolkata"));
    }

    [Fact]
    public void A_zone_not_in_the_name_table_gets_the_numeric_form()
    {
        Assert.Equal(("<+0545>-5:45", true), Of("Asia/Kathmandu"));
    }

    [Fact]
    public void UTC_gives_UTC0()
    {
        Assert.Equal(("UTC0", true), PosixZone.For(TimeZoneInfo.Utc, Autumn));
    }

    [Fact]
    public void A_zone_west_of_greenwich_with_no_table_name_has_a_negative_sign_in_the_abbreviation_and_a_positive_offset()
    {
        Assert.Equal(("<-03>3", true), Of("America/Sao_Paulo"));
    }

    [Fact]
    public void A_zone_that_cannot_be_said_as_a_rule_gives_a_fixed_offset_and_says_so()
    {
        // Daylight saving on the 15th of March and the 20th of October, whatever the weekday: no "Mm.w.d" says that every year.
        TimeZoneInfo.TransitionTime begins = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 15);
        TimeZoneInfo.TransitionTime ends = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 20);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1), begins, ends);
        TimeZoneInfo zone = TimeZoneInfo.CreateCustomTimeZone("Test/Fixed-Date", TimeSpan.FromHours(3), "Test", "Test standard", "Test daylight", [rule]);

        (string value, bool isRule) = PosixZone.For(zone, new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.False(isRule);
        Assert.Equal("UTC-4", value);
    }

    [Fact]
    public void The_string_is_the_one_in_force_now_across_a_daylight_saving_change()
    {
        // Europe/Berlin changes at 01:00 UTC on 29 March 2026; America/New_York at 07:00 UTC on 8 March; Australia/Sydney at 16:00 UTC on 3 October 2026.
        (string zone, DateTimeOffset change)[] changes =
        [
            ("Europe/Berlin", new DateTimeOffset(2026, 3, 29, 1, 0, 0, TimeSpan.Zero)),
            ("America/New_York", new DateTimeOffset(2026, 3, 8, 7, 0, 0, TimeSpan.Zero)),
            ("Australia/Sydney", new DateTimeOffset(2026, 10, 3, 16, 0, 0, TimeSpan.Zero)),
            ("Europe/Berlin", new DateTimeOffset(2026, 10, 25, 1, 0, 0, TimeSpan.Zero)),
        ];

        foreach ((string zone, DateTimeOffset change) in changes)
        {
            Assert.Equal(Of(zone, change.AddMinutes(-1)), Of(zone, change.AddMinutes(1)));
        }
    }

    [Theory]
    [InlineData("Europe/Berlin", 12, 31)]
    [InlineData("Europe/Berlin", 1, 1)]
    [InlineData("Australia/Sydney", 12, 31)]
    [InlineData("Australia/Sydney", 1, 1)]
    public void The_string_is_the_same_on_either_side_of_new_year_in_both_hemispheres(string zone, int month, int day)
    {
        Assert.Equal(Of(zone, new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero)).Value, Of(zone, new DateTimeOffset(2026, month, day, 12, 0, 0, TimeSpan.Zero)).Value);
    }

    [Fact]
    public void A_fixed_offset_uses_the_sign_of_posix()
    {
        Assert.Equal("UTC-3", PosixZone.FixedOffset(TimeSpan.FromHours(3)));
        Assert.Equal("UTC3", PosixZone.FixedOffset(TimeSpan.FromHours(-3)));
        Assert.Equal("UTC-5:30", PosixZone.FixedOffset(new TimeSpan(5, 30, 0)));
        Assert.Equal("UTC3:30", PosixZone.FixedOffset(-new TimeSpan(3, 30, 0)));
        Assert.Equal("UTC0", PosixZone.FixedOffset(TimeSpan.Zero));
    }
}
