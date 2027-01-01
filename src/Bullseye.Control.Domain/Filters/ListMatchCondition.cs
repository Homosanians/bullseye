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
    /// The key of <c>events.data</c> set to <c>true</c> on every module's read made from old footage (a re-index, a catch-up), whatever it read:
    /// it is recorded and found, and pushes no one by any filter.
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
    /// (<see cref="FilterScope"/>): a match on any other camera never passes by that list. A list with no entry is read on every camera, and null
    /// reads every list so; never stored with the filter.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlySet<string>>? Cameras { get; init; }

    public override bool Passes(FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        return Lists.Count > 0 && !ReadAlerting.Refuses(e, context)
            && Matched(e.Data).Any(id => Lists.Contains(id, StringComparer.Ordinal) && FilterScope.OnCameras(Cameras?.GetValueOrDefault(id), e.CameraId));
    }

    public override string Sql(FilterSqlWriter sql, FilterContext context, string e)
    {
        ArgumentNullException.ThrowIfNull(sql);
        return FilterScope.EachOnItsCameras(sql, e, Lists, Cameras, ids => OneOf(sql, e, ids));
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
    public static IReadOnlyList<string> Named(IEnumerable<FilterCondition> conditions) =>
        FilterScope.IdsOf(conditions, condition => condition is ListMatchCondition named ? named.Lists : []);
}
