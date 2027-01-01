using System.Security.Cryptography;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Events;

/// <summary>
/// The one way the box starts, updates and ends a system event. It holds the events that have not ended in
/// memory, loaded from the log at start, so asking whether one is open costs no query. Every change is
/// written to the <see cref="EventStore"/> and then published on the <see cref="IEventBus"/>; publishing
/// never waits (the bus drops a slow listener's oldest changes), so a listener cannot hold this up.
/// <para>
/// An event is identified by (source, kind, camera, key). The key is kept in <c>Data["key"]</c>, so that
/// the same event is found again after a restart. A log that cannot be written does not stop the box:
/// the event is still held and published, and the failure is logged.
/// </para>
/// </summary>
public sealed class OpenEvents
{
    /// <summary>The name in <see cref="BoxEvent.Data"/> under which an event's key is kept.</summary>
    public const string KeyName = "key";

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private readonly Lock _gate = new();
    private readonly Dictionary<(string Source, string Kind, string? Camera, string Key), BoxEvent> _open = [];
    private readonly EventStore _store;
    private readonly IEventBus _bus;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    public OpenEvents(EventStore store, IEventBus bus, TimeProvider time, ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(loggers);
        _store = store;
        _bus = bus;
        _time = time;
        _logger = loggers.CreateLogger(ControlLog.HostCategory);
        IReadOnlyList<BoxEvent> stillOpen;
        try
        {
            stillOpen = store.OpenEvents();
        }
        catch (LogDatabaseRefusedException)
        {
            // The logs were refused at the start: none of their events is known to be open, and health, which reads this set, still answers.
            stillOpen = [];
        }

        foreach (BoxEvent left in stillOpen)
        {
            // An event of another maker, or one without a key, is not ours to close.
            if (left.Data.TryGetValue(KeyName, out string? key))
            {
                _open[(left.Source, left.Kind, left.CameraId, key)] = left;
            }
        }
    }

    /// <summary>Starts the event if none is open for (source, kind, cameraId, key); updates its message or severity if one is; returns it.</summary>
    /// <param name="startUtc">When it began, if that was before now; now when null. Ignored for an event that is open already.</param>
    /// <param name="data">Facts to keep with a new event (a camera event's rule, object class, confidence and time source), beside its key, which cannot be replaced. Ignored for an event that is open already.</param>
    public BoxEvent Ensure(string source, string kind, string? cameraId, string key, EventSeverity severity, string message, DateTimeOffset? startUtc = null, IReadOnlyDictionary<string, string>? data = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(source);
        ArgumentException.ThrowIfNullOrEmpty(kind);
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(message);
        lock (_gate)
        {
            var identity = (source, kind, cameraId, key);
            if (_open.TryGetValue(identity, out BoxEvent? existing))
            {
                if (existing.Severity == severity && existing.Message == message)
                {
                    return existing;
                }

                BoxEvent changed = existing with { Severity = severity, Message = message };

                // An error is never dismissed: growing into one ends a warning's dismissal, so a drop back to a warning shows again.
                if (severity == EventSeverity.Error && existing.Data.ContainsKey(HealthData.DismissedBy))
                {
                    var kept = new Dictionary<string, string>(existing.Data);
                    kept.Remove(HealthData.DismissedBy);
                    kept.Remove(HealthData.DismissedAt);
                    changed = changed with { Data = kept };
                }

                _open[identity] = changed;
                Write(changed, insert: false);
                _bus.Publish(new EventChange(changed, EventPhase.Updated));
                return changed;
            }

            DateTimeOffset start = startUtc ?? _time.GetUtcNow();
            var facts = new Dictionary<string, string>(data ?? new Dictionary<string, string>()) { [KeyName] = key };
            var started = new BoxEvent(
                EventIds.New(start, Random),
                source,
                kind,
                cameraId,
                severity,
                start,
                null,
                message,
                facts);
            _open[identity] = started;
            Write(started, insert: true);
            _bus.Publish(new EventChange(started, EventPhase.Started));
            return started;
        }
    }

    /// <summary>Ends the open event for (source, kind, cameraId, key), if any.</summary>
    /// <param name="endUtc">When it ended, if that was before now (a camera event ends when its camera said, or when its last pulse ran out); now when null. Never before the start.</param>
    /// <returns>The event as it ended; null when none was open.</returns>
    public BoxEvent? Close(string source, string kind, string? cameraId, string key, DateTimeOffset? endUtc = null)
    {
        lock (_gate)
        {
            var identity = (source, kind, cameraId, key);
            if (!_open.Remove(identity, out BoxEvent? existing))
            {
                return null;
            }

            // Never after now: a stamp a camera ran ahead with does not put the end of an event in the future.
            DateTimeOffset now = _time.GetUtcNow();
            BoxEvent ended = existing with { EndUtc = Latest(endUtc is { } at && at < now ? at : now, existing.StartUtc) };
            Write(ended, insert: false);
            _bus.Publish(new EventChange(ended, EventPhase.Ended));
            return ended;
        }
    }

    /// <summary>
    /// Keeps one fact with an open event, written to the log so that the next run reads it, and published to no one: bookkeeping such as
    /// when a camera was last heard, which changes nothing a listener shows, and so no live change of the journal either. The key cannot be replaced.
    /// False when none was open.
    /// </summary>
    public bool Note(string source, string kind, string? cameraId, string key, string name, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(value);
        if (name == KeyName)
        {
            throw new ArgumentException("An event's key cannot be replaced.", nameof(name));
        }

        lock (_gate)
        {
            var identity = (source, kind, cameraId, key);
            if (!_open.TryGetValue(identity, out BoxEvent? existing))
            {
                return false;
            }

            if (existing.Data.TryGetValue(name, out string? held) && held == value)
            {
                return true;
            }

            BoxEvent noted = existing with { Data = new Dictionary<string, string>(existing.Data) { [name] = value } };
            _open[identity] = noted;
            Write(noted, insert: false, past: true);
            return true;
        }
    }

    /// <summary>
    /// Adds facts to an open event, writes it, and publishes it as updated: a fact a listener acts on, such as the alert of a detector's event.
    /// The key cannot be replaced. Nothing is written or published when every fact is held already. Null when none was open.
    /// </summary>
    public BoxEvent? Mark(string source, string kind, string? cameraId, string key, IReadOnlyDictionary<string, string> facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.ContainsKey(KeyName))
        {
            throw new ArgumentException("An event's key cannot be replaced.", nameof(facts));
        }

        lock (_gate)
        {
            var identity = (source, kind, cameraId, key);
            if (!_open.TryGetValue(identity, out BoxEvent? existing))
            {
                return null;
            }

            if (facts.All(fact => existing.Data.TryGetValue(fact.Key, out string? held) && held == fact.Value))
            {
                return existing;
            }

            var data = new Dictionary<string, string>(existing.Data);
            foreach ((string name, string value) in facts)
            {
                data[name] = value;
            }

            BoxEvent marked = existing with { Data = data };
            _open[identity] = marked;
            Write(marked, insert: false);
            _bus.Publish(new EventChange(marked, EventPhase.Updated) { NewFacts = [.. facts.Keys.Where(name => !existing.Data.TryGetValue(name, out string? held) || held != facts[name])] });
            return marked;
        }
    }

    /// <summary>
    /// <see cref="Mark(string, string, string?, string, IReadOnlyDictionary{string, string})"/> on one event only, decided under the same lock as the
    /// change: <see cref="MarkOutcome.NotOpen"/> when no event is open for the identity or the open one is not <paramref name="eventId"/> (a new
    /// episode), <see cref="MarkOutcome.Refused"/> when it no longer passes <paramref name="allowed"/>, else <see cref="MarkOutcome.Marked"/>.
    /// </summary>
    public (MarkOutcome Outcome, BoxEvent? Event) Mark(string source, string kind, string? cameraId, string key, IReadOnlyDictionary<string, string> facts, string eventId, Func<BoxEvent, bool> allowed)
    {
        ArgumentNullException.ThrowIfNull(eventId);
        ArgumentNullException.ThrowIfNull(allowed);
        lock (_gate)
        {
            if (!_open.TryGetValue((source, kind, cameraId, key), out BoxEvent? existing) || existing.Id != eventId)
            {
                return (MarkOutcome.NotOpen, null);
            }

            if (!allowed(existing))
            {
                return (MarkOutcome.Refused, existing);
            }

            // The lock is re-entrant: the plain mark runs inside this decision.
            return (MarkOutcome.Marked, Mark(source, kind, cameraId, key, facts));
        }
    }

    /// <summary>
    /// Keeps an event that is over by the time the box learns of it (an outage of the recorder), and publishes it as started. It is not held
    /// as open. An event of the same id already in the log is kept as it is and published to no one, so a fact reported twice is one event.
    /// </summary>
    /// <param name="past">Found by reading old footage again: no live change of the journal (<see cref="EventStore.ChangedAfter"/>).</param>
    /// <returns>The event as the log holds it.</returns>
    public BoxEvent Record(BoxEvent finished, bool past = false)
    {
        ArgumentNullException.ThrowIfNull(finished);
        lock (_gate)
        {
            if (_store.Find(finished.Id) is { } held)
            {
                return held;
            }

            Write(finished, insert: true, past);
            _bus.Publish(new EventChange(finished, EventPhase.Started));
            return finished;
        }
    }

    /// <summary>
    /// Rewrites a recorded event that is not held as open (a plate read a later pass read better) and publishes it as updated,
    /// with the facts that changed or went since <paramref name="before"/>.
    /// </summary>
    /// <param name="quiet">A correction of the past (<see cref="EventChange.Quiet"/>): no notice, e-mail or rule acts on it, and it is no live change of
    /// the journal.</param>
    /// <param name="past">Old footage read again: no live change of the journal either, while who listens on the bus judges it as any update.</param>
    /// <returns>The event as it is now.</returns>
    public BoxEvent Revise(BoxEvent before, BoxEvent revised, bool quiet = false, bool past = false)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(revised);
        if (before.Id != revised.Id)
        {
            throw new ArgumentException("A revision keeps the event's id.", nameof(revised));
        }

        lock (_gate)
        {
            Write(revised, insert: false, past: quiet || past);
            _bus.Publish(new EventChange(revised, EventPhase.Updated)
            {
                NewFacts = [.. revised.Data.Where(fact => !before.Data.TryGetValue(fact.Key, out string? held) || held != fact.Value).Select(fact => fact.Key)],
                GoneFacts = [.. before.Data.Keys.Where(fact => !revised.Data.ContainsKey(fact))],
                Quiet = quiet,
            });
            return revised;
        }
    }

    /// <summary>
    /// Sets or, with a null <paramref name="value"/>, removes a module's part of an event's data (<see cref="EventEnrichment"/>), open or ended,
    /// and publishes it as an enrichment update. Nothing else of the event changes; an open event's held copy takes the part too, so what the
    /// detector writes later keeps it. Nothing is written or published when the part is already so.
    /// </summary>
    /// <param name="past">From old footage read again: no live change of the journal.</param>
    /// <returns>The event as it is now; null when the log holds no such event.</returns>
    public BoxEvent? Enrich(string eventId, string key, string? value, bool past = false)
    {
        ArgumentNullException.ThrowIfNull(eventId);
        ArgumentNullException.ThrowIfNull(key);
        if (!EventEnrichment.IsKey(key))
        {
            throw new ArgumentException("Only a module's part of an event can be written this way.", nameof(key));
        }

        lock (_gate)
        {
            var open = _open.FirstOrDefault(pair => pair.Value.Id == eventId);
            bool isOpen = open.Value is not null;
            if ((isOpen ? open.Value : _store.Find(eventId)) is not { } existing)
            {
                return null;
            }

            if (existing.Data.GetValueOrDefault(key) == value)
            {
                return existing;
            }

            var data = new Dictionary<string, string>(existing.Data);
            if (value is null)
            {
                data.Remove(key);
            }
            else
            {
                data[key] = value;
            }

            BoxEvent enriched = existing with { Data = data };
            if (!Write(enriched, insert: false, past))
            {
                // Not in the log: no one is told of it, and the held copy stays what the log has.
                return existing;
            }

            if (isOpen)
            {
                _open[open.Key] = enriched;
            }

            _bus.Publish(new EventChange(enriched, EventPhase.Updated) { NewFacts = value is null ? [] : [key], Enrichment = true });
            return enriched;
        }
    }

    /// <summary>
    /// A module's data was deleted: its part leaves every open event too, in the held copy and in the log, so the detector's next write does
    /// not bring it back. Published to no one, and no live change of the journal.
    /// </summary>
    public void DropEnrichment(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_gate)
        {
            foreach (var open in _open.Where(pair => pair.Value.Data.ContainsKey(key)).ToList())
            {
                var data = new Dictionary<string, string>(open.Value.Data);
                data.Remove(key);
                BoxEvent dropped = open.Value with { Data = data };
                _open[open.Key] = dropped;
                Write(dropped, insert: false, past: true);
            }
        }
    }

    /// <summary>Moves the end of a recorded event out (a crash loop is one outage), with the severity, message and reason it now has, and publishes it as updated.</summary>
    /// <returns>The event as it is now.</returns>
    public BoxEvent Extend(BoxEvent e, DateTimeOffset endUtc, EventSeverity severity, string message, string reason)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentException.ThrowIfNullOrEmpty(reason);
        lock (_gate)
        {
            BoxEvent extended = e with
            {
                EndUtc = endUtc,
                Severity = severity,
                Message = message,
                Data = new Dictionary<string, string>(e.Data) { [OutageData.Reason] = reason },
            };
            Write(extended, insert: false);
            _bus.Publish(new EventChange(extended, EventPhase.Updated));
            return extended;
        }
    }

    /// <summary>Marks a recorded event as settled (<see cref="OutageData.Notified"/>) and publishes it as ended: what the notifications wait for.</summary>
    public void Settle(BoxEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        lock (_gate)
        {
            BoxEvent settled = e with { Data = new Dictionary<string, string>(e.Data) { [OutageData.Notified] = "true" } };
            Write(settled, insert: false);
            _bus.Publish(new EventChange(settled, EventPhase.Ended));
        }
    }

    /// <summary>An event of the log by id, open or ended; null when there is none.</summary>
    public BoxEvent? FindRecorded(string id) => _store.Find(id);

    /// <summary>The open event for (source, kind, cameraId, key); null when none is open.</summary>
    public BoxEvent? Find(string source, string kind, string? cameraId, string key)
    {
        lock (_gate)
        {
            return _open.TryGetValue((source, kind, cameraId, key), out BoxEvent? open) ? open : null;
        }
    }

    /// <summary>The events that have not ended, oldest first.</summary>
    public IReadOnlyList<BoxEvent> Open()
    {
        lock (_gate)
        {
            return [.. _open.Values.OrderBy(e => e.Id, StringComparer.Ordinal)];
        }
    }

    /// <summary>The open events of one source and kind, with the key of each; what a watcher compares its facts against.</summary>
    public IReadOnlyList<(string Key, BoxEvent Event)> OpenOf(string source, string kind)
    {
        lock (_gate)
        {
            return [.. _open.Where(pair => pair.Key.Source == source && pair.Key.Kind == kind).Select(pair => (pair.Key.Key, pair.Value))];
        }
    }

    // An event never ends before it started, whatever the clock did (a camera's last-seen time can be ahead of a clock set back).
    private static DateTimeOffset Latest(DateTimeOffset a, DateTimeOffset b) => a >= b ? a : b;

    /// <summary>Writes the event; false when the log did not take it (logged).</summary>
    /// <param name="past">Whether the change is no live one (<see cref="EventStore.Insert"/>).</param>
    private bool Write(BoxEvent e, bool insert, bool past = false)
    {
        try
        {
            if (insert)
            {
                _store.Insert(e, past);
            }
            else
            {
                _store.Update(e, past);
            }

            return true;
        }
        catch (Exception error) when (error is SqliteException or IOException or InvalidOperationException)
        {
            ControlLog.EventNotWritten(_logger, e.Source, e.Kind, error.GetType().Name);
            return false;
        }
    }
}

/// <summary>What a guarded <see cref="OpenEvents.Mark(string, string, string?, string, IReadOnlyDictionary{string, string}, string, Func{BoxEvent, bool})"/> did.</summary>
public enum MarkOutcome
{
    /// <summary>The facts are on the event, written and published.</summary>
    Marked,

    /// <summary>No event is open for the identity, or the open one is another episode.</summary>
    NotOpen,

    /// <summary>The event is open and no longer passes the guard: nothing was changed.</summary>
    Refused,
}
