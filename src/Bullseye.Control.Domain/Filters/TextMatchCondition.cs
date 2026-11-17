using System.Text.Json;
using Bullseye.Control.Domain.Tier2;

namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// The event's read text matches <see cref="Text"/> (1f D9, Task 18): a module's read event (one per track) whose data's <see cref="DataKey"/>
/// is within <see cref="EnrichmentText.Distance"/> of it. <c>?</c> is one character and <c>*</c> any run; the characters a reader confuses
/// are folded alike (Q4), and without a wildcard a text one character off matches too. The query form finds the read through the event's
/// <see cref="ReadKey"/> and the read's folded, indexed search key. An event with no read text matches nothing. Search's own text also
/// finds a read that holds it as a part or is one edit off a part of it (<see cref="Parts"/>); a saved filter's never does.
/// </summary>
public sealed record TextMatchCondition(string Text) : EventCondition
{
    public const string Name = "text_match";

    /// <summary>The key of <c>events.data</c> that holds the read's text, as read.</summary>
    public const string DataKey = "text";

    /// <summary>The key of <c>events.data</c> that holds the id of the read (its <c>enrichments</c> row) the event shows.</summary>
    public const string ReadKey = "enrichmentId";

    /// <summary>The longest text a condition holds, wildcards included.</summary>
    public const int MaxLength = 32;

    public override string Kind => Name;

    /// <summary>
    /// Whether a read that holds the text as a part, or is one edit off a part of it, passes too (<see cref="EnrichmentText.Find"/>, owner
    /// 2026-11-17): Search's own <c>text</c> alone sets it. It is never stored or read back with a saved filter, so a filter means the same in
    /// the feed, Search and its notifications, and a reading that can alert (<see cref="FilterContext.Alerting"/>) ignores it:
    /// alerts stay whole.
    /// </summary>
    public bool Parts { get; init; }

    /// <summary>
    /// With <see cref="Parts"/>, the ids of the reads (<c>enrichments</c> rows) the text finds, as the box's trigram index of read keys
    /// answers it (<c>TextReadStore.Search</c>): the query form passes the events showing one of them, as one edit off cannot be said in
    /// SQL. Null: the in-memory form decides each read with <see cref="EnrichmentText.Find"/>, and the query form finds only a part.
    /// </summary>
    public IReadOnlyCollection<string>? Found { get; init; }

    /// <summary>True when the text asks something: a letter, a digit or a <c>?</c> (a <c>*</c> alone is every read).</summary>
    public static bool IsSearch(string? text) => EnrichmentText.SearchPatterns(text).Count > 0;

    public override bool Passes(FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(context);
        if (!IsSearch(Text) || ReadAlerting.Refuses(e, context) || !e.Data.TryGetValue(DataKey, out string? read))
        {
            return false;
        }

        if (PartsIn(context) && EnrichmentText.PartQuery(Text) is not null && Found is not null)
        {
            return e.Data.TryGetValue(ReadKey, out string? id) && Found.Contains(id);
        }

        return EnrichmentText.SearchMatchOf(Text, read, PartsIn(context)) is not null;
    }

    public override string Sql(FilterSqlWriter sql, FilterContext context, string e)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(context);
        IReadOnlyList<string> patterns = EnrichmentText.SearchPatterns(Text);
        if (patterns.Count == 0)
        {
            return "0";
        }

        if (PartsIn(context) && EnrichmentText.PartQuery(Text) is not null && Found is { Count: 0 })
        {
            // The index found no read: no event can show one, and no event need be read to say so.
            return "0";
        }

        string read = sql.NextObjectAlias();
        string id =$"json_extract({e}.data, {sql.Value(EventFacts.PathOf(ReadKey))})";
        if (PartsIn(context) && EnrichmentText.PartQuery(Text) is { } part)
        {
            // Search's ranked text: the reads the index found, or without them a part of the key (instr; neither a GLOB nor it uses an index).
            string which = Found is not null
                ? $"{read}.id IN (SELECT value FROM json_each({sql.Value(JsonSerializer.Serialize(Found))}))"
                : $"instr({read}.search_key, {sql.Value(part)}) > 0";
            return $"EXISTS (SELECT 1 FROM enrichments {read} WHERE {read}.id = {id} AND {which})";
        }

        // The patterns are folded letters, digits, ? and *: GLOB's own syntax, nothing to escape.
        string any = string.Join(" OR ", patterns.Select(pattern => $"{read}.search_key GLOB {sql.Value(pattern)}"));
        return $"EXISTS (SELECT 1 FROM enrichments {read} WHERE {read}.id = {id} AND ({any}))";
    }

    private bool PartsIn(FilterContext context) => Parts && !context.Alerting;
}
