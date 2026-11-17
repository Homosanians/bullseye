using Bullseye.Control.Domain.Tier2;

namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// The event's read text matches <see cref="Text"/> (1f D9, Task 18): a module's read event (one per track) whose data's <see cref="DataKey"/>
/// is within <see cref="EnrichmentText.Distance"/> of it. <c>?</c> is one character and <c>*</c> any run; the characters a reader confuses
/// are folded alike (Q4), and without a wildcard a text one character off matches too. The query form finds the read through the event's
/// <see cref="ReadKey"/> and the read's folded, indexed search key. An event with no read text matches nothing. Search's own text also
/// finds a read that holds it as a part (<see cref="Parts"/>); a saved filter's never does.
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
    /// Whether a read that holds the text as a part passes too (<see cref="EnrichmentText.PartQuery"/>): Search's own
    /// <c>text</c> alone sets it. It is never stored or read back with a saved filter, so a filter means the same in the feed, Search and
    /// its notifications, and a reading that can alert (<see cref="FilterContext.Alerting"/>) ignores it: alerts stay whole.
    /// </summary>
    public bool Parts { get; init; }

    /// <summary>True when the text asks something: a letter, a digit or a <c>?</c> (a <c>*</c> alone is every read).</summary>
    public static bool IsSearch(string? text) => EnrichmentText.SearchPatterns(text).Count > 0;

    public override bool Passes(FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(context);
        return IsSearch(Text) && !ReadAlerting.Refuses(e, context) && e.Data.TryGetValue(DataKey, out string? read)
            && EnrichmentText.SearchMatchOf(Text, read, PartsIn(context)) is not null;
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

        // The patterns are folded letters, digits, ? and *: GLOB's own syntax, nothing to escape. A part is looked up with instr (a GLOB
        // with a star each side is no faster, and neither narrows by the index): one row by its id per event, as the patterns are.
        string read = sql.NextObjectAlias();
        string any = string.Join(" OR ", patterns.Select(pattern => $"{read}.search_key GLOB {sql.Value(pattern)}"));
        if (PartsIn(context) && EnrichmentText.PartQuery(Text) is { } part)
        {
            any += $" OR instr({read}.search_key, {sql.Value(part)}) > 0";
        }

        return $"EXISTS (SELECT 1 FROM enrichments {read} WHERE {read}.id = json_extract({e}.data, {sql.Value(EventFacts.PathOf(ReadKey))}) AND ({any}))";
    }

    private bool PartsIn(FilterContext context) => Parts && !context.Alerting;
}
