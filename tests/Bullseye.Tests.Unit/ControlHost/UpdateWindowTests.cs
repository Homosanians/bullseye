using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Updates;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The automatic update's window and what it may install (release plumbing, Task 10; spec D2-e): the window is one hour from
/// <c>updates.window</c> on the server's wall clock (<c>time.zone</c>), and the schedule installs only a one-click release of the chosen
/// channel that this server never rolled back. An interrupted update changed nothing, so its version may be tried again.
/// </summary>
public sealed class UpdateWindowTests
{
    private static readonly TimeOnly Three = new(3, 0);

    // Like central Europe: +1, and +2 from the last Sunday of March at 02:00 to the last Sunday of October at 03:00. A zone of its own, so
    // the test is the same on every machine (2027: 28 March and 31 October).
    private static readonly TimeZoneInfo Dst = TimeZoneInfo.CreateCustomTimeZone(
        "Test/Dst",
        TimeSpan.FromHours(1),
        "Test",
        "Test",
        "Test summer",
        [
            TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
                DateTime.MinValue.Date,
                DateTime.MaxValue.Date,
                TimeSpan.FromHours(1),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 5, DayOfWeek.Sunday),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 5, DayOfWeek.Sunday)),
        ]);

    private static DateTimeOffset Utc(int month, int day, int hour, int minute) => new(2027, month, day, hour, minute, 0, TimeSpan.Zero);

    private static UpdateOfferModel Offer(string version = "0.3.0", bool oneClick = true, bool breaking = false) =>
        new(version, "https://github.com/Homosanians/bullseye/releases/tag/v" + version, breaking, oneClick, oneClick ? null : breaking ? "breaking" : "compose");

    private static UpdateOutcome Ended(string state, string to, bool automatic = true) =>
        new("01JDA2B3C4D5E6F7G8H9JKMNPQ", state, "0.2.0", to, automatic, Utc(1, 1, 2, 30));

    [Fact]
    public void OpenForOneHourFromTheStartOnTheServersClock()
    {
        // 10 January: +1, so 03:00 there is 02:00 UTC.
        Assert.False(UpdateWindow.IsOpen(Utc(1, 10, 1, 59), Dst, Three));
        Assert.True(UpdateWindow.IsOpen(Utc(1, 10, 2, 0), Dst, Three));
        Assert.True(UpdateWindow.IsOpen(Utc(1, 10, 2, 59), Dst, Three));
        Assert.False(UpdateWindow.IsOpen(Utc(1, 10, 3, 0), Dst, Three));
        Assert.Equal(Utc(1, 10, 2, 0), UpdateWindow.OpenedAt(Utc(1, 10, 2, 40), Dst, Three));
        Assert.Null(UpdateWindow.OpenedAt(Utc(1, 10, 3, 40), Dst, Three));

        // In summer (+2) the same 03:00 is 01:00 UTC.
        Assert.True(UpdateWindow.IsOpen(Utc(7, 10, 1, 0), Dst, Three));
        Assert.False(UpdateWindow.IsOpen(Utc(7, 10, 2, 0), Dst, Three));
    }

    [Fact]
    public void AWindowStartingBeforeMidnightRunsIntoTheNextDay()
    {
        var late = new TimeOnly(23, 30);

        // 23:30 on 10 January there is 22:30 UTC; 00:15 on the 11th there is 23:15 UTC on the 10th.
        Assert.True(UpdateWindow.IsOpen(Utc(1, 10, 23, 15), Dst, late));
        Assert.Equal(Utc(1, 10, 22, 30), UpdateWindow.OpenedAt(Utc(1, 10, 23, 15), Dst, late));
        Assert.False(UpdateWindow.IsOpen(Utc(1, 10, 23, 30), Dst, late));
    }

    [Fact]
    public void WindowAcrossDstChange()
    {
        var half = new TimeOnly(2, 30);

        // 28 March: 02:00 to 03:00 does not exist there. A window from 02:30 opens when the clock jumps, at 03:00 (+2, 01:00 UTC), for
        // one hour: it is never lost for the day.
        Assert.False(UpdateWindow.IsOpen(Utc(3, 28, 0, 59), Dst, half));
        Assert.True(UpdateWindow.IsOpen(Utc(3, 28, 1, 0), Dst, half));
        Assert.True(UpdateWindow.IsOpen(Utc(3, 28, 1, 59), Dst, half));
        Assert.False(UpdateWindow.IsOpen(Utc(3, 28, 2, 0), Dst, half));

        // 31 October: 02:00 to 03:00 comes twice. The window opens at the first 02:30 (+2, 00:30 UTC) and lasts one hour, so it is
        // closed when 02:30 comes again (+1, 01:30 UTC): one window that night, not two.
        Assert.True(UpdateWindow.IsOpen(Utc(10, 31, 0, 30), Dst, half));
        Assert.True(UpdateWindow.IsOpen(Utc(10, 31, 1, 29), Dst, half));
        Assert.False(UpdateWindow.IsOpen(Utc(10, 31, 1, 45), Dst, half));
        Assert.Equal(Utc(10, 31, 0, 30), UpdateWindow.OpenedAt(Utc(10, 31, 1, 0), Dst, half));
    }

    [Fact]
    public void RolledBackVersionNotRetried()
    {
        Assert.False(UpdateWindow.MayAutoInstall(Offer("0.3.0"), UpdateChannel.Stable, [Ended("rolled-back", "0.3.0")]));

        // Rolled back after an admin asked for it counts the same: the version did not record on this server.
        Assert.False(UpdateWindow.MayAutoInstall(Offer("0.3.0"), UpdateChannel.Stable, [Ended("updated", "0.2.5"), Ended("rolled-back", "0.3.0", automatic: false)]));
    }

    [Fact]
    public void NextVersionAfterRolledBackAllowed()
    {
        Assert.True(UpdateWindow.MayAutoInstall(Offer("0.3.1"), UpdateChannel.Stable, [Ended("rolled-back", "0.3.0")]));
    }

    [Fact]
    public void InterruptedRefusedAndUpdatedVersionsMayBeTriedAgain()
    {
        // Interrupted is stopped before the switch: nothing changed, the version is not a bad one.
        Assert.True(UpdateWindow.MayAutoInstall(Offer("0.3.0"), UpdateChannel.Stable, [Ended("interrupted", "0.3.0"), Ended("refused", "0.3.0")]));
    }

    [Fact]
    public void BreakingNeverAuto()
    {
        Assert.False(UpdateWindow.MayAutoInstall(Offer("0.3.0", oneClick: false, breaking: true), UpdateChannel.Stable, []));
        Assert.False(UpdateWindow.MayAutoInstall(Offer("0.3.0", oneClick: true, breaking: true), UpdateChannel.Stable, []));

        // Any release that is by hand (another compose contract, an earlier release needed first, no updater): never automatic.
        Assert.False(UpdateWindow.MayAutoInstall(Offer("0.3.0", oneClick: false), UpdateChannel.Stable, []));
    }

    [Fact]
    public void APrereleaseOnlyOnTheBetaChannel()
    {
        Assert.False(UpdateWindow.MayAutoInstall(Offer("0.3.0-rc.1"), UpdateChannel.Stable, []));
        Assert.True(UpdateWindow.MayAutoInstall(Offer("0.3.0-rc.1"), UpdateChannel.Beta, []));
        Assert.True(UpdateWindow.MayAutoInstall(Offer("0.3.0"), UpdateChannel.Beta, []));
    }

    [Theory]
    [InlineData("0.0.0-dev")]
    [InlineData("not-a-version")]
    [InlineData("0.3.0+abc1234")]
    public void NeverADevelopmentBuildOrAnythingButAVersion(string version)
    {
        Assert.False(UpdateWindow.MayAutoInstall(Offer(version), UpdateChannel.Beta, []));
    }
}
