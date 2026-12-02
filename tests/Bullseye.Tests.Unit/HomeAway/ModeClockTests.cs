using System.Collections.Concurrent;
using System.Text.Json;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.HomeAway;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.ControlHost;

namespace Bullseye.Tests.Unit.HomeAway;

/// <summary>
/// The mode clock (2026-11-23): the active mode on the <c>time.zone</c> clock, one <c>mode_changed</c> event per real change, the audit
/// of a switch, and the mode on each new event. Times are in Berlin: 12 October 2026 is a Monday, +02:00; the clocks go back on 25 October.
/// </summary>
public sealed class ModeClockTests
{
    private static readonly DateTimeOffset MondayTen = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);
    private static readonly ModeActor Usera = new(ModeActor.User, "u-usera", "Usera");

    /// <summary>Away from 18:00 to 22:00 every day, Home the rest.</summary>
    private static readonly ModeSchedule EveningsAway = Schedule((_, hour) => hour is >= 18 and < 22);

    /// <summary>Away from 08:00 to 18:00 every day, Home the rest.</summary>
    private static readonly ModeSchedule DaysAway = Schedule((_, hour) => hour is >= 8 and < 18);

    [Fact]
    public void StartsHomeWithNoSchedule()
    {
        using var rig = new Rig(MondayTen);

        Assert.Equal(new ActiveMode(BuiltInModes.Home, ActiveModeReason.Schedule), rig.Clock.Current);
        Assert.Null(rig.Clock.State.Schedule);
        Assert.Null(rig.Clock.NextScheduledChange());

        rig.Time.Advance(TimeSpan.FromDays(7));

        Assert.Empty(rig.ModeEvents());
    }

    [Fact]
    public void HourBoundaryLogsScheduledChange()
    {
        using var rig = new Rig(MondayTen);
        rig.SaveSchedule(EveningsAway);
        Assert.Empty(rig.ModeEvents());
        Assert.Equal(Berlin(12, 18), rig.Clock.NextScheduledChange());

        rig.Time.Advance(TimeSpan.FromHours(8) - TimeSpan.FromSeconds(1));
        Assert.Equal(BuiltInModes.Home, rig.Clock.Current.Mode);
        rig.Time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(new ActiveMode(BuiltInModes.Away, ActiveModeReason.Schedule), rig.Clock.Current);
        BoxEvent logged = Assert.Single(rig.ModeEvents());
        AssertText("Away, by the schedule.", logged.Message);
        Assert.Equal(Berlin(12, 18), logged.StartUtc);
        Assert.Equal(EventSeverity.Info, logged.Severity);
        Assert.Null(logged.CameraId);
        Assert.Equal("schedule", logged.Data[ModeClock.Data.Reason]);
    }

    [Fact]
    public void SwitchLogsActorAndAudits()
    {
        using var rig = new Rig(MondayTen);
        rig.SaveSchedule(EveningsAway);

        ActiveMode after = rig.Clock.Switch(BuiltInModes.Away, ManualHold.UntilNextScheduledChange, Usera);

        Assert.Equal(BuiltInModes.Away, after.Mode);
        Assert.Equal(ActiveModeReason.ManualUntil, after.Reason);
        Assert.Equal(Berlin(12, 18), after.Until);
        BoxEvent logged = Assert.Single(rig.ModeEvents());
        AssertText("Away, switched by Usera, until 18:00.", logged.Message);
        Assert.Equal("manual_until", logged.Data[ModeClock.Data.Reason]);
        Assert.Equal("Usera", logged.Data[ModeClock.Data.ByName]);
        AuditEntry audit = Assert.Single(rig.Audit.Entries);
        Assert.Equal(AuditActions.SwitchedMode, audit.Action);
        Assert.Equal("u-usera", audit.ActorId);
        AssertText("Usera switched the mode to Away until 18:00.", audit.Description);
    }

    [Fact]
    public void A_tick_that_fails_once_does_not_stop_the_clock()
    {
        // The timer is armed for one hour at a time: a tick that throws before it arms the next would leave the mode where it was for good.
        using var rig = new Rig(MondayTen);
        rig.SaveSchedule(EveningsAway);
        rig.FailModeSaves(true);
        rig.Time.Advance(TimeSpan.FromHours(8));
        rig.FailModeSaves(false);

        rig.Time.Advance(TimeSpan.FromHours(4));

        Assert.Equal(new ActiveMode(BuiltInModes.Home, ActiveModeReason.Schedule), rig.Clock.Current);
        BoxEvent last = rig.ModeEvents()[^1];
        AssertText("Home, by the schedule.", last.Message);
        Assert.Equal(Berlin(12, 22), last.StartUtc);
    }

    [Fact]
    public void HoldEndLogsHoldEnded()
    {
        using var rig = new Rig(MondayTen);
        rig.SaveSchedule(DaysAway);
        Assert.Equal(BuiltInModes.Away, rig.Clock.Current.Mode);
        AssertText("Away, by the schedule.", Assert.Single(rig.ModeEvents()).Message);
        rig.Time.Advance(TimeSpan.FromMinutes(1));

        rig.Clock.Switch(BuiltInModes.Home, ManualHold.UntilNextScheduledChange, Usera);
        rig.Time.Advance(TimeSpan.FromHours(8) - TimeSpan.FromMinutes(1));

        Assert.Equal(new ActiveMode(BuiltInModes.Home, ActiveModeReason.Schedule), rig.Clock.Current);
        IReadOnlyList<BoxEvent> logged = rig.ModeEvents();
        Assert.Equal(3, logged.Count);
        AssertText("Home, switched by Usera, until 18:00.", logged[1].Message);
        AssertText("Home, the hold ended at 18:00.", logged[2].Message);
        Assert.Equal(Berlin(12, 18), logged[2].StartUtc);
    }

    [Fact]
    public void BackToScheduleLogsWhoAndAudits()
    {
        using var rig = new Rig(MondayTen);
        rig.Clock.Switch(BuiltInModes.Away, ManualHold.Indefinite, Usera);
        rig.Time.Advance(TimeSpan.FromMinutes(1));

        rig.Clock.BackToSchedule(Usera);

        Assert.Equal(new ActiveMode(BuiltInModes.Home, ActiveModeReason.Schedule), rig.Clock.Current);
        IReadOnlyList<BoxEvent> logged = rig.ModeEvents();
        AssertText("Away, switched by Usera, until changed.", logged[0].Message);
        AssertText("Home, by the schedule, after Usera went back to it.", logged[1].Message);
        Assert.Equal(2, rig.Audit.Entries.Count);
        AssertText("Usera went back to the mode schedule.", rig.Audit.Entries[1].Description);
    }

    [Fact]
    public void ScheduleSaveReevaluatesHold()
    {
        using var rig = new Rig(MondayTen);
        rig.SaveSchedule(EveningsAway);
        rig.Clock.Switch(BuiltInModes.Away, ManualHold.UntilNextScheduledChange, Usera);
        rig.Time.Advance(TimeSpan.FromHours(1));

        // The new schedule changes mode at 14:00, before the 18:00 the switch was holding to.
        rig.SaveSchedule(Schedule((_, hour) => hour is >= 14 and < 22));

        Assert.Equal(new ActiveMode(BuiltInModes.Away, ActiveModeReason.ManualUntil, Berlin(12, 14)), rig.Clock.Current);
        Assert.Single(rig.ModeEvents());

        rig.Time.Advance(TimeSpan.FromHours(3));

        Assert.Equal(new ActiveMode(BuiltInModes.Away, ActiveModeReason.Schedule), rig.Clock.Current);
        IReadOnlyList<BoxEvent> logged = rig.ModeEvents();
        Assert.Equal(2, logged.Count);
        AssertText("Away, the hold ended at 14:00.", logged[1].Message);
        Assert.Equal(Berlin(12, 14), logged[1].StartUtc);
    }

    [Fact]
    public void ScheduleSaveThatEndsTheHoldAtOnceLogsTheSchedule()
    {
        using var rig = new Rig(MondayTen);
        rig.Clock.Switch(BuiltInModes.Away, ManualHold.UntilNextScheduledChange, Usera);
        Assert.Equal(ActiveModeReason.ManualNoScheduledChange, rig.Clock.Current.Reason);
        rig.Time.Advance(TimeSpan.FromHours(2));

        // Away from 11:00: a change between the switch (10:00) and now (12:00), so the hold is over at once.
        rig.SaveSchedule(Schedule((_, hour) => hour is >= 11 and < 22));

        Assert.Equal(new ActiveMode(BuiltInModes.Away, ActiveModeReason.Schedule), rig.Clock.Current);
        AssertText("Away, by the schedule.", rig.ModeEvents()[^1].Message);
    }

    [Fact]
    public void TimeZoneChangeLogsOnlyRealChange()
    {
        using var rig = new Rig(MondayTen);
        rig.SaveSchedule(EveningsAway);
        rig.Clock.Switch(BuiltInModes.Away, ManualHold.UntilNextScheduledChange, Usera);
        DateTimeOffset? before = rig.Clock.Current.Until;

        // London is an hour behind: the hold's end moves, the mode and the reason do not, so nothing is logged.
        rig.SetZone("Europe/London");

        Assert.Equal(BuiltInModes.Away, rig.Clock.Current.Mode);
        Assert.Equal(ActiveModeReason.ManualUntil, rig.Clock.Current.Reason);
        Assert.NotEqual(before, rig.Clock.Current.Until);
        Assert.Single(rig.ModeEvents());

        // Back to the schedule, then to Auckland, where it is 21:00: a real change, logged once.
        rig.Clock.BackToSchedule(Usera);
        int count = rig.ModeEvents().Count;
        rig.Time.Advance(TimeSpan.FromMinutes(1));
        rig.SetZone("Pacific/Auckland");

        Assert.Equal(new ActiveMode(BuiltInModes.Away, ActiveModeReason.Schedule), rig.Clock.Current);
        Assert.Equal(count + 1, rig.ModeEvents().Count);
        AssertText("Away, by the schedule.", rig.ModeEvents()[^1].Message);

        // The timer follows the new clock: Auckland's 22:00 is the next change.
        rig.Time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(BuiltInModes.Home, rig.Clock.Current.Mode);
    }

    [Fact]
    public void ScheduleChangeAfterTheClocksGoBackComesAtTheLocalHour()
    {
        // Saturday 24 October, 22:00 +02:00. The clocks go back at 03:00 on Sunday; Away from 06:00 on Sunday is 05:00 UTC.
        using var rig = new Rig(new DateTimeOffset(2026, 10, 24, 20, 0, 0, TimeSpan.Zero));
        rig.SaveSchedule(Schedule((day, hour) => day == 6 && hour >= 6));

        rig.Time.Advance(TimeSpan.FromHours(9) - TimeSpan.FromSeconds(1));
        Assert.Equal(BuiltInModes.Home, rig.Clock.Current.Mode);
        Assert.Empty(rig.ModeEvents());

        rig.Time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(BuiltInModes.Away, rig.Clock.Current.Mode);
        Assert.Equal(new DateTimeOffset(2026, 10, 25, 5, 0, 0, TimeSpan.Zero), Assert.Single(rig.ModeEvents()).StartUtc);
    }

    [Fact]
    public void HoldAcrossTheClocksGoingBackEndsAtTheLocalHour()
    {
        using var rig = new Rig(new DateTimeOffset(2026, 10, 24, 20, 0, 0, TimeSpan.Zero));
        rig.SaveSchedule(Schedule((day, hour) => day == 6 && hour >= 6));
        rig.Clock.Switch(BuiltInModes.Away, ManualHold.UntilNextScheduledChange, Usera);

        // Saturday 22:00 to Sunday 06:00 on the local clock is nine hours, one of them repeated.
        rig.Time.Advance(TimeSpan.FromHours(9) - TimeSpan.FromSeconds(1));
        Assert.Equal(ActiveModeReason.ManualUntil, rig.Clock.Current.Reason);
        Assert.Equal(new DateTimeOffset(2026, 10, 25, 5, 0, 0, TimeSpan.Zero), rig.Clock.Current.Until);
        Assert.Single(rig.ModeEvents());

        rig.Time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(new ActiveMode(BuiltInModes.Away, ActiveModeReason.Schedule), rig.Clock.Current);
        AssertText("Away, the hold ended at 06:00.", rig.ModeEvents()[^1].Message);
    }

    [Fact]
    public void NewEventCarriesMode()
    {
        using var rig = new Rig(MondayTen);
        BoxEvent home = LogsHarness.Event("e-home", rig.Time.GetUtcNow(), rig.Time.GetUtcNow());
        rig.Logs.Events.Insert(home);

        rig.Clock.Switch(BuiltInModes.Away, ManualHold.Indefinite, Usera);
        BoxEvent away = LogsHarness.Event("e-away", rig.Time.GetUtcNow(), null);
        rig.Logs.Events.Insert(away);

        // An update after the switch back keeps the mode the event started in.
        rig.Time.Advance(TimeSpan.FromMinutes(1));
        rig.Clock.BackToSchedule(Usera);
        rig.Logs.Events.Insert(away with { EndUtc = rig.Time.GetUtcNow() });

        Assert.Equal(BuiltInModes.Home, rig.Logs.Events.ModeOf("e-home"));
        Assert.Equal(BuiltInModes.Away, rig.Logs.Events.ModeOf("e-away"));
        Assert.Equal(BuiltInModes.Away, rig.Logs.Events.ModeOf(rig.ModeEvents()[0].Id));
    }

    [Fact]
    public void StateSurvivesARestartWithoutALogLine()
    {
        using var rig = new Rig(MondayTen);
        rig.SaveSchedule(EveningsAway);
        rig.Clock.Switch(BuiltInModes.Away, ManualHold.UntilNextScheduledChange, Usera);
        ActiveMode before = rig.Clock.Current;

        rig.Restart();

        Assert.Equal(before, rig.Clock.Current);
        Assert.Equal(EveningsAway, rig.Clock.State.Schedule);
        Assert.Equal(Usera with { Address = null }, rig.Clock.State.By);
        Assert.Equal(ManualHold.UntilNextScheduledChange, rig.Clock.State.Manual!.Hold);
        Assert.Single(rig.ModeEvents());

        // The restarted clock still ends the hold at 18:00.
        rig.Time.Advance(TimeSpan.FromHours(8));
        AssertText("Away, the hold ended at 18:00.", rig.ModeEvents()[^1].Message);
    }

    [Fact]
    public void ClockGoingBackKeepsTheSwitchAndLogsNothing()
    {
        using var rig = new Rig(MondayTen);
        rig.SaveSchedule(EveningsAway);
        rig.Clock.Switch(BuiltInModes.Away, ManualHold.UntilNextScheduledChange, Usera);

        // The server's clock is set two hours back: the switch now lies in its future.
        rig.Time.StepWallClock(TimeSpan.FromHours(-2));
        rig.Time.Advance(TimeSpan.FromHours(1));

        Assert.Equal(new ActiveMode(BuiltInModes.Away, ActiveModeReason.ManualUntil, Berlin(12, 18)), rig.Clock.Current);
        Assert.Single(rig.ModeEvents());
        Assert.Equal(Berlin(12, 9), rig.Clock.State.Manual!.SetAt);
    }

    [Fact]
    public void ScheduledChangeWhileStoppedIsLoggedOnceAtStart()
    {
        using var rig = new Rig(MondayTen);
        rig.SaveSchedule(EveningsAway);

        rig.Restart(downFor: TimeSpan.FromHours(9));

        Assert.Equal(new ActiveMode(BuiltInModes.Away, ActiveModeReason.Schedule), rig.Clock.Current);
        BoxEvent logged = Assert.Single(rig.ModeEvents());
        AssertText("Away, by the schedule, while Bullseye was stopped.", logged.Message);

        rig.Restart();
        Assert.Single(rig.ModeEvents());
    }

    [Fact]
    public void HoldEndWhileStoppedIsLoggedOnceAtStart()
    {
        using var rig = new Rig(MondayTen);
        rig.SaveSchedule(DaysAway);
        rig.Time.Advance(TimeSpan.FromMinutes(1));
        rig.Clock.Switch(BuiltInModes.Home, ManualHold.UntilNextScheduledChange, Usera);

        rig.Restart(downFor: TimeSpan.FromHours(9));

        Assert.Equal(new ActiveMode(BuiltInModes.Home, ActiveModeReason.Schedule), rig.Clock.Current);
        AssertText("Home, the hold ended at 18:00, while Bullseye was stopped.", rig.ModeEvents()[^1].Message);
        Assert.Equal(3, rig.ModeEvents().Count);
    }

    [Fact]
    public void TheEventNamesWhoSwitchedButNotTheirId()
    {
        using var rig = new Rig(MondayTen);
        rig.Clock.Switch(BuiltInModes.Away, ManualHold.Indefinite, Usera);

        BoxEvent logged = Assert.Single(rig.ModeEvents());
        Assert.Equal("Usera", logged.Data[ModeClock.Data.ByName]);
        Assert.DoesNotContain(logged.Data.Values, value => value == Usera.Id);
    }

    [Fact]
    public void ModeLayersAreStoredPerMode()
    {
        using var rig = new Rig(MondayTen);
        Assert.Null(rig.Store.Layer(BuiltInModes.Away));

        rig.Store.SaveLayer(BuiltInModes.Away, new SettingsLayer { AutotrackEnabled = true });
        rig.Store.SaveLayer(BuiltInModes.Away, new SettingsLayer { AutotrackEnabled = false });

        Assert.False(rig.Store.Layer(BuiltInModes.Away)!.AutotrackEnabled);
        Assert.Null(rig.Store.Layer(BuiltInModes.Home));
    }

    private static void AssertText(string expected, string actual)
    {
        Assert.DoesNotContain("·", actual, StringComparison.Ordinal);
        Assert.Equal(expected, actual);
    }

    /// <summary>A whole hour in Berlin in October 2026, before the clocks go back: +02:00.</summary>
    private static DateTimeOffset Berlin(int day, int hour) => new(2026, 10, day, hour, 0, 0, TimeSpan.FromHours(2));

    /// <summary>A schedule that is Away where <paramref name="away"/> says, by day (0 Monday) and hour, and Home the rest.</summary>
    private static ModeSchedule Schedule(Func<int, int, bool> away) =>
        new([.. Enumerable.Range(0, ModeSchedule.HoursPerWeek).Select(i => away(i / 24, i % 24) ? BuiltInModes.Away : BuiltInModes.Home)]);

    private sealed class KeptAudit : IAuditLog
    {
        private readonly ConcurrentQueue<AuditEntry> _entries = new();

        public IReadOnlyList<AuditEntry> Entries => [.. _entries];

        public void Write(AuditEntry entry) => _entries.Enqueue(entry);
    }

    /// <summary>The logs, a control database beside them, the settings with <c>time.zone</c> Europe/Berlin, and a started clock.</summary>
    private sealed class Rig : IDisposable
    {
        private ControlDatabase _control = null!;

        public Rig(DateTimeOffset start)
        {
            Logs = new LogsHarness(start);
            Open();
            SetZone("Europe/Berlin");
            Begin();
        }

        public LogsHarness Logs { get; }

        public Bullseye.Tests.Unit.Media.ManualTimeProvider Time => Logs.Time;

        public SettingsStore Settings { get; private set; } = null!;

        public ModeStore Store { get; private set; } = null!;

        public KeptAudit Audit { get; } = new();

        public ModeClock Clock { get; private set; } = null!;

        public void SetZone(string zone)
        {
            SettingsSaveResult saved = Settings.UpdateGlobal(new Dictionary<string, JsonElement>
            {
                [SettingPaths.TimeZone] = JsonSerializer.SerializeToElement(zone),
            });
            Assert.True(saved.IsSaved);
        }

        /// <summary>While on, every write of the stored mode fails, as a full or locked database would.</summary>
        public void FailModeSaves(bool on)
        {
            using Microsoft.Data.Sqlite.SqliteConnection connection = _control.Connect();
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.CommandText = on
                ? "CREATE TRIGGER mode_state_fault BEFORE UPDATE ON mode_state BEGIN SELECT RAISE(ABORT, 'the database refused'); END;"
                : "DROP TRIGGER mode_state_fault;";
            command.ExecuteNonQuery();
        }

        public void SaveSchedule(ModeSchedule? schedule)
        {
            Store.SaveSchedule(schedule);
            Clock.ScheduleSaved();
        }

        /// <summary>The <c>mode_changed</c> events, oldest first.</summary>
        public IReadOnlyList<BoxEvent> ModeEvents() =>
            [.. Logs.Events.List(new EventQuery(null, null, EventSources.System, SystemEventKinds.ModeChanged, null, null, 100)).OrderBy(e => e.StartUtc).ThenBy(e => e.Id, StringComparer.Ordinal)];

        public void Restart(TimeSpan? downFor = null)
        {
            Stop();
            _control.Dispose();
            if (downFor is { } down)
            {
                Time.Advance(down);
            }

            Open();
            Begin();
        }

        public void Dispose()
        {
            Stop();
            _control.Dispose();
            Logs.Dispose();
        }

        private void Open()
        {
            _control = ControlDatabase.Open(Path.Combine(Logs.Directory.Path, ControlDatabase.FileName));
            Settings = new SettingsStore(_control, Logs.Time, Logs.Meter);
            Store = new ModeStore(_control);
        }

        private void Begin()
        {
            Clock = new ModeClock(Store, Settings, Logs.Open, Logs.Events, Audit, Logs.Time, Logs.Loggers);
            Clock.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
        }

        private void Stop()
        {
            Clock.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
            Clock.Dispose();
        }
    }
}
