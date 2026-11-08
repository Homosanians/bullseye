using Bullseye.Control.Domain.Alerts;

namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// One object of an event as a filter reads it (<c>objects</c>): its label, best score, the zone ids it entered, D26's PTZ flag, and whether it
/// is a weak detection (F7, <see cref="Analysis.WeakDetections"/>).
/// </summary>
public sealed record FilterObject(string Label, double? Score, IReadOnlyList<string> ZonesEntered, bool PtzAway = false, bool Weak = false);

/// <summary>
/// One event as a filter's in-memory form reads it: the columns of <c>events</c> its query form reads, its objects, and its data
/// (<c>events.data</c>), where the stateful facts are kept (<see cref="EventFacts"/>). An event about no camera has a null camera; an event
/// without objects has none; null data is none.
/// </summary>
public sealed record FilterEvent(string Id, string? CameraId, string Source, string Kind, DateTimeOffset Start, IReadOnlyList<FilterObject> Objects,
    IReadOnlyDictionary<string, string>? Data = null)
{
    private static readonly Dictionary<string, string> NoData = [];

    /// <summary>The event's data; empty when it has none.</summary>
    public IReadOnlyDictionary<string, string> Data { get; init; } = Data ?? NoData;

    /// <summary>A weak detection's event (F7): its data says so (<c>events.weak</c>), or an object of it is weak.</summary>
    public bool Weak => Analysis.WeakDetections.Of(this.Data) || Objects.Any(o => o.Weak);
}

/// <summary>A zone of the box now, for the zones a condition names by their name.</summary>
public sealed record FilterZone(string CameraId, string ZoneId, string Name);

/// <summary>
/// A camera as the <c>counted</c> condition reads it (F2): whether our detector is on, and its <c>events.counted</c> list, each entry a source
/// as events name it and a kind, or null for every kind of the source.
/// </summary>
public sealed record FilterCamera(string CameraId, bool DetectorOn, IReadOnlyList<(string Source, string? Kind)> Counted);

/// <summary>
/// What both forms of a condition read besides the event: the zones of the moment (a zone named by its name is every zone of that name,
/// whatever its case, on every camera, so a camera given a zone of that name later joins), the box's time zone (<c>time.zone</c>), and the
/// cameras' detector switch and counted lists (<see cref="CountedCondition"/>; none known: nothing is counted).
/// </summary>
public sealed record FilterContext(IReadOnlyList<FilterZone> Zones, TimeZoneInfo BoxZone, IReadOnlyList<FilterCamera>? Cameras = null)
{
    /// <summary>The cameras known to <see cref="CountedCondition"/>; empty when none were given.</summary>
    public IReadOnlyList<FilterCamera> Cameras { get; init; } = Cameras ?? [];

    /// <summary>The ids of the zones the picks name, each once.</summary>
    public IReadOnlyList<string> ZoneIds(IReadOnlyList<ZonePick> picks)
    {
        ArgumentNullException.ThrowIfNull(picks);
        return
        [
            .. picks.SelectMany(pick => pick.Id is { } id
                    ? [id]
                    : Zones.Where(zone => string.Equals(zone.Name, pick.Name, StringComparison.OrdinalIgnoreCase)).Select(zone => zone.ZoneId))
                .Distinct(StringComparer.Ordinal),
        ];
    }
}

/// <summary>
/// Whose eyes a filter is read through ("a public filter shows each user only the cameras in their own scope"). <see cref="Cameras"/>
/// null is every camera (an admin). Events about no camera are seen by <see cref="BoxWide"/> (every one, an admin's) or, for anyone else,
/// <see cref="BoxWideKinds"/> (those everyone sees). The same rule as the event list's (<c>FeedStore</c>), in both forms.
/// </summary>
public sealed record FilterReader(IReadOnlyList<string>? Cameras, bool BoxWide, IReadOnlyList<(string Source, string Kind)> BoxWideKinds)
{
    /// <summary>An admin: every camera and every event about none.</summary>
    public static FilterReader Admin { get; } = new(null, true, []);

    /// <summary>The in-memory form: whether the reader sees the event.</summary>
    public bool Sees(FilterEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return e.CameraId is { } camera
            ? Cameras is null || Cameras.Contains(camera, StringComparer.Ordinal)
            : BoxWide || BoxWideKinds.Contains((e.Source, e.Kind));
    }

    /// <summary>The query form over the events alias <paramref name="e"/>.</summary>
    public string Sql(FilterSqlWriter sql, string e)
    {
        ArgumentNullException.ThrowIfNull(sql);
        string cameras = Cameras is null ? $"{e}.camera_id IS NOT NULL" : Cameras.Count == 0 ? "0" : $"{e}.camera_id IN ({sql.List(Cameras)})";
        if (BoxWide)
        {
            return $"({cameras} OR {e}.camera_id IS NULL)";
        }

        IEnumerable<string> kinds = BoxWideKinds.Select(pair => $" OR ({e}.camera_id IS NULL AND {e}.source = {sql.Value(pair.Source)} AND {e}.kind = {sql.Value(pair.Kind)})");
        return "(" + cameras + string.Concat(kinds) + ")";
    }
}
