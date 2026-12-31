namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// The event names one of these known things (a person, a vehicle), of whatever module: a module's read event that names one of
/// <see cref="Identities"/> (<see cref="NamedBy"/>). A thing is named by its id, so renaming it keeps the filter; one that is gone matches
/// nothing new.
/// </summary>
public sealed record IdentityMatchCondition(IReadOnlyList<string> Identities) : EventCondition
{
    public const string Name = "identity_match";

    /// <summary>The key of <c>events.data</c> that holds the id of the person or the thing a read named.</summary>
    public const string DataKey = "identityId";

    /// <summary>The most known things one condition names.</summary>
    public const int MaxIdentities = 50;

    public override string Kind => Name;

    /// <summary>
    /// The cameras whose faces the reader may read (the module's rule, <c>FaceReaders</c>), set on every reading for a person: Search's
    /// own ask, a saved filter read by the feed, a preview or a notice's recipient (<see cref="FaceScope"/>); an event of any other camera
    /// never passes. Null reads every camera (a rule's system reading); never stored with the filter.
    /// </summary>
    public IReadOnlySet<string>? Cameras { get; init; }

    public override bool Passes(FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(context);
        return Identities.Count > 0 && !ReadAlerting.RefusesName(e, context) && OnCameras(Cameras, e.CameraId)
            && NamedBy(e.Data).Any(id => Identities.Contains(id, StringComparer.Ordinal));
    }

    /// <summary>
    /// The ids of the known things an event's read names, the read's own first: the one it named (<see cref="DataKey"/>), and those that put it
    /// on its lists (<see cref="ListMatchCondition.IdentitiesKey"/>: all that says whose an older read was). A name counts only with what it was
    /// given by: the confidence word of a read that recognised someone (<see cref="ListMatchCondition.WordKey"/>), or the text of a read that has
    /// one (<see cref="TextMatchCondition.DataKey"/>). So a suggestion, and a small face that only linked a track, name no one.
    /// </summary>
    public static IReadOnlyList<string> NamedBy(IReadOnlyDictionary<string, string> data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.GetValueOrDefault(ListMatchCondition.WordKey) is not { Length: > 0 } && data.GetValueOrDefault(TextMatchCondition.DataKey) is not { Length: > 0 })
        {
            return [];
        }

        IEnumerable<string> listed = ListMatchCondition.Identities(data).Values;
        return [.. (data.TryGetValue(DataKey, out string? named) ? listed.Prepend(named) : listed).Distinct(StringComparer.Ordinal)];
    }

    public override string Sql(FilterSqlWriter sql, FilterContext context, string e)
    {
        ArgumentNullException.ThrowIfNull(sql);
        if (Identities.Count == 0 || Cameras is { Count: 0 })
        {
            return "0";
        }

        string Of(string key) => $"json_extract({e}.data, {sql.Value(EventFacts.PathOf(key))})";
        string listed = Of(ListMatchCondition.IdentitiesKey);
        string l = sql.NextObjectAlias();
        return $"({CamerasSql(sql, Cameras, e)}(COALESCE({Of(ListMatchCondition.WordKey)}, '') <> '' OR COALESCE({Of(TextMatchCondition.DataKey)}, '') <> '')"
            + $" AND (COALESCE({Of(DataKey)}, '') IN ({sql.List(Identities)})"
            + $" OR EXISTS (SELECT 1 FROM json_each(CASE WHEN json_valid({listed}) THEN {listed} ELSE '{{}}' END) {l}"
            + $" WHERE typeof({l}.key) = 'text' AND {l}.type = 'text' AND {l}.value IN ({sql.List(Identities)})))"
            + $"{UncalibratedSql(sql, context, e)}{UnsureSql(sql, context, e)})";
    }

    /// <summary>The query form of what <see cref="ReadAlerting.RefusesName"/> adds: an unsure read, or one of old footage, alerts no one.</summary>
    private static string UnsureSql(FilterSqlWriter sql, FilterContext context, string e) =>
        context.Alerting
            ? string.Concat(new[] { FilterEvent.LowKey, ListMatchCondition.QuietKey }
                .Select(key => $" AND COALESCE(json_extract({e}.data, {sql.Value(EventFacts.PathOf(key))}), '') <> 'true'"))
            : string.Empty;

    /// <summary>Whether an event of <paramref name="cameraId"/> is on the cameras Search asked over (any while none were given).</summary>
    internal static bool OnCameras(IReadOnlySet<string>? cameras, string? cameraId) =>
        cameras is null || (cameraId is not null && cameras.Contains(cameraId));

    /// <summary>The query form of <see cref="OnCameras"/>, with its <c>AND</c>; empty while no cameras were given.</summary>
    internal static string CamerasSql(FilterSqlWriter sql, IReadOnlySet<string>? cameras, string e) =>
        cameras is null ? string.Empty : $"{e}.camera_id IN ({sql.List(cameras.Order(StringComparer.Ordinal))}) AND ";

    /// <summary>The query form of <see cref="ReadAlerting.Refuses"/>: an uncalibrated read alerts no one.</summary>
    internal static string UncalibratedSql(FilterSqlWriter sql, FilterContext context, string e) =>
        context.Alerting ? $" AND COALESCE(json_extract({e}.data, {sql.Value(EventFacts.PathOf(FilterEvent.UncalibratedKey))}), '') <> 'true'" : string.Empty;
}

/// <summary>
/// The face conditions (<see cref="IdentityMatchCondition"/>, <see cref="UnknownFaceCondition"/>) read through one reader's eyes (owner,
/// 2026-11-26: face conditions everywhere): each is given the cameras whose faces the reader may read, inside any-of groups too, so a reader
/// without the faces access, or without a camera's recordings, finds no face there, and the rest of the filter reads as ever.
/// </summary>
public static class FaceScope
{
    /// <summary>Whether the conditions hold a face condition, in an any-of too.</summary>
    public static bool Holds(IEnumerable<FilterCondition> conditions)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        return conditions.Any(condition => condition switch
        {
            IdentityMatchCondition or UnknownFaceCondition => true,
            AnyOfCondition anyOf => anyOf.Groups.Any(Holds),
            _ => false,
        });
    }

    /// <summary>The ids of the people the conditions name, each once, in an any-of too.</summary>
    public static IReadOnlyList<string> People(IEnumerable<FilterCondition> conditions)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        return
        [
            .. conditions.SelectMany(condition => condition switch
            {
                IdentityMatchCondition named => named.Identities,
                AnyOfCondition anyOf => anyOf.Groups.SelectMany(People),
                _ => [],
            }).Distinct(StringComparer.Ordinal),
        ];
    }

    /// <summary>The conditions with every face condition read on <paramref name="cameras"/> only; the same when there is none.</summary>
    public static FilterConditions Within(FilterConditions conditions, IReadOnlySet<string> cameras)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        ArgumentNullException.ThrowIfNull(cameras);
        return Holds(conditions.All) ? conditions with { All = [.. conditions.All.Select(condition => Within(condition, cameras))] } : conditions;
    }

    /// <summary>The filter with its face conditions read on <paramref name="cameras"/> only.</summary>
    public static Filter Within(Filter filter, IReadOnlySet<string> cameras)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return filter.Conditions is { } conditions && Holds(conditions.All) ? filter with { Conditions = Within(conditions, cameras) } : filter;
    }

    /// <summary>
    /// The conditions with the person <paramref name="fromId"/> named as <paramref name="intoId"/>, each person once, in an any-of too (a merge
    /// of two people): a filter of the person merged in keeps finding them. Every other condition stays as it is.
    /// </summary>
    public static FilterConditions Repoint(FilterConditions conditions, string fromId, string intoId)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        return conditions with { All = [.. conditions.All.Select(condition => Repoint(condition, fromId, intoId))] };
    }

    private static FilterCondition Repoint(FilterCondition condition, string fromId, string intoId) => condition switch
    {
        IdentityMatchCondition named when named.Identities.Contains(fromId, StringComparer.Ordinal) =>
            named with { Identities = [.. named.Identities.Select(id => id == fromId ? intoId : id).Distinct(StringComparer.Ordinal)] },
        AnyOfCondition anyOf => anyOf with { Groups = [.. anyOf.Groups.Select(group => (IReadOnlyList<FilterCondition>)[.. group.Select(one => Repoint(one, fromId, intoId))])] },
        _ => condition,
    };

    private static FilterCondition Within(FilterCondition condition, IReadOnlySet<string> cameras) => condition switch
    {
        IdentityMatchCondition named => named with { Cameras = cameras },
        UnknownFaceCondition unknown => unknown with { Cameras = cameras },
        AnyOfCondition anyOf => anyOf with { Groups = [.. anyOf.Groups.Select(group => (IReadOnlyList<FilterCondition>)[.. group.Select(one => Within(one, cameras))])] },
        _ => condition,
    };
}
