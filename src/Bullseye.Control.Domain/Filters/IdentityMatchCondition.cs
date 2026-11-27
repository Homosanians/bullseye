namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// The event names one of these people (1h Task 13, the "a face from a list" by person): a module's read event whose data's
/// <see cref="DataKey"/> is one of <see cref="Identities"/> and that carries the confidence word the name was given with
/// (<see cref="ListMatchCondition.WordKey"/>). Only a naming match writes the key, so a suggestion, a small face that only linked a track and
/// a body link never pass. A person is named by their id, so renaming them keeps the filter; one who is gone matches nothing new.
/// </summary>
public sealed record IdentityMatchCondition(IReadOnlyList<string> Identities) : EventCondition
{
    public const string Name = "identity_match";

    /// <summary>The key of <c>events.data</c> that holds the id of the person a read named.</summary>
    public const string DataKey = "identityId";

    /// <summary>The most people one condition names.</summary>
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
        return Identities.Count > 0 && !ReadAlerting.Refuses(e, context) && OnCameras(Cameras, e.CameraId)
            && e.Data.TryGetValue(DataKey, out string? named) && Identities.Contains(named, StringComparer.Ordinal)
            && e.Data.TryGetValue(ListMatchCondition.WordKey, out string? word) && !string.IsNullOrEmpty(word);
    }

    public override string Sql(FilterSqlWriter sql, FilterContext context, string e)
    {
        ArgumentNullException.ThrowIfNull(sql);
        if (Identities.Count == 0 || Cameras is { Count: 0 })
        {
            return "0";
        }

        string named = $"json_extract({e}.data, {sql.Value(EventFacts.PathOf(DataKey))})";
        string word = $"json_extract({e}.data, {sql.Value(EventFacts.PathOf(ListMatchCondition.WordKey))})";
        return $"({CamerasSql(sql, Cameras, e)}{named} IN ({sql.List(Identities)}) AND COALESCE({word}, '') <> ''{UncalibratedSql(sql, context, e)})";
    }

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
    /// of two people, 1h Task 16b): a filter of the person merged in keeps finding them. Every other condition stays as it is.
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
