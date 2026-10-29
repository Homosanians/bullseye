using System.Globalization;
using System.Security.Cryptography;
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
/// event's id, so a change seen twice changes nothing.</item>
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
/// The three ways in run on different threads, so each change of an object and its item is made under one lock; every write is
/// a transaction of its own, and nothing is held across an await.
/// </para>
/// </summary>
public sealed class ProfileMObjects(ObjectStore objects, EventStore events, IEventBus bus, TimeProvider time, ILoggerFactory loggers) : IHostedService, IDisposable
{
    /// <summary>How often the idle rule runs.</summary>
    public static readonly TimeSpan SweepEvery = TimeSpan.FromMinutes(1);

    /// <summary>How often the catch-up runs, after the first at start.</summary>
    public static readonly TimeSpan CatchUpEvery = TimeSpan.FromMinutes(10);

    /// <summary>How far back the catch-up reads the event log.</summary>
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
                        repaired += Apply(e, live: false) ? 1 : 0;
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
                    ObjectRow idle = open with { End = Latest(open.Start, open.LastUpdate), EndReason = ObjectStore.EndedIdle };
                    objects.Upsert(idle);
                    Settle(idle.CameraId, idle.ReviewItemId);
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
            lock (_gate)
            {
                Apply(change.Event, live: true);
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
    /// <param name="live">A change from the bus, handled now; false for the catch-up, which reads the event as the log has it.</param>
    private bool Apply(BoxEvent e, bool live)
    {
        if (e.Source != CameraEventSources.ProfileM || e.CameraId is not { } camera || Label(e) is not { } label)
        {
            return false;
        }

        double? score = Score(e);
        DateTimeOffset seen = live ? time.GetUtcNow() : e.EndUtc ?? e.StartUtc;
        ObjectRow? existing = objects.ByEvent(e.Id);
        if (existing is null)
        {
            var made = new ObjectRow(GlobalIds.New(e.StartUtc, Random), camera, e.Source, label, null, e.StartUtc, e.EndUtc,
                e.EndUtc is null ? null : ObjectStore.EndedByEvent, score, null, e.Id, null, Latest(seen, e.StartUtc));
            Place(made);
            return true;
        }

        ObjectRow changed = existing with { MaxScore = Highest(existing.MaxScore, score), LastUpdate = Latest(existing.LastUpdate, seen) };
        if (e.EndUtc is { } end)
        {
            changed = changed with { End = end, EndReason = ObjectStore.EndedByEvent };
        }
        else if (live && existing.EndReason == ObjectStore.EndedIdle)
        {
            // The idle rule is undone by a change of the event: the same row, open again, in the same item.
            changed = changed with { End = null, EndReason = null };
        }

        if (changed == existing)
        {
            return false;
        }

        objects.Upsert(changed);
        if (changed.End != existing.End)
        {
            Settle(changed.CameraId, changed.ReviewItemId);
        }

        return true;
    }

    /// <summary>Puts a new object in the item its own times choose (<see cref="ReviewGrouping.Choose"/>), then writes it.</summary>
    private void Place(ObjectRow made)
    {
        (ReviewItemRow? before, ReviewItemRow? after) = objects.ItemsAround(made.CameraId, made.Start);
        string itemId;
        switch (ReviewGrouping.Choose(made.Start, made.End, Span(before), Span(after)))
        {
            case ReviewChoice.Into into:
                itemId = into.ItemId;
                ReviewItemRow joined = into.ItemId == before?.Id ? before : after!;
                objects.Upsert(joined with { Start = into.NewStart, End = into.NewEnd });
                break;
            case ReviewChoice.New fresh:
                itemId = GlobalIds.New(fresh.Start, Random);
                objects.Upsert(new ReviewItemRow(itemId, made.CameraId, fresh.Start, fresh.End, ObjectStore.Detection));
                break;
            default:
                throw new InvalidOperationException("Not a review choice.");
        }

        objects.Upsert(made with { ReviewItemId = itemId });
        Settle(made.CameraId, itemId);

        // The item before now has one after it: an open one closes within its bounds.
        if (before is not null && before.Id != itemId)
        {
            Settle(made.CameraId, before.Id);
        }
    }

    /// <summary>
    /// Sets an item's end from its objects: open while one of them is, else the last of their ends; always within
    /// <see cref="ReviewGrouping.Bound"/>, so it spans no more than the maximum length and ends before the camera's next item.
    /// </summary>
    private void Settle(string cameraId, string? itemId)
    {
        if (itemId is null)
        {
            return;
        }

        IReadOnlyList<ObjectRow> members = objects.InItem(itemId);
        DateTimeOffset? start = members.Count == 0 ? null : members.Min(member => member.Start);
        (ReviewItemRow? self, ReviewItemRow? next) = start is { } at ? objects.ItemsAround(cameraId, at) : (null, null);
        if (self is null || self.Id != itemId)
        {
            return;
        }

        DateTimeOffset? end = members.Any(member => member.End is null) ? null : members.Max(member => member.End);
        DateTimeOffset? bounded = ReviewGrouping.Bound(self.Start, end, Span(next));
        if (bounded != self.End)
        {
            objects.Upsert(self with { End = bounded });
        }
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

    private static ReviewSpan? Span(ReviewItemRow? row) => row is null ? null : new ReviewSpan(row.Id, row.Start, row.End);

    private static double? Highest(double? a, double? b) => a is { } x && b is { } y ? Math.Max(x, y) : a ?? b;

    private static DateTimeOffset Latest(DateTimeOffset a, DateTimeOffset b) => a >= b ? a : b;
}
