using System.Collections.Concurrent;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Alerts;

/// <summary>Where an event's priority and its footage keeping come from (F4).</summary>
public enum RulePath
{
    /// <summary>Today's: the alert rules' matches (<c>alert_matches.priority</c>) and the review items they made alerts.</summary>
    AlertRules,

    /// <summary>The rules on filters (R5), read by <see cref="EventRules"/>: the path the box switches to in F5; today's goes in F8.</summary>
    FilterRules,
}

/// <summary>
/// The one place the box chooses where its events' priority and footage keeping come from (F4). It stays on the alert rules until F5: until then
/// the old routes still write the rules and the mutes, which the filters' rules would not see. Before F5 flips it (<c>RulePathFlipTests</c>
/// guards this):
/// <list type="number">
/// <item>re-run the copy under a new key (<see cref="FilterRuleMigration.ResyncKey"/>): the rules made or changed since F4's copy (their
/// priority, on or off), the rules in <see cref="SubscriptionMigration.PendingKey"/>, and clearing any <c>off_until</c> that came from a mute (owner,
/// 2026-11-06: a mute is notifications only);</item>
/// <item>keep each event's verdict where a restart does not lose it (an add-only column or table in the log database), written as the event
/// arrives and purged with the event log, so the footage set reads it with its rows instead of checking filters for every row of the log at
/// each rebuild;</item>
/// <item>bound or evict the verdicts in memory (<c>_verdicts</c> grows with no eviction today);</item>
/// <item>stop <see cref="Keeping"/>'s fallback from costing a find and a full read per row after a restart (it reads the kept verdict instead);</item>
/// <item>read the priority from the verdict wherever <c>alert_matches.priority</c> is read today (the feed's urgent lane, the notice's
/// "Urgent:", the starting level of subscriptions);</item>
/// <item>decide the review item spread: today every object grouped into an alert review item keeps alert footage, also one no rule matched
/// (<c>FilterRuleParityTests</c> lists it); on the filters' rules only the events a keep-footage rule's filter passed do.</item>
/// <item>cache the rules and their filters by revision: each <see cref="Note"/> reads every rule and filter again, as F3's subscription path
/// does;</item>
/// <item>a UNIQUE (filter_id, kind) on <c>filter_rules</c>, or a guard against duplicates in <see cref="FilterRuleStore.Add"/>, before F5's
/// routes write rules.</item>
/// </list>
/// </summary>
public static class RulePaths
{
    public const RulePath Live = RulePath.AlertRules;
}

/// <summary>A test's choice of path for the host it starts (registered as a service); the box registers none and runs <see cref="RulePaths.Live"/>.</summary>
public sealed record RulePathChoice(RulePath Path);

/// <summary>
/// The reader of the rules on filters for the host (F4): each event's priority and whether it keeps footage, from
/// <c>filter_rules</c> and the filters' in-memory predicates (<see cref="FilterRuleReader"/>; R7: only the filters that carry a rule that acts).
/// On <see cref="RulePath.FilterRules"/> it checks each event as it starts or is updated (an end brings no new match) and keeps the verdict: once
/// urgent or keeping, an event stays so, as a review item never goes back from alert. An event it has not seen (one from before a restart) is
/// read as the log holds it now. On <see cref="RulePath.AlertRules"/> it changes nothing. May be used from several threads at once.
/// </summary>
public sealed class EventRules : IHostedService, IDisposable
{
    private readonly ConcurrentDictionary<string, RuleVerdict> _verdicts = new(StringComparer.Ordinal);
    private readonly FilterRuleStore _rules;
    private readonly FilterStore _filters;
    private readonly EventStore _events;
    private readonly ObjectStore? _objects;
    private readonly ZoneStore? _zones;
    private readonly SettingsStore _settings;
    private readonly IEventBus? _bus;
    private readonly TimeProvider _time;
    private IDisposable? _subscription;

    public EventRules(RulePath path, FilterRuleStore rules, FilterStore filters, EventStore events, ObjectStore? objects, ZoneStore? zones,
        SettingsStore settings, IEventBus? bus, TimeProvider time)
    {
        Path = path;
        _rules = rules;
        _filters = filters;
        _events = events;
        _objects = objects;
        _zones = zones;
        _settings = settings;
        _bus = bus;
        _time = time;
    }

    /// <summary>The path this host runs.</summary>
    public RulePath Path { get; }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (Path == RulePath.FilterRules && _bus is not null)
        {
            _subscription = _bus.Subscribe("filter-rules", (change, _) =>
            {
                if (change.Phase != EventPhase.Ended)
                {
                    Note(change.Event);
                }

                return ValueTask.CompletedTask;
            });
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _subscription?.Dispose();
        _subscription = null;
        return Task.CompletedTask;
    }

    public void Dispose() => _subscription?.Dispose();

    /// <summary>Checks the event as it is now against the filters that carry a rule, and keeps the verdict with what it had.</summary>
    public RuleVerdict Note(BoxEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        RuleVerdict now = Read(e);
        return _verdicts.AddOrUpdate(e.Id, now, (_, before) => before.With(now));
    }

    /// <summary>Whether the event was checked as it arrived (its verdict is kept).</summary>
    public bool Seen(string eventId) => _verdicts.ContainsKey(eventId);

    /// <summary>The event's verdict: as kept since it arrived, or read as the log holds it now; none for an event the log no longer holds.</summary>
    public RuleVerdict Of(string eventId)
    {
        ArgumentNullException.ThrowIfNull(eventId);
        if (_verdicts.TryGetValue(eventId, out RuleVerdict kept))
        {
            return kept;
        }

        return _events.Find(eventId) is { } e ? Read(e) : RuleVerdict.None;
    }

    /// <summary>
    /// The footage rows with their alert flag from the path: unchanged on today's; on the filters' rules, true where a keep-footage rule's filter
    /// passed the event (the "alert" footage).
    /// </summary>
    public IReadOnlyList<EventFootageRow> Keeping(IReadOnlyList<EventFootageRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (Path == RulePath.AlertRules)
        {
            return rows;
        }

        return [.. rows.Select(row => row with { Alert = row.EventId is { } id && Of(id).KeepsFootage })];
    }

    private RuleVerdict Read(BoxEvent e)
    {
        DateTimeOffset now = _time.GetUtcNow();
        IReadOnlyList<FilterRule> rules = _rules.All();
        if (FilterRuleReader.Carrying(rules, now).Count == 0)
        {
            return RuleVerdict.None;
        }

        Dictionary<string, Filter> filters = _filters.All().ToDictionary(filter => filter.Id, StringComparer.Ordinal);
        (FilterEvent read, FilterContext context) = FilterEvents.Read(e, _objects, _zones, _settings);
        return FilterRuleReader.Of(rules, filters, read, context, now);
    }
}
