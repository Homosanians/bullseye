using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Alerts;

/// <summary>Where an event's urgency and its footage keeping come from.</summary>
public enum RulePath
{
    /// <summary>Today's: the alert rules' matches (<c>alert_matches.urgency</c>) and the review items they made alerts.</summary>
    AlertRules,

    /// <summary>The rules on filters, read by <see cref="EventRules"/>: the path the box switches to at the switchover; the alert rules' path goes when the old routes do.</summary>
    FilterRules,
}

/// <summary>
/// The one place the box chooses where its events' urgency and footage keeping come from: the rules on filters since the switchover. The box
/// takes it only once the switchover's re-run has written <see cref="FilterRuleMigration.ResyncKey"/> (<see cref="FilterPaths"/>; <c>RulePathFlipTests</c>):
/// until then, and while the re-run fails, it stays on the alert rules. The switchover built the rules copy's preconditions:
/// <list type="bullet">
/// <item>the re-run of the copy (<see cref="Switchover"/>): the rules made or changed since, the pending ones, and every <c>off_until</c> that
/// came from a mute cleared (a mute is notifications only);</item>
/// <item>each event's verdict kept in the log database (<see cref="VerdictStore"/>), written as it arrives, purged with the event log; no
/// verdicts in memory;</item>
/// <item><see cref="EventRules.Keeping"/> reads the kept verdicts once, never a find and a filter check per row;</item>
/// <item>the urgency read from the verdict wherever <c>alert_matches.urgency</c> was read (the feed's critical lane, the notice's "Critical:",
/// the starting level of subscriptions);</item>
/// <item>the review item's spread decided: only matched events keep alert footage;</item>
/// <item>the rules and their filters cached by revision (<see cref="FilterCache"/>);</item>
/// <item>one rule per filter and kind, guarded in the write.</item>
/// </list>
/// </summary>
public static class RulePaths
{
    public const RulePath Live = RulePath.FilterRules;
}

/// <summary>A test's choice of path for the host it starts (registered as a service), taken as it is; the box registers none and runs <see cref="RulePaths.Live"/>.</summary>
public sealed record RulePathChoice(RulePath Path);

/// <summary>
/// The reader of the rules on filters for the host: each event's urgency and whether it keeps footage, from
/// <c>filter_rules</c> and the filters' in-memory predicates (<see cref="FilterRuleReader"/>; only the filters that carry a rule that acts),
/// read through <see cref="FilterCache"/> (again only when a filter or rule changed). On <see cref="RulePath.FilterRules"/> it checks each event
/// as it starts or is updated (an end brings no new match) and keeps the verdict in <see cref="VerdictStore"/>: once critical or keeping, an
/// event stays so, as a review item never goes back from alert. An event from before the switch has no verdict and is read as today's path
/// left it. On <see cref="RulePath.AlertRules"/> it changes nothing. May be used from several threads at once.
/// </summary>
public sealed class EventRules : IHostedService, IDisposable
{
    private readonly FilterPaths _paths;
    private readonly FilterCache _cache;
    private readonly VerdictStore _verdicts;
    private readonly ObjectStore? _objects;
    private readonly ZoneStore? _zones;
    private readonly SettingsStore _settings;
    private readonly IEventBus? _bus;
    private readonly TimeProvider _time;
    private IDisposable? _subscription;

    /// <summary>What a <c>describes</c> condition reads; null: none passes.</summary>
    public SmartSearch.FilterVectors? Vectors { get; init; }

    /// <summary>Where a Mode condition reads the mode the event started in (<c>events.mode</c>); null: no event has a mode.</summary>
    public EventStore? Events { get; init; }

    public EventRules(FilterPaths paths, FilterCache cache, VerdictStore verdicts, ObjectStore? objects, ZoneStore? zones, SettingsStore settings,
        IEventBus? bus, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(verdicts);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(time);
        _paths = paths;
        _cache = cache;
        _verdicts = verdicts;
        _objects = objects;
        _zones = zones;
        _settings = settings;
        _bus = bus;
        _time = time;
    }

    /// <summary>The path this host runs now.</summary>
    public RulePath Path => _paths.Rules;

    /// <summary>Where the box is in the camera alarms conversion: footage is kept by the rules alone after it.</summary>
    public CameraAlarmsState Alarms => _paths.Alarms;

    /// <summary>When the box switched to the rules on filters; null before (see <see cref="FilterPaths.SwitchedAt"/>).</summary>
    public DateTimeOffset? SwitchedAt => _paths.SwitchedAt;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_bus is not null)
        {
            _subscription = _bus.Subscribe("filter-rules", (change, _) =>
            {
                if (Path == RulePath.FilterRules && Reads(change))
                {
                    Note(change.Event);
                }

                return ValueTask.CompletedTask;
            });
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Whether a change of an event is checked against today's rules: not its end, not what a re-index or the catch-up quietly added to old
    /// footage, which must never give an old event a verdict and so keep its footage, and not a module's part leaving the event.
    /// </summary>
    public static bool Reads(EventChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.Quiet)
        {
            // A correction of the past: no verdict, so no notice and no footage kept for it.
            return false;
        }

        if (Domain.Analysis.FoundLater.Of(change.Event.Data))
        {
            // Never live: no verdict, so no notice and no footage kept for it.
            return false;
        }

        return change.Phase != EventPhase.Ended && !(change.Enrichment && (EventEnrichment.IsQuiet(change.Event.Data) || !EventEnrichment.Has(change.Event.Data)));
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _subscription?.Dispose();
        _subscription = null;
        return Task.CompletedTask;
    }

    public void Dispose() => _subscription?.Dispose();

    /// <summary>The id of the last event checked (a test's way to wait for the reader's queue on the bus).</summary>
    public string? LastNoted { get; private set; }

    /// <summary>Checks the event as it is now against the filters that carry a rule, and keeps the verdict with what it had.</summary>
    public RuleVerdict Note(BoxEvent e) => NoteFull(e).Verdict;

    /// <summary>As <see cref="Note"/>, with the filters carrying a rule that the event passed (kept with the verdict).</summary>
    public StoredVerdict NoteFull(BoxEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        StoredVerdict kept = _verdicts.Note(e.Id, Read(e));
        LastNoted = e.Id;
        return kept;
    }

    /// <summary>
    /// Whether a notice through <paramref name="filterId"/> says "Critical:": the event passed that filter while its critical urgency
    /// rule acted (the kept verdict holds it), as before a match's urgency was its own rule's, not the event's.
    /// </summary>
    public static bool CriticalBy(StoredVerdict verdict, string filterId)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        return verdict.Critical.Contains(filterId, StringComparer.Ordinal);
    }

    /// <summary>Whether the event has a kept verdict (a rule acted on it as it arrived).</summary>
    public bool Seen(string eventId) => _verdicts.Find(eventId) is not null;

    /// <summary>The event's kept verdict; none for an event no rule acted on (or one the log no longer holds).</summary>
    public RuleVerdict Of(string eventId)
    {
        ArgumentNullException.ThrowIfNull(eventId);
        return _verdicts.Find(eventId)?.Verdict ?? RuleVerdict.None;
    }

    /// <summary>
    /// The footage rows with their alert flag from the path: unchanged on today's; on the filters' rules, true where the kept verdict keeps
    /// footage (what was "alert" footage), or, for an event from before the switch, as today's path left it. One read of the kept
    /// verdicts, never one per row.
    /// </summary>
    public IReadOnlyList<EventFootageRow> Keeping(IReadOnlyList<EventFootageRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (Path == RulePath.AlertRules)
        {
            return rows;
        }

        DateTimeOffset switched = _paths.SwitchedAt ?? DateTimeOffset.MaxValue;
        IReadOnlySet<string> keeping = _verdicts.Keeping();
        return [.. rows.Select(row => row with { Alert = (row.EventId is { } id && keeping.Contains(id)) || (row.Alert && row.Start < switched) })];
    }

    private StoredVerdict Read(BoxEvent e)
    {
        DateTimeOffset now = _time.GetUtcNow();
        FilterSnapshot snapshot = _cache.Current();
        if (FilterRuleReader.Carrying(snapshot.Rules, now).Count == 0)
        {
            return StoredVerdict.None;
        }

        (FilterEvent read, FilterContext context) = FilterEvents.Read(e, _objects, _zones, _settings, Vectors, alerting: true, events: Events);
        var passed = new List<string>();
        RuleVerdict verdict = FilterRuleReader.Of(snapshot.Rules, snapshot.Filters, read, context, now, passing: passed.Add);
        string[] critical = [.. passed.Where(filter => snapshot.Rules.Any(rule => rule.FilterId == filter && rule.Acts(now) && rule.Params is UrgencyParams { Critical: true }))];
        if (Domain.Analysis.LateKept.Of(e.Data))
        {
            // Reported only as its track ended: its footage is kept as any event's (a keep rule keeps it), but it takes no critical urgency (no critical
            // lane, no "Critical:"), as it alerts no one.
            verdict = verdict with { Urgency = NoticeLevel.Normal };
            critical = [];
        }

        return new StoredVerdict(verdict, [.. passed.Order(StringComparer.Ordinal)], [.. critical.Order(StringComparer.Ordinal)]);
    }
}
