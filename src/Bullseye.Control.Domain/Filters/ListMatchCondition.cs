using System.Text.Json;

namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// The event is a match of one of the lists (the "plate or face list matches", 1f Q1): its data's <see cref="DataKey"/> is a JSON
/// array of the ids of the lists its read matched, written by the module's ingest (1f Task 14; empty until then). A list is named by its id, so
/// renaming it keeps the filter. A list that is gone matches nothing. Missing or unreadable data is no list.
/// </summary>
public sealed record ListMatchCondition(IReadOnlyList<string> Lists) : EventCondition
{
    public const string Name = "list_match";

    /// <summary>The key of <c>events.data</c> that holds the matched lists' ids.</summary>
    public const string DataKey = "lists";

    /// <summary>
    /// The key of <c>events.data</c> that holds, per matched list, the identity whose text matched: a JSON object of list id to identity id. A
    /// list's cooldown is held per (list, identity, camera) (1f D14).
    /// </summary>
    public const string IdentitiesKey = "listIdentities";

    /// <summary>
    /// The key of <c>events.data</c> set to <c>true</c> when the lists were matched by a re-index of old footage: they are recorded and
    /// found, and push no one.
    /// </summary>
    public const string QuietKey = "listsQuiet";

    /// <summary>
    /// The keys of <c>events.data</c> that say who a match of a module whose reads have no text is (1h Task 11): the identity's
    /// name, the method that named them ("face", "face crops + body") and the confidence word ("likely", "high"), beside the event's
    /// <c>confidence</c>. A list's notice names the identity by them, so the core names no module.
    /// </summary>
    public const string NameKey = "name", MethodKey = "method", WordKey = "word";

    public override string Kind => Name;

    public override bool Passes(FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        return Lists.Count > 0 && !ReadAlerting.Refuses(e, context) && Matched(e.Data).Any(id => Lists.Contains(id, StringComparer.Ordinal));
    }

    public override string Sql(FilterSqlWriter sql, FilterContext context, string e)
    {
        ArgumentNullException.ThrowIfNull(sql);
        if (Lists.Count == 0)
        {
            return "0";
        }

        string l = sql.NextObjectAlias();
        return $"EXISTS (SELECT 1 FROM json_each({Facts.Array(sql, e, DataKey)}) {l} WHERE typeof({l}.key) = 'integer' AND {l}.type = 'text' AND {l}.value IN ({sql.List(Lists)}))";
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
