using System.Globalization;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Updates;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The schedule: with <c>updates.auto</c> on (off by default), in the window, it
/// writes the same request as Update now, as <c>schedule</c>, through <see cref="UpdaterLink"/> only; the updater checks it again. It asks
/// only while the updater is idle (never absent, busy, waiting on a request, or left failed), only for the release offered with one click on
/// the channel, never for a version rolled back here, never on a development build, at most once a window, and never when it cannot read
/// the updater's history. Each request is audited as the system, named Automatic updates.
/// </summary>
public sealed class AutoUpdateTests : IDisposable
{
    // 10 January 2027, 03:10 UTC, in the window 03:00 to 04:00 UTC.
    private static readonly DateTimeOffset InWindow = new(2027, 1, 10, 3, 10, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(InWindow);
    private readonly ModelLibraryTests.CapturedAudit _audit = new();
    private AutoUpdateSettings _settings = new(UpdateAuto.Install, new TimeOnly(3, 0), TimeZoneInfo.Utc, UpdateChannel.Stable, 3);
    private UpdateOfferModel? _offer = new("0.3.0", "https://github.com/Homosanians/bullseye/releases/tag/v0.3.0", false, true, null, InWindow.AddDays(-10));

    public void Dispose() => _directory.Dispose();

    private string PathOf(string name) => Path.Combine(_directory.Path, name);

    private AutoUpdate Schedule(bool development = false) =>
        new(new UpdaterLink(_directory.Path, _time), () => _settings, () => _offer, development, _audit, _time, NullLogger.Instance);

    private static string At(DateTimeOffset at) => at.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    private void Heartbeat() => File.WriteAllText(PathOf("updater.json"), $$"""{"version":"0.2.0","at":"{{At(_time.GetUtcNow())}}"}""" + "\n");

    private void History(params string[] lines) => File.WriteAllText(PathOf("history"), string.Concat(lines.Select(line => line + "\n")));

    private static string Line(string id, string state, string to, string requestedBy, DateTimeOffset at) =>
        $$"""{"id":"{{id}}","state":"{{state}}","from":"0.2.0","to":"{{to}}","requestedBy":"{{requestedBy}}","at":"{{At(at)}}"}""";

    private bool Requested => File.Exists(PathOf("request.json"));

    [Fact]
    public void AutoUpdatesNotifyByDefaultAndNeverInstall()
    {
        // Notify by default (the notice, no install), and a release waits three days before the schedule installs it.
        Assert.Equal(UpdateAuto.Notify, BuiltInDefaults.Settings.UpdatesAuto);
        Assert.Equal(3, BuiltInDefaults.Settings.UpdatesMinAgeDays);
        Assert.Equal(SettingLevels.Global, SettingCatalog.UpdatesMinAgeDays.Levels);
        Assert.Equal("03:00", BuiltInDefaults.Settings.UpdatesWindow);
        Assert.Equal(SettingLevels.Global, SettingCatalog.UpdatesAuto.Levels);
        Assert.Equal(SettingLevels.Global, SettingCatalog.UpdatesWindow.Levels);
    }

    [Fact]
    public void NotifyAsksNothing()
    {
        Heartbeat();
        _settings = _settings with { Mode = UpdateAuto.Notify };

        Assert.Equal(AutoUpdatePass.Off, Schedule().RunOnce());
        Assert.False(Requested);
        Assert.Empty(_audit.Entries);
    }

    // The schedule waits until the release has been out updates.min_age_days (3), by the date its release.json
    // gives; one whose date is not known waits too. Update now never waits (UpdatesApiTests).
    [Fact]
    public void AReleaseWaitsItsMinimumAgeBeforeTheScheduleInstallsIt()
    {
        Heartbeat();
        _offer = _offer! with { Published = InWindow.AddDays(-3).AddMinutes(1) };
        Assert.Equal(AutoUpdatePass.TooNew, Schedule().RunOnce());

        _offer = _offer with { Published = null };
        Assert.Equal(AutoUpdatePass.TooNew, Schedule().RunOnce());
        Assert.False(Requested);

        _settings = _settings with { MinAgeDays = 0 };
        _offer = _offer with { Published = InWindow.AddMinutes(-1) };
        Assert.Equal(AutoUpdatePass.Requested, Schedule().RunOnce());
    }

    // Only the newest staging build is offered, and a new one comes with each merge: waiting days for it would mean never installing one.
    [Fact]
    public void StagingNeverWaitsForABuildToAge()
    {
        Heartbeat();
        _settings = _settings with { Channel = UpdateChannel.Staging };
        _offer = _offer! with { Version = "0.2.1-staging.7", Published = InWindow.AddMinutes(-1) };

        Assert.Equal(AutoUpdatePass.Requested, Schedule().RunOnce());
    }

    // A build whose date is unknown is still not installed by itself, on either channel.
    [Fact]
    public void StagingStillNeedsAKnownDate()
    {
        Heartbeat();
        _settings = _settings with { Channel = UpdateChannel.Staging };
        _offer = _offer! with { Version = "0.2.1-staging.7", Published = null };

        Assert.Equal(AutoUpdatePass.TooNew, Schedule().RunOnce());
        Assert.False(Requested);
    }

    [Fact]
    public void AReleaseOutLongEnoughIsAskedFor()
    {
        Heartbeat();
        _offer = _offer! with { Published = InWindow.AddDays(-3) };

        Assert.Equal(AutoUpdatePass.Requested, Schedule().RunOnce());
    }

    [Fact]
    public void OffAsksNothing()
    {
        Heartbeat();
        _settings = _settings with { Mode = UpdateAuto.Off };

        Assert.Equal(AutoUpdatePass.Off, Schedule().RunOnce());
        Assert.False(Requested);
    }

    [Fact]
    public void InTheWindowItAsksAsTheScheduleAndIsAuditedAsTheSystem()
    {
        Heartbeat();

        Assert.Equal(AutoUpdatePass.Requested, Schedule().RunOnce());

        string request = File.ReadAllText(PathOf("request.json"));
        Assert.Contains("\"target\":\"0.3.0\"", request, StringComparison.Ordinal);
        Assert.Contains("\"requestedBy\":\"schedule\"", request, StringComparison.Ordinal);
        AuditEntry entry = Assert.Single(_audit.Entries);
        Assert.Equal((AuditActions.UpdateRequested, "done", "system", null, "Automatic updates"), (entry.Action, entry.Outcome, entry.ActorKind, entry.ActorId, entry.ActorName));
        Assert.Contains("0.3.0", entry.Description, StringComparison.Ordinal);
        Assert.Contains("Automatic updates", entry.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void OutsideTheWindowNothing()
    {
        Heartbeat();
        _time.Advance(TimeSpan.FromHours(1));

        Assert.Equal(AutoUpdatePass.OutsideWindow, Schedule().RunOnce());
        Assert.False(Requested);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public void NeverWithoutAnIdleUpdater()
    {
        // Absent: no heartbeat.
        Assert.Equal(AutoUpdatePass.UpdaterNotIdle, Schedule().RunOnce());

        // A request waiting.
        Heartbeat();
        File.WriteAllText(PathOf("request.json"), "{}");
        Assert.Equal(AutoUpdatePass.UpdaterNotIdle, Schedule().RunOnce());
        File.Delete(PathOf("request.json"));

        // An update in hand.
        File.WriteAllText(PathOf("status.json"), $$"""{"id":"01JDA2B3C4D5E6F7G8H9JKMNPQ","state":"gating","step":"gate","from":"0.2.0","to":"0.3.0","error":null,"requestedBy":"schedule","at":"{{At(InWindow)}}"}""");
        Assert.Equal(AutoUpdatePass.UpdaterNotIdle, Schedule().RunOnce());

        // The last update failed and was left for an admin: the schedule waits for them.
        File.WriteAllText(PathOf("status.json"), $$"""{"id":"01JDA2B3C4D5E6F7G8H9JKMNPQ","state":"failed","step":"start","from":"0.2.0","to":"0.2.9","error":"x","requestedBy":"schedule","at":"{{At(InWindow.AddDays(-3))}}"}""");
        Assert.Equal(AutoUpdatePass.UpdaterNotIdle, Schedule().RunOnce());

        Assert.False(Requested);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public void NeverAVersionRolledBackHere()
    {
        Heartbeat();
        History(Line("01JDA2B3C4D5E6F7G8H9JKMNPQ", "rolled-back", "0.3.0", "0123456789abcdef0123456789abcdef", InWindow.AddDays(-2)));

        Assert.Equal(AutoUpdatePass.NotAllowed, Schedule().RunOnce());
        Assert.False(Requested);
    }

    [Fact]
    public void AnInterruptedVersionIsAskedForAgain()
    {
        Heartbeat();
        History(Line("01JDA2B3C4D5E6F7G8H9JKMNPQ", "interrupted", "0.3.0", "schedule", InWindow.AddDays(-1)));

        Assert.Equal(AutoUpdatePass.Requested, Schedule().RunOnce());
    }

    [Fact]
    public void OnceAWindow()
    {
        Heartbeat();
        AutoUpdate schedule = Schedule();
        Assert.Equal(AutoUpdatePass.Requested, schedule.RunOnce());

        // The updater took it and refused it at once; the same window does not ask again, even after Bullseye restarts (a new schedule
        // reads the history), and the next night's does.
        File.Delete(PathOf("request.json"));
        History(Line("01JDA2B3C4D5E6F7G8H9JKMNPR", "refused", "0.3.0", "schedule", InWindow.AddMinutes(1)));
        _time.Advance(TimeSpan.FromMinutes(20));
        Heartbeat();
        Assert.Equal(AutoUpdatePass.AlreadyTried, schedule.RunOnce());
        Assert.Equal(AutoUpdatePass.AlreadyTried, Schedule().RunOnce());

        _time.Advance(TimeSpan.FromDays(1) - TimeSpan.FromMinutes(20));
        Heartbeat();
        Assert.Equal(AutoUpdatePass.Requested, Schedule().RunOnce());
    }

    [Fact]
    public void AnUnreadableHistoryAsksNothing()
    {
        Heartbeat();
        Directory.CreateDirectory(PathOf("history"));

        Assert.Equal(AutoUpdatePass.HistoryUnreadable, Schedule().RunOnce());
        Assert.False(Requested);
    }

    [Fact]
    public void NothingOfferedOrByHandOrADevelopmentBuildAsksNothing()
    {
        Heartbeat();
        Assert.Equal(AutoUpdatePass.DevelopmentBuild, Schedule(development: true).RunOnce());

        _offer = _offer! with { OneClick = false, ManualReason = "compose" };
        Assert.Equal(AutoUpdatePass.NotAllowed, Schedule().RunOnce());

        _offer = null;
        Assert.Equal(AutoUpdatePass.NothingOffered, Schedule().RunOnce());
        Assert.False(Requested);
    }

    [Fact]
    public void AStagingBuildOnlyOnTheStagingChannel()
    {
        Heartbeat();
        _offer = _offer! with { Version = "0.2.1-staging.7" };

        Assert.Equal(AutoUpdatePass.NotAllowed, Schedule().RunOnce());

        _settings = _settings with { Channel = UpdateChannel.Staging };
        Assert.Equal(AutoUpdatePass.Requested, Schedule().RunOnce());
    }

    [Fact]
    public void TheWindowIsOnTheServersTimeZone()
    {
        Heartbeat();
        // 03:10 UTC is 04:10 in a zone one hour ahead: outside its 03:00 window.
        _settings = _settings with { Zone = TimeZoneInfo.CreateCustomTimeZone("Test/Plus1", TimeSpan.FromHours(1), "Test", "Test") };

        Assert.Equal(AutoUpdatePass.OutsideWindow, Schedule().RunOnce());
    }
}
