using System.Text.Json;
using Bullseye.Control.Domain.SmartSearch;

namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// An object's attribute (1g D14): a module's appearance event (one per track, <see cref="FilterEvent.ObjectKey"/> naming its object) whose
/// value of <see cref="Attribute"/> is one of <see cref="Values"/>, at <see cref="MinConfidence"/> or surer when one is given.
/// <para>
/// The event names only values at or above the camera's own least confidence, the best of each attribute, so a condition can only raise
/// that bar, never lower it (the rule for a least confidence). The in-memory form reads the event's data:
/// <see cref="DataKey"/> (attribute to value) and <see cref="ConfidencesKey"/> (attribute to its probability). The query form finds the
/// rows the event names (<see cref="RowsKey"/>) in <c>enrichments</c>, of kind <see cref="RowKind"/>, by their search key
/// <c>&lt;attribute&gt;:&lt;value&gt;</c> and their confidence. An event that names no such value passes nothing, in either form.
/// </para>
/// Label and zone conditions in the same AND group bind to the event's object (<see cref="FilterGroup.Binds"/>, D4).
/// </summary>
public sealed record AttributeCondition(string Attribute, IReadOnlyList<string> Values, double? MinConfidence = null) : EventCondition
{
    public const string Name = "attribute";

    /// <summary>The key of <c>events.data</c> that holds the event's values: a JSON object of attribute to value.</summary>
    public const string DataKey = "attributes";

    /// <summary>The key of <c>events.data</c> that holds each value's probability: a JSON object of attribute to number.</summary>
    public const string ConfidencesKey = "attributeConfidences";

    /// <summary>The key of <c>events.data</c> that holds the ids of the <c>enrichments</c> rows the event names: a JSON array.</summary>
    public const string RowsKey = "enrichmentIds";

    /// <summary>The kind of an attribute's <c>enrichments</c> row.</summary>
    public const string RowKind = "attribute";

    public override string Kind => Name;

    public override bool Passes(FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (ValueOf(e.Data, Attribute) is not { } value || !Values.Contains(value, StringComparer.Ordinal))
        {
            return false;
        }

        return MinConfidence is not { } least || ConfidenceOf(e.Data, Attribute) is { } confidence && confidence >= least;
    }

    public override string Sql(FilterSqlWriter sql, FilterContext context, string e)
    {
        ArgumentNullException.ThrowIfNull(sql);
        if (Values.Count == 0)
        {
            return "0";
        }

        string row = sql.NextObjectAlias();
        string path = sql.Value(EventFacts.PathOf(RowsKey));
        string ids = $"CASE WHEN json_valid(json_extract({e}.data, {path})) THEN json_extract({e}.data, {path}) ELSE '[]' END";
        string keys = sql.List(Values.Select(value => Vocabulary.KeyOf(Attribute, value)));
        string confidence = MinConfidence is { } least ? $" AND {row}.confidence >= {sql.Value(least)}" : string.Empty;
        return $"EXISTS (SELECT 1 FROM enrichments {row} WHERE {row}.id IN (SELECT value FROM json_each({ids})) AND {row}.kind = {sql.Value(RowKind)}"
            + $" AND {row}.search_key IN ({keys}){confidence})";
    }

    /// <summary>The event's value of the attribute; null when it names none, or its data cannot be read.</summary>
    public static string? ValueOf(IReadOnlyDictionary<string, string> data, string attribute)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Read(data, DataKey, attribute) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
    }

    /// <summary>The probability of the event's value of the attribute; null when it gives none.</summary>
    public static double? ConfidenceOf(IReadOnlyDictionary<string, string> data, string attribute)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Read(data, ConfidencesKey, attribute) is { ValueKind: JsonValueKind.Number } value && value.TryGetDouble(out double number) && double.IsFinite(number)
            ? number
            : null;
    }

    /// <summary>The word of an attribute's probability (D13): strong from <see cref="StrengthWords.AttributeStrong"/>, else good (a value the event names is at the camera's bar).</summary>
    public static string WordOf(double confidence) => confidence >= StrengthWords.AttributeStrong ? StrengthWords.Strong : StrengthWords.Good;

    private static JsonElement? Read(IReadOnlyDictionary<string, string> data, string key, string attribute)
    {
        if (!data.TryGetValue(key, out string? text))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(attribute, out JsonElement value)
                ? value.Clone()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
