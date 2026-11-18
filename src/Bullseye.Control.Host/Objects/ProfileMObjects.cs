using System.Globalization;
using System.Security.Cryptography;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Objects;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Objects;

/// <summary>
/// Records an object, and places it in a review item, for each Profile M event of a camera that names an object class (decision
/// 56; D18, D19). The object keeps its event's source and times: sources are linked, never merged. It writes only <c>objects</c>
/// and <c>review_items</c>, never an event.
/// <list type="bullet">
/// <item>From the bus: a start makes the object, an update raises its score, an end sets its end. Each change is applied by the
/// event's id, so a start or an end seen twice changes nothing; an update seen twice moves only the object's last update, since
/// an update is the event's sign of life and the bus gives no way to tell a repeat from a new one.</item>
/// <item>Every <see cref="SweepEvery"/>, the idle rule ends an open object with no update for <see cref="ReviewGrouping.StaleAfter"/>
/// at its last update; a later change of its event reopens the same row, or sets its real end.</item>
/// <item>At start and every <see cref="CatchUpEvery"/>, the catch-up reads the Profile M events of the last <see cref="CatchUpWindow"/>
/// and repairs what the bus lost (it drops a slow subscriber's oldest changes): it makes the missing objects and sets the end and
/// score each event holds.</item>
/// </list>
/// <para>
/// When an object last changed (<c>updated_ms</c>) is when the box handled a change of its event; the catch-up, which cannot know
/// that, uses the event's end (its start while it is open) and never moves the time forward past what is stored. So it never
/// reopens an object the idle rule ended while its event is still open: the event's own <c>updated_ms</c> moves each time the
/// camera is heard, not when the object changes.
/// </para>
/// <para>
/// This service only maps an event to its object's row. Grouping is <see cref="ObjectStore"/>'s: each placement or change of an
/// object is one transaction of the log database's writer, with its item's neighbours read inside it, so items never overlap
/// whichever source writes. The three ways in here run on different threads, and each reads an object, decides and writes it, so
/// they take one lock as well: without it, the catch-up could write back an object it read before the bus ended it. Nothing is held
/// across an await.
/// </para>
/// </summary>
public sealed class ProfileMObjects(ObjectStore objects, EventStore events, IEventBus bus, TimeProvider time, ILoggerFactory loggers) : IHostedService, IDisposable
{
    /// <summary>How often the idle rule runs.</summary>
    public static readonly TimeSpan SweepEvery = TimeSpan.FromMinutes(1);

    /// <summary>How often the catch-up runs, after the first at start.</summary>
    public static readonly TimeSpan CatchUpEvery = TimeSpan.FromMinutes(10);

    /// <summary>
    /// How far back the catch-up reads the event log, by the events' start: an event that started earlier is never repaired. That
    /// leaves out no lost end in practice: a camera event stays open at most <c>events.max_duration</c> (10 min by default, 2 h at
    /// most, <c>SettingLimits.MaxEventDuration</c>), after which the box ends it, so an event that started a day ago ended at least
    /// 22 h ago and every catch-up since has seen its end. Only one whose every catch-up of those hours failed keeps a lost end.
    /// </summary>
    public static readonly TimeSpan CatchUpWindow = TimeSpan.FromHours(24);

    /// <summary>How many events the catch-up reads at a time.</summary>
    public const int CatchUpPage = 500;

    /// <summary>The part of the window the catch-up holds in memory at once, to place its events oldest first.</summary>
    public static readonly TimeSpan CatchUpSlice = TimeSpan.FromHours(1);

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private readonly Lock _gate = new();
    private readonly ILogger _logger = loggers.CreateLogger(ControlLog.HostCategory);
    private IDisposable? _subscription;
    private ITimer? _catchUp;
    private ITimer? _sweep;

    /// <summary>Called once a change from the bus has been handled; a test waits on it.</summary>
    internal Action<EventChange>? Handled { get; set; }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Listening first, so that a change published while the first catch-up reads is not missed by both.
        _subscription = bus.Subscribe("objects", OnChange);
        _catchUp = time.CreateTimer(_ => CatchUpNow(), null, TimeSpan.Zero, CatchUpEvery);
        _sweep = time.CreateTimer(_ => SweepNow(), null, SweepEvery, SweepEvery);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Dispose();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _sweep?.Dispose();
        _catchUp?.Dispose();
        _subscription?.Dispose();
    }

    /// <summary>The catch-up the timer runs; a test runs it without waiting.</summary>
    internal void CatchUpNow()
    {
        long started = time.GetTimestamp();
        int read = 0;
        int repaired = 0;
        try
        {
            // Oldest first, a slice at a time (the log lists newest first): an object is placed after those that came before it,
            // so an end the bus lost closes an item before a later object would join it while it looked open. Each kind of the source
            // is read on its own, down events_by_type from the slice's end (ids begin with the start time), and stops at the first
            // event older than the slice: no read walks the rest of the log. The last slice also takes an event a camera's clock put
            // after now.
            DateTimeOffset now = time.GetUtcNow();
            string[] kinds = [.. events.Kinds().Where(k => k.Source == CameraEventSources.ProfileM).Select(k => k.Kind).Distinct(StringComparer.Ordinal)];
            for (DateTimeOffset from = now - CatchUpWindow; from < now; from += CatchUpSlice)
            {
                string? end = from + CatchUpSlice >= now ? null : EventIds.Prefix(from + CatchUpSlice);
                var slice = new List<BoxEvent>();
                foreach (string kind in kinds)
                {
                    ReadSlice(kind, from, end, slice);
                }

                slice.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
                foreach (BoxEvent e in slice)
                {
                    read++;
                    lock (_gate)
                    {
                        repaired += Apply(e, null) ? 1 : 0;
                    }
                }
            }

            long milliseconds = (long)time.GetElapsedTime(started).TotalMilliseconds;
            ControlLog.ObjectsCaughtUp(_logger, repaired > 0 ? LogLevel.Information : LogLevel.Debug, read, repaired, milliseconds);
        }
        catch (Exception error) when (error is SqliteException or IOException or InvalidOperationException)
        {
            ControlLog.ObjectsNotCaughtUp(_logger, read, error.GetType().Name);
        }
    }

    /// <summary>The idle rule the timer runs; a test runs it without waiting.</summary>
    internal void SweepNow()
    {
        try
        {
            int ended = 0;
            lock (_gate)
            {
                foreach (ObjectRow open in objects.StaleOpen(time.GetUtcNow() - ReviewGrouping.StaleAfter))
                {
                    // Our detector's objects end with their tracks, or when the AI host restarts (1d Task 13), never by this rule.
                    if (open.Source == AnalysisSources.ServerAnalytics)
                    {
                        continue;
                    }

                    ObjectRow idle = open with { End = Latest(open.Start, open.LastUpdate), EndReason = ObjectStore.EndedIdle };
                    objects.Upsert(idle);
                    ended++;
                }
            }

            if (ended > 0)
            {
                ControlLog.ObjectsEndedIdle(_logger, ended, (int)ReviewGrouping.StaleAfter.TotalMinutes);
            }
        }
        catch (Exception error) when (error is SqliteException or IOException or InvalidOperationException)
        {
            ControlLog.ObjectsNotSwept(_logger, error.GetType().Name);
        }
    }

    /// <summary>Adds the Profile M events of <paramref name="kind"/> that started at or after <paramref name="from"/> and have ids below <paramref name="end"/> (every one when null).</summary>
    private void ReadSlice(string kind, DateTimeOffset from, string? end, List<BoxEvent> slice)
    {
        string? below = end;
        while (true)
        {
            IReadOnlyList<BoxEvent> page = events.List(new EventQuery(null, null, CameraEventSources.ProfileM, kind, null, below, CatchUpPage));
            foreach (BoxEvent e in page)
            {
                if (e.StartUtc < from)
                {
                    return;
                }

                slice.Add(e);
            }

            if (page.Count < CatchUpPage)
            {
                return;
            }

            below = page[^1].Id;
        }
    }

    private ValueTask OnChange(EventChange change, CancellationToken cancellationToken)
    {
        try
        {
            // A module's results say nothing of the track: an update here is the event's sign of life, and would open an idle object again.
            if (!change.Enrichment)
            {
                lock (_gate)
                {
                    Apply(change.Event, change.Phase);
                }
            }
        }
        catch (Exception error) when (error is SqliteException or IOException or InvalidOperationException)
        {
            ControlLog.ObjectChangeNotApplied(_logger, error.GetType().Name);
        }

        Handled?.Invoke(change);
        return ValueTask.CompletedTask;
    }

    /// <summary>Makes or changes the object of <paramref name="e"/>; true when a row was written. Called under the lock.</summary>
    /// <param name="phase">The change from the bus, handled now; null for the catch-up, which reads the event as the log has it.</param>
    private bool Apply(BoxEvent e, EventPhase? phase)
    {
        if (e.Source != CameraEventSources.ProfileM || e.CameraId is not { } camera || Label(e) is not { } label)
        {
            return false;
        }

        double? score = Score(e);
        DateTimeOffset now = time.GetUtcNow();
        ObjectRow? existing = objects.ByEvent(e.Id);
        if (existing is null)
        {
            DateTimeOffset seen = phase is null ? e.EndUtc ?? e.StartUtc : now;
            ObjectRow placed = objects.Place(new ObjectRow(GlobalIds.New(e.StartUtc, Random), camera, e.Source, label, null, e.StartUtc, e.EndUtc,
                e.EndUtc is null ? null : ObjectStore.EndedByEvent, score, null, e.Id, null, Latest(seen, e.StartUtc)));
            if (placed.EndReason == ObjectStore.EndedByEvent)
            {
                // First seen ended (its start was lost, or the catch-up repairs it): D16's reverse link all the same (1d Task 13).
                objects.LinkSameMoment(placed);
            }

            return true;
        }

        ObjectRow changed = existing with { MaxScore = Highest(existing.MaxScore, score) };
        if (e.EndUtc is { } end)
        {
            changed = changed with { End = end, EndReason = ObjectStore.EndedByEvent };
        }
        else if (phase is not null && existing.EndReason == ObjectStore.EndedIdle)
        {
            // The idle rule is undone by a change of the event: the same row, open again, in the same item.
            changed = changed with { End = null, EndReason = null };
        }

        // The last update moves with an update, the event's sign of life, and with a change that tells something new. A start or an
        // end seen again tells nothing, and the catch-up never moves it past the event's own times.
        if (phase is EventPhase.Updated || (phase is not null && changed != existing))
        {
            changed = changed with { LastUpdate = Latest(existing.LastUpdate, now) };
        }
        else if (phase is null)
        {
            changed = changed with { LastUpdate = Latest(existing.LastUpdate, e.EndUtc ?? e.StartUtc) };
        }

        if (changed == existing)
        {
            return false;
        }

        // The write settles the object's item in the same transaction.
        objects.Upsert(changed);
        if (changed.EndReason == ObjectStore.EndedByEvent && existing.EndReason != ObjectStore.EndedByEvent)
        {
            // D16's reverse direction (1d Task 13): the ended object is linked to our detector's of the same moment.
            objects.LinkSameMoment(changed);
        }

        return true;
    }

    /// <summary>The object class an event names: its <c>objectClass</c>, or its kind when that is one; null when it names none.</summary>
    private static string? Label(BoxEvent e) =>
        e.Data.TryGetValue(CameraEventData.ObjectClass, out string? named) && named.Length > 0 ? named
        : CameraEventKinds.IsObjectClass(e.Kind) ? e.Kind
        : null;

    /// <summary>The event's confidence when it is from 0 to 1; null otherwise.</summary>
    private static double? Score(BoxEvent e) =>
        e.Data.TryGetValue(CameraEventData.Confidence, out string? text)
        && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
        && value is >= 0 and <= 1
            ? value
            : null;

    private static double? Highest(double? a, double? b) => a is { } x && b is { } y ? Math.Max(x, y) : a ?? b;

    private static DateTimeOffset Latest(DateTimeOffset a, DateTimeOffset b) => a >= b ? a : b;
}
