using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Notifications;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>The delivery settings' rules, pure: each level's channels, quiet hours and pause all; critical always goes.</summary>
public sealed class DeliverySettingsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 9, 3, 0, 0, TimeSpan.Zero);

    private static WeekSchedule Hours(Func<int, int, bool> quiet)
    {
        Assert.True(WeekSchedule.TryParse(
            [.. Enumerable.Range(0, 7).Select(day => new string([.. Enumerable.Range(0, 24).Select(hour => quiet(day, hour) ? '1' : '0')]))],
            out WeekSchedule? hours));
        return hours;
    }

    private static readonly WeekSchedule Always = Hours((_, _) => true);

    [Fact]
    public void The_defaults_send_every_level_by_every_channel_as_usual()
    {
        foreach (NoticeLevel level in DeliverySettings.Levels)
        {
            Assert.True(DeliverySettings.Default.Delivers(level, "push"));
            Assert.True(DeliverySettings.Default.Delivers(level, "email"));
            Assert.True(DeliverySettings.Default.Delivers(level, "app"));
            Assert.Equal(NoticeDelivery.Sent, DeliverySettings.Default.Decide(level, Now, null, TimeZoneInfo.Utc));
        }
    }

    [Fact]
    public void A_channel_turned_off_for_a_level_is_off_for_that_level_only()
    {
        var settings = DeliverySettings.Default with { Off = new Dictionary<NoticeLevel, IReadOnlySet<string>> { [NoticeLevel.Normal] = new HashSet<string> { "email" } } };

        Assert.False(settings.Delivers(NoticeLevel.Normal, "email"));
        Assert.True(settings.Delivers(NoticeLevel.Normal, "push"));
        Assert.True(settings.Delivers(NoticeLevel.Important, "email"));
    }

    [Theory]
    [InlineData(NoticeLevel.Normal, NoticeDelivery.Held)]
    [InlineData(NoticeLevel.Important, NoticeDelivery.Silent)]
    [InlineData(NoticeLevel.Critical, NoticeDelivery.Sent)]
    public void Quiet_hours_hold_normal_silence_important_and_pass_critical(NoticeLevel level, NoticeDelivery expected) =>
        Assert.Equal(expected, (DeliverySettings.Default with { QuietHours = Always }).Decide(level, Now, null, TimeZoneInfo.Utc));

    [Theory]
    [InlineData(NoticeLevel.Normal, NoticeDelivery.Paused)]
    [InlineData(NoticeLevel.Important, NoticeDelivery.Paused)]
    [InlineData(NoticeLevel.Critical, NoticeDelivery.Sent)]
    public void A_pause_holds_all_but_critical_even_in_quiet_hours(NoticeLevel level, NoticeDelivery expected) =>
        Assert.Equal(expected, (DeliverySettings.Default with { QuietHours = Always, PausedUntil = Now.AddMinutes(1) }).Decide(level, Now, null, TimeZoneInfo.Utc));

    [Fact]
    public void A_pause_ends_at_its_moment()
    {
        var settings = DeliverySettings.Default with { PausedUntil = Now };

        Assert.Equal(NoticeDelivery.Sent, settings.Decide(NoticeLevel.Normal, Now, null, TimeZoneInfo.Utc));
    }

    [Fact]
    public void Quiet_hours_are_read_on_the_users_zone_or_else_the_boxs()
    {
        // Monday 03:00 UTC is Monday 04:00 in Berlin (winter). Quiet only from 04:00 to 05:00 on Mondays.
        var settings = DeliverySettings.Default with { QuietHours = Hours((day, hour) => day == 0 && hour == 4) };
        TimeZoneInfo berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

        Assert.Equal(NoticeDelivery.Held, settings.Decide(NoticeLevel.Normal, Now, berlin, TimeZoneInfo.Utc));
        Assert.Equal(NoticeDelivery.Sent, settings.Decide(NoticeLevel.Normal, Now, null, TimeZoneInfo.Utc));
        Assert.Equal(NoticeDelivery.Held, settings.Decide(NoticeLevel.Normal, Now, null, berlin));
    }

    [Fact]
    public void The_subscriptions_quiet_hours_become_one_set_the_strictest_when_they_differ()
    {
        WeekSchedule nights = Hours((_, hour) => hour < 6);
        WeekSchedule evenings = Hours((_, hour) => hour >= 22);

        Assert.Equal((null, false), DeliverySettings.QuietOf([null, null]));
        (WeekSchedule? one, bool oneMerged) = DeliverySettings.QuietOf([null, nights]);
        Assert.Equal(nights.Days, one!.Days);
        Assert.False(oneMerged);
        (WeekSchedule? same, bool sameMerged) = DeliverySettings.QuietOf([nights, Hours((_, hour) => hour < 6)]);
        Assert.Equal(nights.Days, same!.Days);
        Assert.False(sameMerged);

        (WeekSchedule? both, bool merged) = DeliverySettings.QuietOf([nights, evenings, null]);
        Assert.True(merged);
        Assert.Equal(Hours((_, hour) => hour < 6 || hour >= 22).Days, both!.Days);
    }
}
