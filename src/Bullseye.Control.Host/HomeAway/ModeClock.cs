using System.Globalization;
using System.Security.Cryptography;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.HomeAway;

/// <summary>
/// The active mode, Home or Away (2026-11-23). It holds the <see cref="ActiveMode"/> that <see cref="Modes.Active"/> gives for the stored
/// schedule and switch, with "now" on the <c>time.zone</c> clock, and works it out again:
/// <list type="bullet">
/// <item>at each hour boundary on that clock (one timer, armed for the next one);</item>
/// <item>on a switch, a return to the schedule and a schedule save;</item>
/// <item>when <c>time.zone</c> changes.</item>
/// </list>
/// <see cref="Changed"/> is raised whenever the mode, the reason or the hold's end differs. A <c>mode_changed</c> event is written only when the
/// mode or the reason differs: a new time zone or a saved schedule can move the hold's end with nothing real changing, and that is not logged.
/// The active mode is stored as it changes. As the server starts, a mode that differs from the stored one (a scheduled change, or the end of a
/// hold, that fell while the server was stopped) is logged once, "while Bullseye was stopped"; a restart with nothing changed logs nothing.
/// A switch dated after now (the server's clock went back) is taken as made now, so it neither stops nor logs a false change. Each new event
/// is stamped with the mode active as it is written (<see cref="EventStore.ActiveMode"/>).
/// </summary>
public sealed class ModeClock : IHostedService, IDisposable
{
    /// <summary>The names the <c>mode_changed</c> event's data holds.</summary>
    public static class Data
    {
        public const string Mode = "mode";
        public const string Reason = "reason";
        public const string Until = "until";
        public const string ByKind = "by_kind";
        public const string ByName = "by_name";
    }

    private static readonly TimeSpan Quarter = TimeSpan.FromMinutes(15);

    private readonly ModeStore _store;
    private readonly SettingsStore _settings;
    private readonly OpenEvents _events;
    private readonly IAuditLog _audit;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly RandomNumberGenerator _random = RandomNumberGenerator.Create();
    private ModeState _state;
    private string _zoneId;
    private ITimer? _timer;

    // Read without the lock by every event written (EventStore.ActiveMode), so a writer never waits on the clock.
    private volatile Box _current;

    public ModeClock(ModeStore store, SettingsStore settings, OpenEvents events, EventStore eventStore, IAuditLog audit, TimeProvider time, ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(eventStore);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(loggers);
        _store = store;
        _settings = settings;
        _events = events;
        _audit = audit;
        _time = time;
        _logger = loggers.CreateLogger(ControlLog.HostCategory);
        _state = store.Read();
        _zoneId = Zone().Id;
        _current = new Box(Compute());
        eventStore.ActiveMode = () => _current.Mode.Mode;

        // What Bullseye does by itself reads the active mode's layer (an automatic follow; 2026-11-23); the settings screens never do.
        settings.ActiveModeLayer = () => store.Layer(_current.Mode.Mode);
    }

    /// <summary>The active mode now, as last worked out.</summary>
    public ActiveMode Current => _current.Mode;

    /// <summary>The stored schedule and switch, as the clock last read them.</summary>
    public ModeState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    /// <summary>The time zone the schedule is read on (<c>time.zone</c>).</summary>
    public TimeZoneInfo TimeZone => Zone();

    /// <summary>Raised after the active mode changed (its mode, reason or hold's end), with who switched when a person or a token did.</summary>
    public event Action<ActiveMode, ModeActor?>? Changed;

    /// <summary>
    /// The next hour at which the schedule changes mode, from now; null with no schedule, or one that never changes. A switch "until the
    /// schedule changes" would end there.
    /// </summary>
    public DateTimeOffset? NextScheduledChange()
    {
        ModeSchedule? schedule = State.Schedule;
        DateTimeOffset now = LocalNow();
        return Modes.Active(schedule, new ManualModeSelection(Modes.Default, now), now).Until;
    }

    /// <summary>Switches to <paramref name="mode"/> by hand, at the server's time now, and audits it.</summary>
    public ActiveMode Switch(string mode, ManualHold hold, ModeActor by)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mode);
        ArgumentNullException.ThrowIfNull(by);
        ActiveMode after;
        lock (_gate)
        {
            var manual = new ManualModeSelection(mode, LocalNow(), hold);
            _store.SaveManual(manual, by);
            _state = _state with { Manual = manual, By = by };
            after = Evaluate(Cause.Switch, by);
        }

        string until = after.Until is { } end ? $" until {Clock(end)}" : hold == ManualHold.Indefinite ? " until changed" : string.Empty;
        Audit(by, $"{by.Name} switched the mode to {NameOf(mode)}{until}.");
        return after;
    }

    /// <summary>Ends a manual switch: the schedule decides again. Audited.</summary>
    public ActiveMode BackToSchedule(ModeActor by)
    {
        ArgumentNullException.ThrowIfNull(by);
        ActiveMode after;
        lock (_gate)
        {
            _store.SaveManual(null, null);
            _state = _state with { Manual = null, By = null };
            after = Evaluate(Cause.Back, by);
        }

        Audit(by, $"{by.Name} went back to the mode schedule.");
        return after;
    }

    /// <summary>The schedule was saved: read it again and work the mode out anew. A switch's hold ends where the new schedule says.</summary>
    public void ScheduleSaved()
    {
        lock (_gate)
        {
            _state = _store.Read();
            Evaluate(Cause.Schedule, null);
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _settings.Changed += SettingsChanged;
        lock (_gate)
        {
            // Anything that changed between the constructor and now (a switch made before the start) is already in _current.
            ActiveMode now = _current.Mode;
            if (_store.LastActive() is { } last && (last.Mode != now.Mode || last.Reason != now.Reason))
            {
                Log(last, now, Cause.Start, _state.By);
            }

            _store.SaveLastActive(now);
            Arm();
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _settings.Changed -= SettingsChanged;
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _settings.Changed -= SettingsChanged;
        _timer?.Dispose();
        _random.Dispose();
    }

    private enum Cause
    {
        Tick,
        Switch,
        Back,
        Schedule,
        Zone,
        Start,
    }

    private void SettingsChanged()
    {
        try
        {
            lock (_gate)
            {
                string zone = Zone().Id;
                if (string.Equals(zone, _zoneId, StringComparison.Ordinal))
                {
                    return;
                }

                _zoneId = zone;
                try
                {
                    Evaluate(Cause.Zone, null);
                }
                finally
                {
                    Arm();
                }
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            ControlLog.ModeClockFailed(_logger, error.GetType().Name);
        }
    }

    private void Tick()
    {
        try
        {
            lock (_gate)
            {
                try
                {
                    Evaluate(Cause.Tick, null);
                }
                finally
                {
                    // The timer is armed one hour at a time: a tick that failed must still arm the next, or the mode would stay as it is.
                    Arm();
                }
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            ControlLog.ModeClockFailed(_logger, error.GetType().Name);
        }
    }

    /// <summary>Works the mode out at now; logs and raises <see cref="Changed"/> as the class says. Called under the lock.</summary>
    private ActiveMode Evaluate(Cause cause, ModeActor? by)
    {
        ActiveMode before = _current.Mode;
        ActiveMode after = Compute();
        if (after == before)
        {
            return after;
        }

        _current = new Box(after);
        _store.SaveLastActive(after);
        if (after.Mode != before.Mode || after.Reason != before.Reason)
        {
            Log(before, after, cause, by ?? _state.By);
        }

        try
        {
            if (after.Mode != before.Mode)
            {
                // Another mode's layer applies: running automatic follows are checked again (a handler only takes note).
                _settings.NoteActiveModeChanged();
            }

            Changed?.Invoke(after, by);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            ControlLog.ModeClockFailed(_logger, error.GetType().Name);
        }

        return after;
    }

    private void Log(ActiveMode before, ActiveMode after, Cause cause, ModeActor? by)
    {
        string name = NameOf(after.Mode);
        string who = by?.Name is { Length: > 0 } person ? person : "someone";
        string message = after.Reason switch
        {
            ActiveModeReason.ManualUntil => $"{name}, switched by {who}, until {Clock(after.Until!.Value)}.",
            ActiveModeReason.ManualHeld => $"{name}, switched by {who}, until changed.",
            ActiveModeReason.ManualNoScheduledChange => $"{name}, switched by {who}.",
            _ when cause is Cause.Tick or Cause.Start && before is { Reason: ActiveModeReason.ManualUntil, Until: { } ended } => $"{name}, the hold ended at {Clock(ended)}.",
            _ when cause == Cause.Back && by is not null => $"{name}, by the schedule, after {who} went back to it.",
            _ => $"{name}, by the schedule.",
        };
        if (cause == Cause.Start)
        {
            message = message[..^1] + ", while Bullseye was stopped.";
        }

        DateTimeOffset now = _time.GetUtcNow();
        var data = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Data.Mode] = after.Mode,
            [Data.Reason] = ReasonName(after.Reason),
        };
        if (after.Until is { } until)
        {
            data[Data.Until] = until.ToString("O", CultureInfo.InvariantCulture);
        }

        if (by is not null && (after.Reason != ActiveModeReason.Schedule || cause == Cause.Back))
        {
            // Everyone may read this event: who switched by name, never by id.
            data[Data.ByKind] = by.Kind;
            data[Data.ByName] = by.Name;
        }

        var change = new BoxEvent(
            EventIds.New(now, _random), EventSources.System, SystemEventKinds.ModeChanged, null, EventSeverity.Info, now, now, message, data);
        _events.Record(change);
        ControlLog.ModeChanged(_logger, after.Mode, after.Reason);
    }

    private void Audit(ModeActor by, string description)
    {
        try
        {
            _audit.Write(new AuditEntry(
                AuditActions.SwitchedMode, "done", by.Kind == ModeActor.User ? "user" : "system", by.Id, by.Name, null, null, description, by.Address));
        }
#pragma warning disable CA1031 // The switch is never the audit's to stop.
        catch (Exception)
#pragma warning restore CA1031
        {
            // Dropped.
        }
    }

    /// <summary>
    /// The mode at now. A switch dated after now (the clock went back) is taken as made now and stored so: <see cref="Modes.Active"/> would
    /// leave it out until the clock caught up, which would end it and log a false change. Called under the lock, or from the constructor.
    /// </summary>
    private ActiveMode Compute()
    {
        DateTimeOffset now = LocalNow();
        if (_state.Manual is { } manual && manual.SetAt > now)
        {
            ManualModeSelection clamped = manual with { SetAt = now };
            _store.SaveManual(clamped, _state.By);
            _state = _state with { Manual = clamped };
        }

        return Modes.Active(_state.Schedule, _state.Manual, now);
    }

    /// <summary>Arms the timer for the next hour boundary on the <c>time.zone</c> clock. Called under the lock.</summary>
    private void Arm()
    {
        DateTimeOffset now = _time.GetUtcNow();
        TimeSpan due;
        try
        {
            due = NextHour(now, Zone()) - now;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // The zone could not be read: try again in a quarter hour rather than never.
            ControlLog.ModeClockFailed(_logger, error.GetType().Name);
            due = Quarter;
        }

        if (_timer is null)
        {
            _timer = _time.CreateTimer(_ => Tick(), null, due, Timeout.InfiniteTimeSpan);
        }
        else
        {
            _timer.Change(due, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>The first instant after <paramref name="now"/> at which the clock of <paramref name="zone"/> shows a whole hour.</summary>
    internal static DateTimeOffset NextHour(DateTimeOffset now, TimeZoneInfo zone)
    {
        // Every offset in use is a whole number of quarter hours, so a whole local hour falls on a quarter hour of UTC.
        DateTimeOffset utc = now.ToUniversalTime();
        var step = new DateTimeOffset(utc.Ticks - (utc.Ticks % Quarter.Ticks), TimeSpan.Zero);
        for (int i = 1; i <= 8; i++)
        {
            DateTimeOffset candidate = step + (Quarter * i);
            if (TimeZoneInfo.ConvertTime(candidate, zone).Minute == 0)
            {
                return candidate;
            }
        }

        return step + TimeSpan.FromHours(1);
    }

    private TimeZoneInfo Zone() => _settings.ResolveGlobal().Settings.TimeZone;

    /// <summary>Now, on the <c>time.zone</c> offset, as <see cref="Modes.Active"/> takes it.</summary>
    private DateTimeOffset LocalNow() => TimeZoneInfo.ConvertTime(_time.GetUtcNow(), Zone());

    private string Clock(DateTimeOffset at) =>
        Notifications.NoticeTexts.Clock(at, Zone(), _settings.ResolveGlobal().Settings.TimeClockFormat);

    /// <summary>The name of a mode as the log and the audit write it: Home and Away; any other id as it is.</summary>
    public static string NameOf(string mode) => mode switch
    {
        BuiltInModes.Home => "Home",
        BuiltInModes.Away => "Away",
        _ => mode,
    };

    /// <summary>The wire name of a reason: <c>schedule</c>, <c>manual_until</c>, <c>manual_held</c>, <c>manual_no_scheduled_change</c>.</summary>
    public static string ReasonName(ActiveModeReason reason) => reason switch
    {
        ActiveModeReason.ManualUntil => "manual_until",
        ActiveModeReason.ManualHeld => "manual_held",
        ActiveModeReason.ManualNoScheduledChange => "manual_no_scheduled_change",
        _ => "schedule",
    };

    private sealed record Box(ActiveMode Mode);
}
