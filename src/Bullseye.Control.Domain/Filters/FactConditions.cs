using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;

namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// The conditions on the stateful facts of a project decision (F2, R3): each reads what the box wrote once into the event's data
/// (<see cref="EventFacts"/>), never works it out per filter. A schedule given to one is read at the moment of the fact (when the visit came
/// of age, when the track entered moving, its first confirmed step), not at the event's start: an alert rule's "the schedule at the moment of
/// the match".
/// </summary>
internal static class Facts
{
    public static bool On(WeekSchedule? hours, long ms, FilterContext context) =>
        hours is not { } schedule || schedule.IsOn(DateTimeOffset.FromUnixTimeMilliseconds(ms), context.BoxZone);

    /// <summary>The query form of <see cref="On"/> over a moment the SQL expression <paramref name="ms"/> gives; "" when there is no schedule.</summary>
    public static string On(WeekSchedule? hours, string ms, FilterSqlWriter sql, FilterContext context) =>
        hours is not { } schedule
            ? string.Empty
            : $"(CASE WHEN {ms} IS NULL THEN 0 ELSE {FilterSqlWriter.WeekOnFunction}({sql.Value(string.Concat(schedule.Days))}, {ms}, {sql.Value(context.BoxZone.Id)}) END) = 1";

    /// <summary>The value of a key of <c>events.data</c> as JSON text to walk with <c>json_each</c>: an empty array when missing or unreadable.</summary>
    public static string Array(FilterSqlWriter sql, string e, string key)
    {
        string value = $"json_extract({e}.data, {sql.Value(EventFacts.PathOf(key))})";
        return $"(CASE WHEN json_valid({value}) THEN {value} ELSE '[]' END)";
    }

    /// <summary>A field of the whole track's facts, as SQL; null when there are none.</summary>
    public static string Track(FilterSqlWriter sql, string e, string field) =>
        $"json_extract(json_extract({e}.data, {sql.Value(EventFacts.PathOf(EventFacts.TrackKey))}), '$.{field}')";

    /// <summary>Some visit of the zones passes <paramref name="where"/> (over the visit alias); "0" when the zones name none.</summary>
    public static string AnyVisit(FilterSqlWriter sql, FilterContext context, string e, IReadOnlyList<ZonePick> zones, Func<string, string> where)
    {
        string[] keys = [.. context.ZoneIds(zones).Select(EventFacts.ZoneKey).OfType<string>()];
        if (keys.Length == 0)
        {
            return "0";
        }

        IEnumerable<string> each = keys.Select(key =>
        {
            string v = sql.NextObjectAlias();
            return $"EXISTS (SELECT 1 FROM json_each({Array(sql, e, key)}) {v} WHERE {FilterGroup.And([where(v)])})";
        });
        return "(" + string.Join(" OR ", each) + ")";
    }

    public static IEnumerable<ZoneVisitFact> Visits(FilterEvent e, FilterContext context, IReadOnlyList<ZonePick> zones) =>
        context.ZoneIds(zones).SelectMany(zone => EventFacts.Visits(e.Data, zone));

    /// <summary>F3: the score the fact kept at its moment reaches the least; no least passes, a score not written fails.</summary>
    public static bool Reaches(double? least, double? score) => least is not { } min || score is { } at && at >= min;

    /// <summary>The query form of <see cref="Reaches"/> over the SQL expression <paramref name="score"/>; "" when there is no least.</summary>
    public static string Reaches(double? least, string score, FilterSqlWriter sql) =>
        least is not { } min ? string.Empty : $"({score} IS NOT NULL AND {score} >= {sql.Value(min)})";

    /// <summary>Zero for a NULL, so a missing fact fails under NOT and OR alike.</summary>
    public static string Sure(string condition) => $"COALESCE({condition}, 0)";

    /// <summary>The visits of the zones, those of the zones left out aside (F3: today's rule takes them out of its own zones).</summary>
    public static IEnumerable<ZoneVisitFact> Visits(FilterEvent e, FilterContext context, IReadOnlyList<ZonePick> zones, IReadOnlyList<ZonePick> leaveOut)
    {
        IReadOnlyList<string> left = context.ZoneIds(leaveOut);
        return context.ZoneIds(zones).Where(zone => !left.Contains(zone, StringComparer.Ordinal)).SelectMany(zone => EventFacts.Visits(e.Data, zone));
    }

    /// <summary>Some visit of the zones, those left out aside, passes <paramref name="where"/>; "0" when the zones name none.</summary>
    public static string AnyVisit(FilterSqlWriter sql, FilterContext context, string e, IReadOnlyList<ZonePick> zones, IReadOnlyList<ZonePick> leaveOut, Func<string, string> where)
    {
        IReadOnlyList<string> left = context.ZoneIds(leaveOut);
        ZonePick[] kept = [.. context.ZoneIds(zones).Where(zone => !left.Contains(zone, StringComparer.Ordinal)).Select(ZonePick.ById)];
        return AnyVisit(sql, context, e, kept, where);
    }

    /// <summary>The zones held are none of those left out.</summary>
    public static bool Outside(IReadOnlyList<string> inside, IReadOnlyList<ZonePick> leaveOut, FilterContext context)
    {
        IReadOnlyList<string> left = context.ZoneIds(leaveOut);
        return !inside.Any(zone => left.Contains(zone, StringComparer.Ordinal));
    }

    /// <summary>
    /// The query form of <see cref="Outside"/>: the zones of the JSON <paramref name="json"/> (an array, or an object's <c>zones</c>) are none of
    /// those left out; "" when none is left out.
    /// </summary>
    public static string OutsideSql(FilterSqlWriter sql, FilterContext context, string json, IReadOnlyList<ZonePick> leaveOut, bool isArray = false)
    {
        IReadOnlyList<string> left = context.ZoneIds(leaveOut);
        if (left.Count == 0)
        {
            return string.Empty;
        }

        string z = sql.NextObjectAlias();
        string each = isArray ? $"json_each({json})" : $"json_each({json}, '$.zones')";
        return $"NOT EXISTS (SELECT 1 FROM {each} {z} WHERE {z}.value IN ({string.Join(", ", left.Select(id => sql.Value(id)))}))";
    }

    /// <summary>The track's steps as JSON text to walk with <c>json_each</c>: an empty array when there are none.</summary>
    public static string Steps(FilterSqlWriter sql, string e) => $"COALESCE({Track(sql, e, "steps")}, '[]')";

    /// <summary>Some step the track held from <paramref name="fromMs"/> on (the one in force then, or a later one) passes.</summary>
    public static bool AnyStepFrom(TrackFact track, long fromMs, Func<StepFact, bool> passes)
    {
        if (track.Steps is not { } steps)
        {
            return false;
        }

        for (int i = 0; i < steps.Count; i++)
        {
            if ((i == steps.Count - 1 || steps[i + 1].AtMs > fromMs) && passes(steps[i]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The query form of <see cref="AnyStepFrom"/>, from the moment the SQL expression <paramref name="fromMs"/> gives.</summary>
    public static string AnyStepFromSql(FilterSqlWriter sql, string e, string fromMs, Func<string, string> where)
    {
        string s = sql.NextObjectAlias();
        string steps = Steps(sql, e);
        string next = $"json_extract({steps}, '$[' || ({s}.key + 1) || '].at')";
        return $"EXISTS (SELECT 1 FROM json_each({steps}) {s} WHERE " + FilterGroup.And([$"({next} IS NULL OR {next} > {fromMs})", where(s)]) + ")";
    }
}

/// <summary>
/// The track stayed in one of the zones at least <see cref="Seconds"/> in one visit (the zones' inertia, D10, keeps a short occlusion from
/// ending a visit); with no zones, it was seen in the picture that long from its start. With <see cref="Hours"/>, the visit must come of age
/// (its in time and N) within them: an alert rule's Stays.
/// <para>F3, read at the moment of the match as a Stays rule's sweep reads it:</para>
/// <list type="bullet">
/// <item><see cref="MinScore"/>: in a zone, the track's best score while inside the visit; anywhere, its score at some step from N on;</item>
/// <item><see cref="LeaveOut"/>: in a zone, those zones' visits do not count; anywhere, some step from N on is inside none of them.</item>
/// </list>
/// </summary>
public sealed record DwellCondition(IReadOnlyList<ZonePick> Zones, int Seconds, WeekSchedule? Hours = null, double? MinScore = null,
    IReadOnlyList<ZonePick>? LeaveOut = null) : EventCondition
{
    public const string Name = "dwell";

    public override string Kind => Name;

    private long Need => Seconds * 1000L;

    private IReadOnlyList<ZonePick> Out => LeaveOut ?? [];

    public override bool Passes(FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(context);
        if (Zones.Count == 0)
        {
            return EventFacts.Track(e.Data) is { } track && track.DwellMs >= Need && Facts.On(Hours, track.StartMs + Need, context)
                && (MinScore is null && Out.Count == 0 || Facts.AnyStepFrom(track, track.StartMs + Need, step =>
                    Facts.Reaches(MinScore, step.Score) && Facts.Outside(step.Zones, Out, context)));
        }

        return Facts.Visits(e, context, Zones, Out).Any(visit => visit.DwellMs >= Need && Facts.On(Hours, visit.InMs + Need, context) && Facts.Reaches(MinScore, visit.Best));
    }

    public override string Sql(FilterSqlWriter sql, FilterContext context, string e)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(context);
        if (Zones.Count == 0)
        {
            string need = sql.Value(Need);
            string start = Facts.Track(sql, e, "start");
            string on = Facts.On(Hours, $"{start} + {need}", sql, context);
            string steps = MinScore is null && Out.Count == 0
                ? string.Empty
                : Facts.AnyStepFromSql(sql, e, $"{start} + {need}", s => FilterGroup.And(
                    [Facts.Reaches(MinScore, $"json_extract({s}.value, '$.score')", sql), Facts.OutsideSql(sql, context, $"{s}.value", Out)]));
            return Facts.Sure(FilterGroup.And([$"{Facts.Track(sql, e, "dwell")} >= {need}", on, steps]));
        }

        return Facts.AnyVisit(sql, context, e, Zones, Out, v =>
        {
            string need = sql.Value(Need);
            return FilterGroup.And([$"json_extract({v}.value, '$.dwell') >= {need}", Facts.On(Hours, $"json_extract({v}.value, '$.in') + {need}", sql, context),
                Facts.Reaches(MinScore, $"json_extract({v}.value, '$.best')", sql)]);
        });
    }
}

/// <summary>
/// The track entered one of the zones moving (an alert rule's Enters: an object that stood there never entered it); with no zones, it was
/// seen moving at all. With <see cref="WholeFrameWhenPtzAway"/> (the default since 2026-11-22), a track seen moving while its PTZ camera was
/// turned away from home passes too (D26), on the cameras that own one of the zones; off, the filter stays silent while the camera is turned.
/// With <see cref="Hours"/>, the entry (or the move) must fall within them.
/// <para>F3, read at the moment of the match as an Enters rule reads it:</para>
/// <list type="bullet">
/// <item><see cref="MinScore"/>: the track's score when it entered the zone moving, or at the step it moved while away;</item>
/// <item><see cref="LeaveOut"/>: those zones' visits do not count;</item>
/// <item>the whole picture is read at each step it moved while away, each with its own hour (one kept per quarter of an hour); an event written
/// before F3 has no steps, and its first such moment stands for them.</item>
/// </list>
/// </summary>
public sealed record MovingCondition(IReadOnlyList<ZonePick> Zones, WeekSchedule? Hours = null, bool WholeFrameWhenPtzAway = true, double? MinScore = null,
    IReadOnlyList<ZonePick>? LeaveOut = null) : EventCondition
{
    public const string Name = "moving";

    public override string Kind => Name;

    private IReadOnlyList<ZonePick> Out => LeaveOut ?? [];

    public override bool Passes(FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(context);
        TrackFact? track = EventFacts.Track(e.Data);
        if (Zones.Count == 0)
        {
            return track?.MovingMs is { } moving && Facts.On(Hours, moving, context);
        }

        return Facts.Visits(e, context, Zones, Out).Any(visit => visit.Moving && Facts.On(Hours, visit.InMs, context) && Facts.Reaches(MinScore, visit.Score))
            || WholeFrameWhenPtzAway && track is not null && e.CameraId is { } camera && context.CamerasOf(Zones).Contains(camera, StringComparer.Ordinal)
                && (track.Steps is { } steps
                ? steps.Any(step => step.Away && step.Moving && Facts.On(Hours, step.AtMs, context) && Facts.Reaches(MinScore, step.Score))
                : MinScore is null && track.AwayMovingMs is { } away && Facts.On(Hours, away, context));
    }

    public override string Sql(FilterSqlWriter sql, FilterContext context, string e)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(context);
        if (Zones.Count == 0)
        {
            string moving = Facts.Track(sql, e, "moving");
            return Facts.Sure(FilterGroup.And([$"{moving} IS NOT NULL", Facts.On(Hours, moving, sql, context)]));
        }

        string visits = Facts.AnyVisit(sql, context, e, Zones, Out, v =>
            FilterGroup.And([$"json_extract({v}.value, '$.moving') = 1", Facts.On(Hours, $"json_extract({v}.value, '$.in')", sql, context),
                Facts.Reaches(MinScore, $"json_extract({v}.value, '$.score')", sql)]));
        IReadOnlyList<string> cameras = WholeFrameWhenPtzAway ? context.CamerasOf(Zones) : [];
        if (cameras.Count == 0)
        {
            return visits;
        }

        string s = sql.NextObjectAlias();
        string stepped = $"EXISTS (SELECT 1 FROM json_each({Facts.Steps(sql, e)}) {s} WHERE " + FilterGroup.And(
        [
            $"json_extract({s}.value, '$.away') = 1",
            $"json_extract({s}.value, '$.moving') = 1",
            Facts.On(Hours, $"json_extract({s}.value, '$.at')", sql, context),
            Facts.Reaches(MinScore, $"json_extract({s}.value, '$.score')", sql),
        ]) + ")";
        string away = Facts.Track(sql, e, "awayMoving");
        string before = MinScore is null ? Facts.Sure(FilterGroup.And([$"{Facts.Track(sql, e, "steps")} IS NULL", $"{away} IS NOT NULL", Facts.On(Hours, away, sql, context)])) : "0";
        return $"({visits} OR ({e}.camera_id IN ({sql.List(cameras)}) AND ({stepped} OR {before})))";
    }
}

/// <summary>
/// The track's first confirmed step, for a label the camera's detector looked for (an alert rule with no zone matched there, and only there).
/// With <see cref="Hours"/>, the step must fall within them.
/// <para>F3: with <see cref="MinScore"/>, the track's score at that step must reach it; with <see cref="LeaveOut"/>, it was inside none of those
/// zones at that step (a rule with no zone read both there).</para>
/// </summary>
public sealed record FirstStepCondition(WeekSchedule? Hours = null, double? MinScore = null, IReadOnlyList<ZonePick>? LeaveOut = null) : EventCondition
{
    public const string Name = "first_step";

    public override string Kind => Name;

    private IReadOnlyList<ZonePick> Out => LeaveOut ?? [];

    public override bool Passes(FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(context);
        return EventFacts.Track(e.Data) is { FirstStepMs: { } first } track && Facts.On(Hours, first, context) && Facts.Reaches(MinScore, track.FirstScore)
            && Facts.Outside(track.FirstZones ?? [], Out, context);
    }

    public override string Sql(FilterSqlWriter sql, FilterContext context, string e)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(context);
        string first = Facts.Track(sql, e, "first");
        string zones = $"COALESCE(json_extract(json_extract({e}.data, {sql.Value(EventFacts.PathOf(EventFacts.TrackKey))}), '$.firstZones'), '[]')";
        return Facts.Sure(FilterGroup.And(
        [
            $"{first} IS NOT NULL",
            Facts.On(Hours, first, sql, context),
            Facts.Reaches(MinScore, Facts.Track(sql, e, "firstScore"), sql),
            Facts.OutsideSql(sql, context, zones, Out, isArray: true),
        ]));
    }
}

/// <summary>When the track entered one of the zones, at least <see cref="AtLeast"/> of our objects were inside it, itself counted.</summary>
public sealed record CountCondition(IReadOnlyList<ZonePick> Zones, int AtLeast) : EventCondition
{
    public const string Name = "count";

    public override string Kind => Name;

    public override bool Passes(FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(context);
        return Facts.Visits(e, context, Zones).Any(visit => visit.Count >= AtLeast);
    }

    public override string Sql(FilterSqlWriter sql, FilterContext context, string e)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(context);
        return Facts.AnyVisit(sql, context, e, Zones, v => $"json_extract({v}.value, '$.count') >= {sql.Value((long)AtLeast)}");
    }
}

/// <summary>
/// A line was crossed: one of the lines included (none is any), none left out, by name; the way it was crossed (<see cref="AToB"/>,
/// <see cref="BToA"/>; null is either, or not said); whose line (<see cref="FromCamera"/>, the camera's own analytics, or <see cref="Ours"/>,
/// F2b; null is both).
/// </summary>
public sealed record LineCrossedCondition(Pick<string> Lines, string? Direction = null, string? Source = null) : EventCondition
{
    public const string Name = "line";

    public const string AToB = "a_to_b", BToA = "b_to_a";

    public const string FromCamera = "camera", Ours = "ours";

    public override string Kind => Name;

    public override bool Passes(FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        return EventFacts.Lines(e.Data).Any(line =>
            Picks.In(Lines, line.Line) && (Direction is null || line.Direction == Direction) && (Source is null || line.Source == Source));
    }

    public override string Sql(FilterSqlWriter sql, FilterContext context, string e)
    {
        ArgumentNullException.ThrowIfNull(sql);
        string c = sql.NextObjectAlias();
        string where = FilterGroup.And(
        [
            Picks.Sql(sql, Lines, $"json_extract({c}.value, '$.line')"),
            Direction is { } direction ? $"json_extract({c}.value, '$.direction') = {sql.Value(direction)}" : string.Empty,
            Source is { } source ? $"json_extract({c}.value, '$.source') = {sql.Value(source)}" : string.Empty,
        ]);
        return $"EXISTS (SELECT 1 FROM json_each({Facts.Array(sql, e, EventFacts.LinesKey)}) {c} WHERE {where})";
    }
}

/// <summary>
/// A camera's own event that its camera counts (<c>events.counted</c>) and that our detector's gate lets alert (<see cref="CameraEventGate"/>:
/// on a camera with our detector on, the camera's objects and motion do not): the built-in rule "Camera events" (1d question 6), read
/// against <see cref="FilterContext.Cameras"/>. An event about no camera, or a camera not given, is not counted.
/// </summary>
public sealed record CountedCondition : EventCondition
{
    public const string Name = "counted";

    public override string Kind => Name;

    public override bool Passes(FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(context);
        return e.CameraId is { } id && CameraEventSources.IsKnown(e.Source)
            && context.Cameras.FirstOrDefault(camera => camera.CameraId == id) is { } camera
            && CameraEventGate.MayAlert(e.Source, e.Kind, camera.DetectorOn)
            && camera.Counted.Any(counted => counted.Source == e.Source && (counted.Kind is null || counted.Kind == e.Kind));
    }

    public override string Sql(FilterSqlWriter sql, FilterContext context, string e)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(context);
        var cameras = new List<string>();
        foreach (FilterCamera camera in context.Cameras.DistinctBy(camera => camera.CameraId, StringComparer.Ordinal))
        {
            string[] counted =
            [
                .. camera.Counted.Where(pair => CameraEventSources.IsKnown(pair.Source)).Select(pair => pair.Kind is { } kind
                    ? $"({e}.source = {sql.Value(pair.Source)} AND {e}.kind = {sql.Value(kind)})"
                    : $"{e}.source = {sql.Value(pair.Source)}"),
            ];
            if (counted.Length == 0)
            {
                continue;
            }

            string gate = camera.DetectorOn
                ? "NOT (" + string.Join(" OR ", CameraEventGate.Covered.Select(pair => $"({e}.source = {sql.Value(pair.Source)} AND {e}.kind = {sql.Value(pair.Kind)})")) + ")"
                : string.Empty;
            cameras.Add(FilterGroup.And([$"{e}.camera_id = {sql.Value(camera.CameraId)}", "(" + string.Join(" OR ", counted) + ")", gate]));
        }

        return cameras.Count == 0 ? "0" : "(" + string.Join(" OR ", cameras) + ")";
    }
}
