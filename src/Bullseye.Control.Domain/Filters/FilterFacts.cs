using Bullseye.Control.Domain.Alerts;

namespace Bullseye.Control.Domain.Filters;

/// <summary>One object of an event as a filter reads it (<c>objects</c>): its label, best score, the zone ids it entered, and D26's PTZ flag.</summary>
public sealed record FilterObject(string Label, double? Score, IReadOnlyList<string> ZonesEntered, bool PtzAway = false);

/// <summary>
/// One event as a filter's in-memory form reads it: the columns of <c>events</c> its query form reads, and its objects. An event
/// about no camera has a null camera; an event without objects has none.
/// </summary>
public sealed record FilterEvent(string Id, string? CameraId, string Source, string Kind, DateTimeOffset Start, IReadOnlyList<FilterObject> Objects);

/// <summary>A zone of the box now, for the zones a condition names by their name.</summary>
public sealed record FilterZone(string CameraId, string ZoneId, string Name);

/// <summary>
/// What both forms of a condition read besides the event: the zones of the moment (a zone named by its name is every zone of that name,
/// whatever its case, on every camera, so a camera given a zone of that name later joins) and the box's time zone (<c>time.zone</c>).
/// </summary>
public sealed record FilterContext(IReadOnlyList<FilterZone> Zones, TimeZoneInfo BoxZone)
{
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
