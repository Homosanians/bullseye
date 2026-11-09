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

    public override string Kind => Name;

    public override bool Passes(FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        return Lists.Count > 0 && Matched(e.Data).Any(id => Lists.Contains(id, StringComparer.Ordinal));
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
}
