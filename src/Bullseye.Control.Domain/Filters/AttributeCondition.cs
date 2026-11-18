using System.Text.Json;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.SmartSearch;

namespace Bullseye.Control.Domain.Filters;

/// <summary>One attribute value an object's stored rows hold (<c>enrichments</c>): the attribute, the value and its probability.</summary>
public sealed record StoredAttributeValue(string Attribute, string Value, double Confidence);

/// <summary>
/// An object's attribute (1g D14): an event about an object whose value of <see cref="Attribute"/> is one of
/// <see cref="Values"/>, at <see cref="MinConfidence"/> or surer when one is given.
/// <para>
/// <b>An enriched event</b> (<see cref="EventEnrichment"/>) names only the best value of each attribute at or above the camera's own least
/// confidence, so a condition can only raise that bar, never lower it (the rule for a least confidence). The in-memory form reads
/// the module's part of the event's data. The query form finds the rows the part names in <c>enrichments</c>, of kind <see cref="RowKind"/>,
/// by their search key <c>&lt;attribute&gt;:&lt;value&gt;</c> and their confidence.
/// </para>
/// <para>
/// <b>An event never enriched</b> (a track described before results were kept on its event; no data was migrated) is read from its object's
/// stored rows by the same rule: the attribute's surest value, at or above the camera's least (<see cref="FilterCamera.AttributeLeast"/>).
/// Both forms need the box's lookups for it (<see cref="FilterContext.StoredAttributes"/>); without them such an event passes nothing.
/// </para>
/// </summary>
public sealed record AttributeCondition(string Attribute, IReadOnlyList<string> Values, double? MinConfidence = null) : EventCondition
{
    public const string Name = "attribute";

    /// <summary>The name, in a module's part, of the event's values.</summary>
    public const string DataKey = EventEnrichment.AttributesName;

    /// <summary>The name, in a module's part, of each value's probability.</summary>
    public const string ConfidencesKey = EventEnrichment.ConfidencesName;

    /// <summary>The name, in a module's part, of the ids of the <c>enrichments</c> rows it names.</summary>
    public const string RowsKey = EventEnrichment.RowsName;

    /// <summary>The kind of an attribute's <c>enrichments</c> row.</summary>
    public const string RowKind = "attribute";

    public override string Kind => Name;

    public override bool Passes(FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(context);
        if (context.Alerting && EventEnrichment.IsQuiet(e.Data))
        {
            return false;
        }

        foreach ((string value, double? confidence) in ValuesOf(e, context, Attribute))
        {
            if (Values.Contains(value, StringComparer.Ordinal) && (MinConfidence is not { } least || confidence is { } sure && sure >= least))
            {
                return true;
            }
        }

        return false;
    }

    public override string Sql(FilterSqlWriter sql, FilterContext context, string e)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(context);
        if (Values.Count == 0)
        {
            return "0";
        }

        string part = "j" + sql.NextObjectAlias();
        string id = "j" + sql.NextObjectAlias();
        string row = sql.NextObjectAlias();
        string glob = sql.Value(EventEnrichment.Prefix + "*");
        string path = sql.Value("$." + RowsKey);
        string ids = $"CASE WHEN json_valid({part}.value) THEN json_extract({part}.value, {path}) END";
        string keys = sql.List(Values.Select(value => Vocabulary.KeyOf(Attribute, value)));
        string confidence = MinConfidence is { } least ? $" AND {row}.confidence >= {sql.Value(least)}" : string.Empty;
        // CROSS JOIN keeps this order: the box never runs ANALYZE, and from the other end each event would walk the table.
        string enriched = $"EXISTS (SELECT 1 FROM json_each({e}.data) {part} CROSS JOIN json_each({ids}) {id} CROSS JOIN enrichments {row} ON {row}.id = {id}.value"
            + $" WHERE {part}.key GLOB {glob} AND {row}.kind = {sql.Value(RowKind)} AND {row}.search_key IN ({keys}){confidence})";
        string has = "j" + sql.NextObjectAlias();
        return $"(CASE WHEN EXISTS (SELECT 1 FROM json_each({e}.data) {has} WHERE {has}.key GLOB {glob}) THEN {enriched} ELSE {StoredSql(sql, context, e, keys)} END)";
    }

    /// <summary>The query form over an event's object's stored rows: a value asked for, at the camera's least, with no surer value of the attribute.</summary>
    private string StoredSql(FilterSqlWriter sql, FilterContext context, string e, string keys)
    {
        if (context.StoredAttributes is null || context.StoredAttributesModule is not { } module)
        {
            return "0";
        }

        string[] bars = [.. context.Cameras.Where(camera => camera.AttributeLeast is not null)
            .Select(camera => $"WHEN {sql.Value(camera.CameraId)} THEN {sql.Value(camera.AttributeLeast!.Value)}")];
        if (bars.Length == 0)
        {
            return "0";
        }

        string o = sql.NextObjectAlias();
        string row = sql.NextObjectAlias();
        string surer = sql.NextObjectAlias();
        string from = sql.Value(Attribute + ":");
        string to = sql.Value(Attribute + ";");
        string confidence = MinConfidence is { } least ? $" AND {row}.confidence >= {sql.Value(least)}" : string.Empty;
        string kind = sql.Value(RowKind);
        string owner = sql.Value(module);

        // The order and the indexes are named: event, its object, that object's rows. Never from the rows of a search key across the box.
        return $"EXISTS (SELECT 1 FROM objects {o} INDEXED BY objects_by_event CROSS JOIN enrichments {row} INDEXED BY enrichments_by_object"
            + $" ON {row}.object_id = {o}.id AND {row}.module = {owner} AND {row}.kind = {kind} WHERE {o}.event_id = {e}.id"
            + $" AND {row}.search_key IN ({keys}){confidence}"
            + $" AND {row}.confidence >= CASE {e}.camera_id {string.Join(' ', bars)} END"
            + $" AND NOT EXISTS (SELECT 1 FROM enrichments {surer} INDEXED BY enrichments_by_object WHERE {surer}.object_id = {row}.object_id"
            + $" AND {surer}.module = {owner} AND {surer}.kind = {kind}"
            + $" AND {surer}.search_key >= {from} AND {surer}.search_key < {to} AND {surer}.confidence > {row}.confidence))";
    }

    /// <summary>
    /// What the event says of the attribute, each with its probability: its enrichment's one value, or, on an event never enriched, its
    /// object's surest stored value (more than one when they tie), at or above the camera's least. None when it names none.
    /// </summary>
    public static IReadOnlyList<(string Value, double? Confidence)> ValuesOf(FilterEvent e, FilterContext context, string attribute)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(context);
        if (EventEnrichment.Has(e.Data))
        {
            return ValueOf(e.Data, attribute) is { } value ? [(value, ConfidenceOf(e.Data, attribute))] : [];
        }

        // A reading that can alert waits for the enrichment: an event being told is one the module has just written to.
        if (context.Alerting || context.StoredAttributes is not { } stored || e.ObjectId is not { } objectId
            || context.Cameras.FirstOrDefault(camera => camera.CameraId == e.CameraId)?.AttributeLeast is not { } least)
        {
            return [];
        }

        StoredAttributeValue[] rows = [.. stored(objectId).Where(row => row.Attribute == attribute)];
        if (rows.Length == 0)
        {
            return [];
        }

        double best = rows.Max(row => row.Confidence);
        return best < least ? [] : [.. rows.Where(row => row.Confidence == best).Select(row => (row.Value, (double?)row.Confidence))];
    }

    /// <summary>The value of the attribute the event's enrichment names; null when it names none, or its data cannot be read.</summary>
    public static string? ValueOf(IReadOnlyDictionary<string, string> data, string attribute)
    {
        ArgumentNullException.ThrowIfNull(data);
        return EventEnrichment.Find(data, DataKey, attribute) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
    }

    /// <summary>The probability of the value the event's enrichment names; null when it gives none.</summary>
    public static double? ConfidenceOf(IReadOnlyDictionary<string, string> data, string attribute)
    {
        ArgumentNullException.ThrowIfNull(data);
        return EventEnrichment.Find(data, ConfidencesKey, attribute) is { ValueKind: JsonValueKind.Number } value && value.TryGetDouble(out double number) && double.IsFinite(number)
            ? number
            : null;
    }

    /// <summary>The word of an attribute's probability (D13): strong from <see cref="StrengthWords.AttributeStrong"/>, else good (a value the event names is at the camera's bar).</summary>
    public static string WordOf(double confidence) => confidence >= StrengthWords.AttributeStrong ? StrengthWords.Strong : StrengthWords.Good;
}
