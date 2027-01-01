using Bullseye.Control.Domain.Alerts;

namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// One object of an event as a filter reads it (<c>objects</c>): its label, best score, the zone ids it entered, the PTZ flag, and whether it
/// is a weak detection (<see cref="Analysis.WeakDetections"/>).
/// </summary>
public sealed record FilterObject(string Label, double? Score, IReadOnlyList<string> ZonesEntered, bool PtzAway = false, bool Weak = false)
{
    /// <summary>The camera it was seen on: its event's, filled in as a filter reads the event. A PTZ whole picture counts on the zones' own cameras only.</summary>
    public string? CameraId { get; init; }
}

/// <summary>
/// One event as a filter's in-memory form reads it: the columns of <c>events</c> its query form reads, its objects, and its data
/// (<c>events.data</c>), where the stateful facts are kept (<see cref="EventFacts"/>). An event about no camera has a null camera; an event
/// without objects has none; null data is none.
/// </summary>
public sealed record FilterEvent(string Id, string? CameraId, string Source, string Kind, DateTimeOffset Start, IReadOnlyList<FilterObject> Objects,
    IReadOnlyDictionary<string, string>? Data = null)
{
    /// <summary>
    /// The key of <c>events.data</c> that names the object a module's read event is about (a plate read: one event per track, whose id is not
    /// the object's <c>event_id</c>).
    /// </summary>
    public const string ObjectKey = "objectId";

    /// <summary>
    /// The key of <c>events.data</c> that marks a module's read as made by a reader not yet calibrated: the module's tier-2
    /// <c>calibratedKey</c> said false in its value (<see cref="Modules.ModuleTier2.CalibratedKey"/>). Such a read alerts no one
    /// (<see cref="ReadAlerting"/>).
    /// </summary>
    public const string UncalibratedKey = "uncalibrated";

    /// <summary>
    /// The key of <c>events.data</c> that marks a read its module is not sure of: below its least confidence, or of a text that fits no format.
    /// It is kept and found, and alerts no one by who it names.
    /// </summary>
    public const string LowKey = "low";

    private static readonly Dictionary<string, string> NoData = [];

    /// <summary>The event's data; empty when it has none.</summary>
    public IReadOnlyDictionary<string, string> Data { get; init; } = Data ?? NoData;

    /// <summary>
    /// The object a module's read event is about (its data's <see cref="ObjectKey"/>), as the log holds it; none for any other event. Only an
    /// AND group that reads the read (<see cref="FilterGroup.Binds"/>) binds its object conditions to it, so "a person" alone never
    /// matches a person's read event beside its detection. It never makes the event weak: the query form reads <c>events.weak</c> alone.
    /// </summary>
    public IReadOnlyList<FilterObject> ReadObjects { get; init; } = [];

    /// <summary>
    /// The id of the object whose own event this is (<c>objects.event_id</c>); null for an event that has none. What a module's results about
    /// the object are read by (<see cref="AttributeCondition"/>, <see cref="DescribesCondition"/>).
    /// </summary>
    public string? ObjectId { get; init; }

    /// <summary>
    /// The mode the event started in (<c>events.mode</c>: <c>home</c>, <c>away</c>); null for an event from before modes existed, which no
    /// <see cref="ModeCondition"/> passes. Read from the log, never from the mode of the moment, so an update after a switch reads the same.
    /// </summary>
    public string? Mode { get; init; }

    /// <summary>A weak detection's event: its data says so (<c>events.weak</c>), or an object of it is weak.</summary>
    public bool Weak => Analysis.WeakDetections.Of(this.Data) || Objects.Any(o => o.Weak);
}

/// <summary>A zone of the box now, for the zones a condition names by their name.</summary>
public sealed record FilterZone(string CameraId, string ZoneId, string Name);

/// <summary>
/// A camera as the <c>counted</c> condition reads it: whether our detector is on, and its <c>events.counted</c> list, each entry a source
/// as events name it and a kind, or null for every kind of the source.
/// </summary>
public sealed record FilterCamera(string CameraId, bool DetectorOn, IReadOnlyList<(string Source, string? Kind)> Counted)
{
    /// <summary>The least confidence at which the camera's objects' stored attributes count (<see cref="AttributeCondition"/>); null when none is known.</summary>
    public double? AttributeLeast { get; init; }
}

/// <summary>
/// What both forms of a condition read besides the event: the zones of the moment (a zone named by its name is every zone of that name,
/// whatever its case, on every camera, so a camera given a zone of that name later joins), the box's time zone (<c>time.zone</c>), and the
/// cameras' detector switch and counted lists (<see cref="CountedCondition"/>; none known: nothing is counted).
/// </summary>
public sealed record FilterContext(IReadOnlyList<FilterZone> Zones, TimeZoneInfo BoxZone, IReadOnlyList<FilterCamera>? Cameras = null)
{
    /// <summary>
    /// Whether this reading can alert: a notice, a rule's verdict, an autotrack start. Search, the feed and the explain view read with it
    /// off. On, a read condition refuses a read no calibrated reader made (<see cref="ReadAlerting"/>).
    /// </summary>
    public bool Alerting { get; init; }

    /// <summary>The cameras known to <see cref="CountedCondition"/>; empty when none were given.</summary>
    public IReadOnlyList<FilterCamera> Cameras { get; init; } = Cameras ?? [];

    /// <summary>
    /// The kept vectors of a <see cref="DescribesCondition"/>'s text, one per model and version that read it; none when the text
    /// was never read or is no longer kept, and none without the lookup. Both forms read it, so a text with none passes nothing in either.
    /// </summary>
    public Func<string, IReadOnlyList<TextVector>>? TextVectors { get; init; }

    /// <summary>
    /// The in-memory form's database read of <see cref="DescribesCondition"/>: the best cosine of an object's image vectors of the text
    /// vector's model and version to it (the max over its crops, never an average); null when it has none. Called only for a filter that
    /// holds the condition.
    /// </summary>
    public Func<string, TextVector, double?>? BestCosine { get; init; }

    /// <summary>
    /// The stored attribute values of an object (<c>enrichments</c>), for an event no module enriched (<see cref="AttributeCondition"/>): both
    /// forms read such an event only when this is given, so they agree. Called only for a filter that holds the condition.
    /// </summary>
    public Func<string, IReadOnlyList<StoredAttributeValue>>? StoredAttributes { get; init; }

    /// <summary>The module whose rows <see cref="StoredAttributes"/> gives: the query form reads the same ones.</summary>
    public string? StoredAttributesModule { get; init; }

    /// <summary>
    /// Whether a zone may stand for its camera's whole picture while the camera is turned (the default). Off for a reader that must act only on a
    /// real zone entry at home: the autotrack rule starter, so a follow never starts another follow from what was seen while the camera turned.
    /// Both forms read it.
    /// </summary>
    public bool WholePictureWhenTurned { get; init; } = true;

    /// <summary>The cameras that own a zone the picks name, by id or by name, each once: where a PTZ whole picture stands for the zones.</summary>
    public IReadOnlyList<string> CamerasOf(IReadOnlyList<ZonePick> picks)
    {
        ArgumentNullException.ThrowIfNull(picks);
        if (!WholePictureWhenTurned)
        {
            return [];
        }

        return
        [
            .. Zones.Where(zone => picks.Any(pick => pick.Id is { } id
                    ? string.Equals(zone.ZoneId, id, StringComparison.Ordinal)
                    : string.Equals(zone.Name, pick.Name, StringComparison.OrdinalIgnoreCase)))
                .Select(zone => zone.CameraId)
                .Distinct(StringComparer.Ordinal),
        ];
    }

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
