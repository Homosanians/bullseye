using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;

namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// One condition of a filter (R2): a record with two forms, a query over <c>events</c> (the feed, Search and the past) and an
/// in-memory predicate over one <see cref="FilterEvent"/> (subscriptions and rules as events arrive). Both forms must agree on every event:
/// the shared table of <c>FilterConditionEquivalenceTests</c> checks them, and a kind without its rows there does not merge. Kinds are only
/// ever added; each has its <see cref="Kind"/> name in the stored JSON.
/// </summary>
public abstract record FilterCondition
{
    /// <summary>The kind as the stored JSON names it.</summary>
    public abstract string Kind { get; }
}

/// <summary>A condition on the event itself: its camera, source, kind, time or mode.</summary>
public abstract record EventCondition : FilterCondition
{
    /// <summary>The in-memory form.</summary>
    public abstract bool Passes(FilterEvent e, FilterContext context);

    /// <summary>The query form over the events alias <paramref name="e"/>.</summary>
    public abstract string Sql(FilterSqlWriter sql, FilterContext context, string e);
}

/// <summary>
/// A condition on one object of the event: its label and score, the zones it entered. The object conditions of one AND group bind to the
/// same object ("a person in the Porch" is one object, as an alert rule matched it), and an event passes them when some object passes all.
/// An event without objects passes none.
/// </summary>
public abstract record ObjectCondition : FilterCondition
{
    /// <summary>The in-memory form over one object.</summary>
    public abstract bool Passes(FilterObject o, FilterContext context);

    /// <summary>The query form over the objects alias <paramref name="o"/>.</summary>
    public abstract string Sql(FilterSqlWriter sql, FilterContext context, string o);
}

/// <summary>The event's camera: in the include list (none is any), not in the leave-out list. An event about no camera fails an include and passes a leave-out.</summary>
public sealed record CameraCondition(Pick<string> Cameras) : EventCondition
{
    public const string Name = "camera";

    public override string Kind => Name;

    public override bool Passes(FilterEvent e, FilterContext context) => Picks.In(Cameras, e?.CameraId);

    public override string Sql(FilterSqlWriter sql, FilterContext context, string e) => Picks.Sql(sql, Cameras, $"{e}.camera_id");
}

/// <summary>The event's source (<c>server_analytics</c>, <c>onvif_profile_m</c>, <c>system</c>…).</summary>
public sealed record SourceCondition(Pick<string> Sources) : EventCondition
{
    public const string Name = "source";

    public override string Kind => Name;

    public override bool Passes(FilterEvent e, FilterContext context) => Picks.In(Sources, e?.Source);

    public override string Sql(FilterSqlWriter sql, FilterContext context, string e) => Picks.Sql(sql, Sources, $"{e}.source");
}

/// <summary>The event's kind (for our detector's events, the object's label; for a camera's, its event type).</summary>
public sealed record KindCondition(Pick<string> Kinds) : EventCondition
{
    public const string Name = "kind";

    public override string Kind => Name;

    public override bool Passes(FilterEvent e, FilterContext context) => Picks.In(Kinds, e?.Kind);

    public override string Sql(FilterSqlWriter sql, FilterContext context, string e) => Picks.Sql(sql, Kinds, $"{e}.kind");
}

/// <summary>
/// The hours of the week the event starts in, on the box's wall clock (<c>time.zone</c>), so an hour follows the clock across a daylight-saving
/// change: an alert rule's schedule, a filter's "only at night".
/// </summary>
public sealed record TimeCondition(WeekSchedule Hours) : EventCondition
{
    public const string Name = "time";

    public override string Kind => Name;

    public override bool Passes(FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(context);
        return Hours.IsOn(e.Start, context.BoxZone);
    }

    public override string Sql(FilterSqlWriter sql, FilterContext context, string e)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(context);
        return $"{FilterSqlWriter.WeekOnFunction}({sql.Value(string.Concat(Hours.Days))}, {e}.start_ms, {sql.Value(context.BoxZone.Id)}) = 1";
    }
}

/// <summary>
/// The mode the event started in (Home and Away, spec 2026-11-23): <c>events.mode</c>, stamped once as the event is written, so an event that
/// runs past a switch keeps its mode. Only an include list (one mode or more); an event from before modes existed has no mode and passes
/// none, in both forms.
/// </summary>
public sealed record ModeCondition(Pick<string> Modes) : EventCondition
{
    public const string Name = "mode";

    public override string Kind => Name;

    public override bool Passes(FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        return e.Mode is { } mode && Modes.Include.Contains(mode, StringComparer.Ordinal);
    }

    public override string Sql(FilterSqlWriter sql, FilterContext context, string e)
    {
        ArgumentNullException.ThrowIfNull(sql);
        return Modes.Include.Count == 0 ? "0" : $"({e}.mode IS NOT NULL AND {e}.mode IN ({sql.List(Modes.Include)}))";
    }
}

/// <summary>
/// An OR group ("a list of conditions joined by AND, with OR groups"): the event passes when it passes every condition of any one
/// group. Each group binds its own object conditions. A group holds no OR group of its own.
/// </summary>
public sealed record AnyOfCondition(IReadOnlyList<IReadOnlyList<FilterCondition>> Groups) : EventCondition
{
    public const string Name = "any_of";

    public override string Kind => Name;

    public override bool Passes(FilterEvent e, FilterContext context) => Groups.Any(group => FilterGroup.Passes(group, e, context));

    public override string Sql(FilterSqlWriter sql, FilterContext context, string e) =>
        Groups.Count == 0 ? "0" : "(" + string.Join(" OR ", Groups.Select(group => FilterGroup.Sql(group, sql, context, e))) + ")";
}

/// <summary>
/// The object's label (an empty include list is any label, so the condition alone asks for an object: the built-in Detections) and its least
/// confidence. <see cref="MinConfidence"/> null inherits what the detector kept (the camera's threshold); a value only raises it,
/// except that with <c>detection.keep_weak</c> on it may go down to the floor: a group with a least confidence of its own lets weak detections
/// through (F7, <see cref="FilterGroup.AdmitsWeak"/>). An object without a score fails a least confidence.
/// </summary>
public sealed record LabelCondition(Pick<string> Labels, double? MinConfidence) : ObjectCondition
{
    public const string Name = "label";

    public override string Kind => Name;

    public override bool Passes(FilterObject o, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(o);
        return Picks.In(Labels, o.Label) && (MinConfidence is not { } min || o.Score is { } score && score >= min);
    }

    public override string Sql(FilterSqlWriter sql, FilterContext context, string o)
    {
        ArgumentNullException.ThrowIfNull(sql);
        string labels = Picks.Sql(sql, Labels, $"{o}.label");
        string score = MinConfidence is { } min ? $"{o}.max_score >= {sql.Value(min)}" : string.Empty;
        return FilterGroup.And([labels, score]);
    }
}

/// <summary>
/// The zones the object entered: one of the included (none is any), none of the left out. Zones are named by id or by name, the names read
/// against the zones of the moment (<see cref="FilterContext.ZoneIds"/>); an included name no zone has passes nothing. With
/// <see cref="WholeFrameWhenPtzAway"/> (the default since 2026-11-22, owner: "during PTZ, detections should still become events"), an object
/// seen while its PTZ camera was turned away from its home view (D26; where it points not known counts as turned) passes the included zones
/// on the cameras that own one of them: the whole picture stands for the zones there. Off, the filter stays silent while the camera is turned.
/// </summary>
public sealed record ZoneCondition(Pick<ZonePick> Zones, bool WholeFrameWhenPtzAway = true) : ObjectCondition
{
    public const string Name = "zone";

    public override string Kind => Name;

    public override bool Passes(FilterObject o, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(o);
        ArgumentNullException.ThrowIfNull(context);

        // Turned now, on a camera that owns an included zone: the whole picture, and nothing left out (the whole picture left out would silence all).
        if (WholeFrameWhenPtzAway && Zones.Include.Count > 0 && o.PtzAway && o.CameraId is { } camera
            && context.CamerasOf(Zones.Include).Contains(camera, StringComparer.Ordinal))
        {
            return true;
        }

        IReadOnlyList<string> leaveOut = context.ZoneIds(Zones.LeaveOut);
        if (o.ZonesEntered.Any(zone => leaveOut.Contains(zone, StringComparer.Ordinal)))
        {
            return false;
        }

        if (Zones.Include.Count == 0)
        {
            return true;
        }

        IReadOnlyList<string> include = context.ZoneIds(Zones.Include);
        return o.ZonesEntered.Any(zone => include.Contains(zone, StringComparer.Ordinal));
    }

    public override string Sql(FilterSqlWriter sql, FilterContext context, string o)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(context);
        var parts = new List<string>();
        if (Zones.Include.Count > 0)
        {
            IReadOnlyList<string> include = context.ZoneIds(Zones.Include);
            parts.Add(include.Count == 0 ? "0" : $"EXISTS (SELECT 1 FROM json_each({o}.zones_entered) WHERE value IN ({sql.List(include)}))");
        }

        IReadOnlyList<string> leaveOut = context.ZoneIds(Zones.LeaveOut);
        if (leaveOut.Count > 0)
        {
            parts.Add($"NOT EXISTS (SELECT 1 FROM json_each({o}.zones_entered) WHERE value IN ({sql.List(leaveOut)}))");
        }

        string zoned = FilterGroup.And(parts);
        IReadOnlyList<string> cameras = WholeFrameWhenPtzAway && Zones.Include.Count > 0 ? context.CamerasOf(Zones.Include) : [];
        return cameras.Count == 0 ? zoned : $"(({o}.ptz_away = 1 AND {o}.camera_id IN ({sql.List(cameras)})) OR {zoned})";
    }
}

/// <summary>An include and leave-out list over one value, in both forms.</summary>
internal static class Picks
{
    /// <summary>In the include list (none is any; null fails it) and not in the leave-out list (null passes it).</summary>
    public static bool In(Pick<string> pick, string? value) =>
        (pick.Include.Count == 0 || value is not null && pick.Include.Contains(value, StringComparer.Ordinal))
        && (value is null || !pick.LeaveOut.Contains(value, StringComparer.Ordinal));

    public static string Sql(FilterSqlWriter sql, Pick<string> pick, string column)
    {
        var parts = new List<string>();
        if (pick.Include.Count > 0)
        {
            parts.Add($"{column} IN ({sql.List(pick.Include)})");
        }

        if (pick.LeaveOut.Count > 0)
        {
            parts.Add($"({column} IS NULL OR {column} NOT IN ({sql.List(pick.LeaveOut)}))");
        }

        return parts.Count == 0 ? string.Empty : FilterGroup.And(parts);
    }
}

/// <summary>
/// One AND group in both forms: its event conditions each, and its object conditions bound to one object. A weak detection (F7) passes only a
/// group that <see cref="AdmitsWeak"/>.
/// </summary>
internal static class FilterGroup
{
    /// <summary>
    /// Whether the group lets a weak detection through (F7): it asks for a least confidence of its own, which is the only way a filter asks
    /// below the camera's threshold, or it holds OR groups, which each decide for themselves. Every other group, an empty one (All events)
    /// included, sees only what passes the camera's threshold, as every screen did before weak detections were kept.
    /// </summary>
    public static bool AdmitsWeak(IReadOnlyList<FilterCondition> group) =>
        group.Any(condition => condition is LabelCondition { MinConfidence: not null } or AnyOfCondition);

    public static bool Passes(IReadOnlyList<FilterCondition> group, FilterEvent e, FilterContext context) => Passes(group, e, context, AdmitsWeak(group));

    /// <summary>
    /// The in-memory form of a part of a group: <paramref name="admitsWeak"/> is the whole group's <see cref="AdmitsWeak"/>, so a part that
    /// leaves some conditions aside (the live filters' wake) agrees with the query form on weak detections.
    /// </summary>
    public static bool Passes(IReadOnlyList<FilterCondition> group, FilterEvent e, FilterContext context, bool admitsWeak, bool bound = false)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Weak && !admitsWeak)
        {
            return false;
        }

        bool binds = bound || Binds(group);
        bool handsDown = InheritedBy(group, bound);
        var onObject = new List<ObjectCondition>();
        foreach (FilterCondition condition in group)
        {
            switch (condition)
            {
                // An OR group's groups inherit a read this group holds itself: "person, red top, in the Gate or the Door zone" (1g D4).
                case AnyOfCondition anyOf when !anyOf.Groups.Any(inner => Passes(inner, e, context, AdmitsWeak(inner), handsDown)):
                    return false;
                case AnyOfCondition:
                    break;
                case EventCondition onEvent when !onEvent.Passes(e, context):
                    return false;
                case ObjectCondition objectCondition:
                    onObject.Add(objectCondition);
                    break;
            }
        }

        return onObject.Count == 0 || ObjectsOf(e, binds).Any(o => onObject.All(condition => condition.Passes(o, context)));
    }

    /// <summary>
    /// Whether the group reads a module's read event (1g D4): it holds a condition on the read's own facts (its text or its lists), itself or
    /// in one of its OR groups ("vehicle, and plate A or on list B"). Such a group binds its own object conditions to the object the read is
    /// about as well (<see cref="FilterEvent.ReadObjects"/>): "a vehicle, on the list, in the Gate zone" is the read and its vehicle. Results
    /// kept on the object's own event need no binding (<see cref="ReadsEnrichment"/>). Its OR groups inherit the binding only from a read it
    /// holds itself (<see cref="InheritedBy"/>), never from a sibling: in "(car in the Gate) OR (on list B)" the first group is a detection's. No other group binds, so a filter
    /// without such a condition matches what it matched before.
    /// </summary>
    public static bool Binds(IReadOnlyList<FilterCondition> group) =>
        HoldsARead(group) || group.Any(condition => condition is AnyOfCondition anyOf && anyOf.Groups.Any(Binds));

    /// <summary>The binding a group hands to its OR groups: what it inherited, or a read condition of its own.</summary>
    public static bool InheritedBy(IReadOnlyList<FilterCondition> group, bool bound) => bound || HoldsARead(group);

    // A face's person or unknown face is a read's fact as a list is: "a person in the Gate zone named A" is the face and its track.
    private static bool HoldsARead(IReadOnlyList<FilterCondition> group) =>
        group.Any(condition => condition is TextMatchCondition or ListMatchCondition or IdentityMatchCondition or UnknownFaceCondition);

    /// <summary>
    /// Whether the group asks something only a module's enrichment of the event can answer (its attributes, its likeness to a sentence), itself
    /// or in one of its OR groups: such a filter may come to pass on an update of an event it did not pass at the start.
    /// </summary>
    public static bool ReadsEnrichment(IReadOnlyList<FilterCondition> group) =>
        group.Any(condition => condition is AttributeCondition or DescribesCondition || (condition is AnyOfCondition anyOf && anyOf.Groups.Any(ReadsEnrichment)));

    /// <summary>The objects the group's object conditions are read against: the event's own, and its read's object when the group <see cref="Binds"/>.</summary>
    public static IEnumerable<FilterObject> ObjectsOf(IReadOnlyList<FilterCondition> group, FilterEvent e) => ObjectsOf(e, Binds(group));

    private static IEnumerable<FilterObject> ObjectsOf(FilterEvent e, bool binds) =>
        (e.ReadObjects.Count > 0 && binds ? e.Objects.Concat(e.ReadObjects) : e.Objects)
            .Select(o => o.CameraId is null && e.CameraId is not null ? o with { CameraId = e.CameraId } : o);

    public static string Sql(IReadOnlyList<FilterCondition> group, FilterSqlWriter sql, FilterContext context, string e, bool bound = false)
    {
        var parts = new List<string>();
        if (!AdmitsWeak(group))
        {
            parts.Add($"{e}.weak = 0");
        }

        bool binds = bound || Binds(group);
        var onObject = new List<ObjectCondition>();
        foreach (FilterCondition condition in group)
        {
            switch (condition)
            {
                case AnyOfCondition anyOf:
                    parts.Add(anyOf.Groups.Count == 0 ? "0" : "(" + string.Join(" OR ", anyOf.Groups.Select(inner => Sql(inner, sql, context, e, InheritedBy(group, bound)))) + ")");
                    break;
                case EventCondition onEvent:
                    parts.Add(onEvent.Sql(sql, context, e));
                    break;
                case ObjectCondition objectCondition:
                    onObject.Add(objectCondition);
                    break;
            }
        }

        if (onObject.Count > 0)
        {
            string o = sql.NextObjectAlias();
            string of = binds
                ? $"({o}.event_id = {e}.id OR {o}.id = json_extract({e}.data, {sql.Value(EventFacts.PathOf(FilterEvent.ObjectKey))}))"
                : $"{o}.event_id = {e}.id";
            string where = And([of, .. onObject.Select(condition => condition.Sql(sql, context, o))]);
            parts.Add($"EXISTS (SELECT 1 FROM objects {o} WHERE {where})");
        }

        return And(parts);
    }

    /// <summary>The parts joined by AND, in brackets; "1" when there are none.</summary>
    public static string And(IEnumerable<string> parts)
    {
        string[] kept = [.. parts.Where(part => part.Length > 0)];
        return kept.Length switch
        {
            0 => "1",
            1 => kept[0],
            _ => "(" + string.Join(" AND ", kept) + ")",
        };
    }
}
