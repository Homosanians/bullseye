using System.Text.Json;

namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// The event is a match of one of the lists ("plate or face list matches"): its data's <see cref="DataKey"/> is a JSON
/// array of the ids of the lists its read matched, written by the module's ingest (empty until then). A list is named by its id, so
/// renaming it keeps the filter. A list that is gone matches nothing. Missing or unreadable data is no list.
/// </summary>
public sealed record ListMatchCondition(IReadOnlyList<string> Lists) : EventCondition
{
    public const string Name = "list_match";

    /// <summary>The key of <c>events.data</c> that holds the matched lists' ids.</summary>
    public const string DataKey = "lists";

    /// <summary>
    /// The key of <c>events.data</c> that holds, per matched list, the identity whose text matched: a JSON object of list id to identity id. A
    /// list's cooldown is held per (list, identity, camera).
    /// </summary>
    public const string IdentitiesKey = "listIdentities";

    /// <summary>
    /// The key of <c>events.data</c> set to <c>true</c> when the lists, or the known thing it names, were matched by a re-index of old footage:
    /// they are recorded and found, and push no one.
    /// </summary>
    public const string QuietKey = "listsQuiet";

    /// <summary>
    /// The keys of <c>events.data</c> that say who a match of a module whose reads have no text is: the identity's
    /// name, the method that named them ("face", "face crops + body") and the confidence word ("likely", "high"), beside the event's
    /// <c>confidence</c>. A list's notice names the identity by them, so the core names no module.
    /// </summary>
    public const string NameKey = "name", MethodKey = "method", WordKey = "word";

    public override string Kind => Name;

    /// <summary>
    /// By list id, the cameras whose matches of that list the reader may read (its module's own rule), set on every reading for a person
    /// (<see cref="ListScope"/>): a match on any other camera never passes by that list. A list with no entry is read on every camera, and null
    /// reads every list so; never stored with the filter.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlySet<string>>? Cameras { get; init; }

    public override bool Passes(FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        return Lists.Count > 0 && !ReadAlerting.Refuses(e, context)
            && Matched(e.Data).Any(id => Lists.Contains(id, StringComparer.Ordinal) && IdentityMatchCondition.OnCameras(CamerasOf(id), e.CameraId));
    }

    private IReadOnlySet<string>? CamerasOf(string listId) => Cameras?.GetValueOrDefault(listId);

    public override string Sql(FilterSqlWriter sql, FilterContext context, string e)
    {
        ArgumentNullException.ThrowIfNull(sql);
        if (Lists.Count == 0)
        {
            return "0";
        }

        // The lists read on the same cameras are asked together: one look-up for most filters, one more for each module with a rule of its own.
        string[] each =
        [
            .. Lists.GroupBy(id => CamerasOf(id) is { } cameras ? string.Join('\u0001', cameras.Order(StringComparer.Ordinal).Prepend("only")) : string.Empty, StringComparer.Ordinal)
                .Select(alike => (Cameras: CamerasOf(alike.First()), Lists: alike.ToArray()))
                .Where(alike => alike.Cameras is not { Count: 0 })
                .Select(alike => $"({IdentityMatchCondition.CamerasSql(sql, alike.Cameras, e)}{OneOf(sql, e, alike.Lists)})"),
        ];
        return each.Length == 0 ? "0" : $"({string.Join(" OR ", each)})";
    }

    private static string OneOf(FilterSqlWriter sql, string e, IReadOnlyList<string> lists)
    {
        string l = sql.NextObjectAlias();
        return $"EXISTS (SELECT 1 FROM json_each({Facts.Array(sql, e, DataKey)}) {l} WHERE typeof({l}.key) = 'integer' AND {l}.type = 'text' AND {l}.value IN ({sql.List(lists)}))";
    }

    /// <summary>The ids of the lists an event's data says it matched; none when missing or unreadable.</summary>
    public static IReadOnlyList<string> Matched(IReadOnlyDictionary<string, string> data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (!data.TryGetValue(DataKey, out string? text))
        {
            return [];
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Array
                ? [.. document.RootElement.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)]
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The identity that matched each list, by the event's data; none when missing or unreadable.</summary>
    public static IReadOnlyDictionary<string, string> Identities(IReadOnlyDictionary<string, string> data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var identities = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!data.TryGetValue(IdentitiesKey, out string? text))
        {
            return identities;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty property in document.RootElement.EnumerateObject().Where(property => property.Value.ValueKind == JsonValueKind.String))
                {
                    identities[property.Name] = property.Value.GetString()!;
                }
            }
        }
        catch (JsonException)
        {
            identities.Clear();
        }

        return identities;
    }

    /// <summary>The ids of the lists this condition, or any condition nested in an OR group of it, names; none for a filter without one.</summary>
    public static IReadOnlyList<string> Named(IEnumerable<FilterCondition> conditions)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        var named = new List<string>();
        foreach (FilterCondition condition in conditions)
        {
            switch (condition)
            {
                case ListMatchCondition listMatch:
                    named.AddRange(listMatch.Lists.Where(id => !named.Contains(id, StringComparer.Ordinal)));
                    break;
                case AnyOfCondition anyOf:
                    foreach (IReadOnlyList<FilterCondition> group in anyOf.Groups)
                    {
                        named.AddRange(Named(group).Where(id => !named.Contains(id, StringComparer.Ordinal)));
                    }

                    break;
            }
        }

        return named;
    }
}

/// <summary>
/// A filter's lists read through one person's eyes: each <c>list_match</c> is cut to the lists they may read, and each list to the cameras they
/// may read it on, inside any-of groups too, so one filter may name the lists of several modules and each person finds, and is told of, only
/// what they may see. One left with no list matches nothing; the rest of the filter reads as ever.
/// </summary>
public static class ListScope
{
    /// <summary>
    /// The conditions with every list read only on the cameras <paramref name="cameras"/> answers for its id: null for every camera, none for a
    /// list they may not read at all. The same when nothing is cut.
    /// </summary>
    public static FilterConditions Within(FilterConditions conditions, Func<string, IReadOnlySet<string>?> cameras)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        ArgumentNullException.ThrowIfNull(cameras);
        var cut = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        foreach (string id in ListMatchCondition.Named(conditions.All))
        {
            if (cameras(id) is { } only)
            {
                cut[id] = only;
            }
        }

        return cut.Count == 0 ? conditions : conditions with { All = [.. conditions.All.Select(condition => Within(condition, cut))] };
    }

    private static FilterCondition Within(FilterCondition condition, Dictionary<string, IReadOnlySet<string>> cut) => condition switch
    {
        ListMatchCondition named => named with { Lists = [.. named.Lists.Where(id => cut.GetValueOrDefault(id) is not { Count: 0 })], Cameras = cut },
        AnyOfCondition anyOf => anyOf with { Groups = [.. anyOf.Groups.Select(group => (IReadOnlyList<FilterCondition>)[.. group.Select(one => Within(one, cut))])] },
        _ => condition,
    };
}
