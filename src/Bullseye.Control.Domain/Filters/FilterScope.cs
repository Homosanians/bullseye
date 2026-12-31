namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// What one person may read of what a module's conditions find: the cameras they may read it on. Null is every camera (a removed camera's old
/// events too), and an empty set is none, so it finds nothing and says nothing.
/// </summary>
/// <param name="List">By a list's id (<see cref="ListMatchCondition"/>).</param>
/// <param name="Named">By the id of a known thing (<see cref="IdentityMatchCondition"/>).</param>
/// <param name="Unknown">Of the faces that name no one (<see cref="UnknownFaceCondition"/>).</param>
public sealed record FilterSight(Func<string, IReadOnlySet<string>?> List, Func<string, IReadOnlySet<string>?> Named, Func<IReadOnlySet<string>?> Unknown);

/// <summary>
/// A filter read through one person's eyes: each <c>list_match</c> and <c>identity_match</c> is cut to the lists and the known things they may
/// read, each on the cameras they may read it on, and <c>unknown_face</c> to the cameras whose faces they may read, inside any-of groups too. So
/// one filter may name the things of several modules, and each person finds, and is told of, only what they may see. A condition left with none
/// matches nothing; the rest of the filter reads as ever.
/// </summary>
public static class FilterScope
{
    /// <summary>The conditions as the person of <paramref name="sight"/> reads them. The same when nothing is cut.</summary>
    public static FilterConditions Within(FilterConditions conditions, FilterSight sight)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        ArgumentNullException.ThrowIfNull(sight);
        Dictionary<string, IReadOnlySet<string>> lists = Cut(ListMatchCondition.Named(conditions.All), sight.List);
        Dictionary<string, IReadOnlySet<string>> named = Cut(IdentityMatchCondition.Named(conditions.All), sight.Named);
        IReadOnlySet<string>? unknown = HoldsUnknown(conditions.All) ? sight.Unknown() : null;
        return lists.Count == 0 && named.Count == 0 && unknown is null
            ? conditions
            : conditions with { All = [.. conditions.All.Select(One)] };

        FilterCondition One(FilterCondition condition) => condition switch
        {
            ListMatchCondition list => list with { Lists = Left(list.Lists, lists), Cameras = lists },
            IdentityMatchCondition known => known with { Identities = Left(known.Identities, named), Cameras = named },
            UnknownFaceCondition face => face with { Cameras = unknown },
            AnyOfCondition anyOf => anyOf with { Groups = [.. anyOf.Groups.Select(group => (IReadOnlyList<FilterCondition>)[.. group.Select(One)])] },
            _ => condition,
        };
    }

    /// <summary>Whether the conditions ask who was seen (<c>identity_match</c>, <c>unknown_face</c>), in an any-of too.</summary>
    public static bool AsksWho(IEnumerable<FilterCondition> conditions)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        return conditions.Any(condition => condition switch
        {
            IdentityMatchCondition or UnknownFaceCondition => true,
            AnyOfCondition anyOf => anyOf.Groups.Any(AsksWho),
            _ => false,
        });
    }

    /// <summary>
    /// The conditions with the known thing <paramref name="fromId"/> named as <paramref name="intoId"/>, each once, in an any-of too (a merge
    /// of two people): a filter of the one merged in keeps finding them. Every other condition stays as it is.
    /// </summary>
    public static FilterConditions Repoint(FilterConditions conditions, string fromId, string intoId)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        return conditions with { All = [.. conditions.All.Select(One)] };

        FilterCondition One(FilterCondition condition) => condition switch
        {
            IdentityMatchCondition named when named.Identities.Contains(fromId, StringComparer.Ordinal) =>
                named with { Identities = [.. named.Identities.Select(id => id == fromId ? intoId : id).Distinct(StringComparer.Ordinal)] },
            AnyOfCondition anyOf => anyOf with { Groups = [.. anyOf.Groups.Select(group => (IReadOnlyList<FilterCondition>)[.. group.Select(One)])] },
            _ => condition,
        };
    }

    /// <summary>The ids <paramref name="of"/> reads from each condition, each id once, those of an any-of's groups too.</summary>
    internal static IReadOnlyList<string> IdsOf(IEnumerable<FilterCondition> conditions, Func<FilterCondition, IReadOnlyList<string>> of)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        return [.. conditions.SelectMany(condition => condition is AnyOfCondition anyOf ? anyOf.Groups.SelectMany(group => IdsOf(group, of)) : of(condition)).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Whether an event of <paramref name="cameraId"/> is on the cameras something is read on (any while null).</summary>
    internal static bool OnCameras(IReadOnlySet<string>? cameras, string? cameraId) =>
        cameras is null || (cameraId is not null && cameras.Contains(cameraId));

    /// <summary>The query form of <see cref="OnCameras"/>, with its <c>AND</c>; empty for every camera.</summary>
    internal static string CamerasSql(FilterSqlWriter sql, IReadOnlySet<string>? cameras, string e) =>
        cameras is null ? string.Empty : $"{e}.camera_id IN ({sql.List(cameras.Order(StringComparer.Ordinal))}) AND ";

    /// <summary>
    /// The query form of "one of these, each on its own cameras": <paramref name="oneOf"/> of the ids read on the same cameras is asked once, so
    /// one look-up for most filters, and one more for each module with a rule of its own. <c>0</c> for none.
    /// </summary>
    internal static string EachOnItsCameras(FilterSqlWriter sql, string e, IReadOnlyList<string> ids, IReadOnlyDictionary<string, IReadOnlySet<string>>? cameras,
        Func<IReadOnlyList<string>, string> oneOf)
    {
        string[] each =
        [
            .. ids.GroupBy(id => cameras?.GetValueOrDefault(id) is { } only ? string.Join('\u0001', only.Order(StringComparer.Ordinal).Prepend("only")) : string.Empty, StringComparer.Ordinal)
                .Select(alike => (Cameras: cameras?.GetValueOrDefault(alike.First()), Ids: alike.ToArray()))
                .Where(alike => alike.Cameras is not { Count: 0 })
                .Select(alike => $"({CamerasSql(sql, alike.Cameras, e)}{oneOf(alike.Ids)})"),
        ];
        return each.Length == 0 ? "0" : $"({string.Join(" OR ", each)})";
    }

    private static bool HoldsUnknown(IEnumerable<FilterCondition> conditions) =>
        conditions.Any(condition => condition is UnknownFaceCondition || (condition is AnyOfCondition anyOf && anyOf.Groups.Any(HoldsUnknown)));

    private static Dictionary<string, IReadOnlySet<string>> Cut(IReadOnlyList<string> ids, Func<string, IReadOnlySet<string>?> cameras)
    {
        var cut = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        foreach (string id in ids)
        {
            if (cameras(id) is { } only)
            {
                cut[id] = only;
            }
        }

        return cut;
    }

    private static IReadOnlyList<string> Left(IReadOnlyList<string> ids, Dictionary<string, IReadOnlySet<string>> cut) =>
        [.. ids.Where(id => cut.GetValueOrDefault(id) is not { Count: 0 })];
}
