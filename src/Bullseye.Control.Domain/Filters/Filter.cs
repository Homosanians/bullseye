using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using AlertRule = Bullseye.Control.Domain.Alerts.AlertRule;

namespace Bullseye.Control.Domain.Filters;

/// <summary>Who sees a filter: its owner only, or everyone. Only an admin makes a filter public.</summary>
public enum FilterVisibility
{
    Private,
    Public,
}

/// <summary>
/// A filter: conditions that let through only the events that match them; nothing else lives on it. Subscriptions, rules
/// and later alarms are their own records that point at it. A public filter belongs to the box and keeps <see cref="CreatedBy"/> for the
/// record (it stays when its creator goes); a private one belongs to <see cref="OwnerUserId"/> and goes with them.
/// </summary>
/// <param name="Id">A global id; a migrated rule or view keeps its own, so mutes, marks and matrix rows still name it.</param>
/// <param name="BuiltIn">Null, or one of <see cref="BuiltInFilters"/> (later <c>system:&lt;trigger&gt;</c>).</param>
/// <param name="Conditions">Null when the stored text is one this release cannot read: such a filter matches nothing.</param>
/// <param name="Revision">Raised on every change of the conditions; a notice records the revision it matched.</param>
public sealed record Filter(
    string Id,
    string Name,
    string? OwnerUserId,
    FilterVisibility Visibility,
    string? BuiltIn,
    FilterConditions? Conditions,
    int Revision,
    string? CreatedBy,
    DateTimeOffset Created,
    DateTimeOffset Updated)
{
    /// <summary>
    /// A short note about how the filter came to be, shown with it; null for most. The feed view sync writes one on a feed view whose rule or priority list
    /// filters dropped (owner: each rule is its own filter, and urgent has its own lane).
    /// </summary>
    public string? Note { get; init; }

    /// <summary>
    /// The module whose list the filter was made with, by its id; null for a person's filter and for Bullseye's own. A module's filter is
    /// public and no built-in, is listed in the module's own group, and is renamed and deleted through its list alone.
    /// </summary>
    public string? Module { get; init; }

    /// <summary>The in-memory form: whether the event passes, read through <paramref name="reader"/>'s scope.</summary>
    public bool Passes(FilterEvent e, FilterReader reader, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(reader);
        return Conditions is { } conditions && !Events.RetiredEventKinds.Has(e.Source, e.Kind) && reader.Sees(e) && conditions.Passes(e, context);
    }

    /// <summary>The query form over the events alias <paramref name="e"/>, read through <paramref name="reader"/>'s scope.</summary>
    public string Sql(FilterSqlWriter sql, FilterReader reader, FilterContext context, string e = "e")
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (Conditions is not { } conditions)
        {
            return "0";
        }

        string retired = Events.RetiredEventKinds.NotRetired($"{e}.source", $"{e}.kind");
        return (retired.Length > 0 ? retired + " AND " : string.Empty) + $"{reader.Sql(sql, e)} AND {conditions.Sql(sql, context, e)}";
    }
}

/// <summary>
/// The built-in filters: rows of the same table, not special code. They cannot be deleted, but each user can hide and reorder
/// them. Their ids are fixed, so every box names them alike.
/// </summary>
public static class BuiltInFilters
{
    public const string AllEvents = "all_events";
    public const string Detections = "detections";

    /// <summary>The prefix of a system filter's <c>built_in</c>: <c>system:&lt;trigger&gt;</c>.</summary>
    public const string SystemPrefix = "system:";

    public const string AllEventsId = "00000000000000000000000000000001";
    public const string DetectionsId = "00000000000000000000000000000002";

    /// <summary>All events: no condition.</summary>
    public static FilterConditions AllEventsConditions => FilterConditions.Everything;

    /// <summary>Detections: an event with an object, of any label (a label condition with an empty include list asks for an object).</summary>
    public static FilterConditions DetectionsConditions { get; } = new([new LabelCondition(Pick.Any<string>(), null)]);
}

/// <summary>
/// Today's alert rules and feed views as filter conditions (the first migration). Pure. What a filter cannot hold stays on the old row,
/// which keeps its id: the rule's priority, push, break, armed and enabled go to subscriptions and rules, and a Stays rule's dwell to
/// the dwell condition.
/// </summary>
public static class FilterMigrationMap
{
    /// <summary>
    /// A rule's conditions: its camera, source and kind lists; its labels with <see cref="AlertRule.MinScore"/> as the least confidence; its
    /// zones, with the whole picture while a PTZ camera is turned whatever the rule's <see cref="AlertRule.PtzAwayWholeFrame"/> (the filters'
    /// default since 2026-11-22: a re-run of the copy never silences a filter); its schedule as hours of the week. A rule only ever matched objects, so its
    /// filter asks for one. The built-in camera events rule matched the cameras' own events, never our detector's.
    /// </summary>
    public static FilterConditions FromRule(AlertRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        RuleConditions conditions = rule.Conditions;
        var all = new List<FilterCondition>();
        if (!conditions.Cameras.IsAny)
        {
            all.Add(new CameraCondition(conditions.Cameras));
        }

        if (rule.Builtin == BuiltinRules.CameraEvents)
        {
            all.Add(new SourceCondition(new Pick<string>(
                conditions.Sources.Include,
                [.. conditions.Sources.LeaveOut.Union([AnalysisSources.ServerAnalytics, AnalysisSources.ServerMotion], StringComparer.Ordinal)])));
        }
        else if (!conditions.Sources.IsAny)
        {
            all.Add(new SourceCondition(conditions.Sources));
        }

        if (!conditions.Kinds.IsAny)
        {
            all.Add(new KindCondition(conditions.Kinds));
        }

        bool onObjects = rule.Builtin is null;
        if (!conditions.Labels.IsAny || rule.MinScore is not null || onObjects && conditions.Zones.IsAny)
        {
            all.Add(new LabelCondition(conditions.Labels, rule.MinScore));
        }

        if (!conditions.Zones.IsAny)
        {
            all.Add(new ZoneCondition(conditions.Zones));
        }

        if (rule.Schedule is { } schedule)
        {
            all.Add(new TimeCondition(schedule));
        }

        return new FilterConditions(all);
    }

    /// <summary>
    /// A rule's conditions with the facts the first migration lacked, so that the filter matches what the rule matched:
    /// <list type="bullet">
    /// <item>Enters with zones: the zones, and "entered them moving" (<see cref="MovingCondition"/>, with the PTZ whole picture);</item>
    /// <item>Enters with no zone: the zones left out, and the first confirmed step (<see cref="FirstStepCondition"/>);</item>
    /// <item>Stays: the zones (or none), and the dwell of N seconds (<see cref="DwellCondition"/>);</item>
    /// <item>the schedule moves from the event's start into that fact condition, read at the moment of the match;</item>
    /// <item>the built-in camera events rule is <see cref="CountedCondition"/> alone: today it reads the settings, never its stored lists.</item>
    /// </list>
    /// </summary>
    public static FilterConditions WithFacts(AlertRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (rule.Builtin == BuiltinRules.CameraEvents)
        {
            return new FilterConditions([new CountedCondition()]);
        }

        RuleConditions conditions = rule.Conditions;
        IReadOnlyList<ZonePick> zones = conditions.Zones.Include;
        IReadOnlyList<ZonePick>? leaveOut = conditions.Zones.LeaveOut.Count > 0 ? conditions.Zones.LeaveOut : null;

        // The zones left out move into the fact condition, read at the moment of the match; the zone condition keeps the rule's own zones.
        List<FilterCondition> all =
        [
            .. FromRule(rule).All.Where(condition => condition is not TimeCondition).Select(condition => condition is ZoneCondition zone
                ? (zones.Count > 0 ? zone with { Zones = Pick.Only([.. zones]) } : null)
                : condition).OfType<FilterCondition>(),
        ];
        if (!all.Any(condition => condition is LabelCondition or ZoneCondition))
        {
            // A rule only ever matched objects: with its zone condition gone, its label condition asks for one.
            all.Add(new LabelCondition(conditions.Labels, rule.MinScore));
        }

        if (rule.Trigger.Kind == RuleTriggerKind.Stays)
        {
            // A Stays rule without its seconds never matched (the editor refuses it): its filter matches nothing, as an OR group of none.
            all.Add(rule.Trigger.StaysSeconds is > 0 and var seconds ? new DwellCondition(zones, seconds, rule.Schedule, rule.MinScore, leaveOut) : new AnyOfCondition([]));
        }
        else if (zones.Count == 0)
        {
            all.Add(new FirstStepCondition(rule.Schedule, rule.MinScore, leaveOut));
        }
        else
        {
            all.Add(new MovingCondition(zones, rule.Schedule, MinScore: rule.MinScore, LeaveOut: leaveOut));
        }

        return new FilterConditions(all);
    }

    /// <summary>
    /// A view's conditions: its camera, zone, label, source and kind lists, over detections (a view listed detections under its filter). Its
    /// rule and priority lists are not carried: the detections a view listed never read them.
    /// </summary>
    public static FilterConditions FromView(FeedFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        RuleConditions conditions = filter.Conditions;
        var all = new List<FilterCondition>();
        if (!conditions.Cameras.IsAny)
        {
            all.Add(new CameraCondition(conditions.Cameras));
        }

        if (!conditions.Sources.IsAny)
        {
            all.Add(new SourceCondition(conditions.Sources));
        }

        if (!conditions.Kinds.IsAny)
        {
            all.Add(new KindCondition(conditions.Kinds));
        }

        all.Add(new LabelCondition(conditions.Labels, null));
        if (!conditions.Zones.IsAny)
        {
            all.Add(new ZoneCondition(conditions.Zones));
        }

        return new FilterConditions(all);
    }
}
