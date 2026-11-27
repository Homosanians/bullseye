using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.SmartSearch;

namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// A text's vector as kept (1g D11): the module whose image vectors it is compared with, the model and version that read it, the vector in
/// the <c>embeddings.vector</c> encoding, and that model's measured bands (null when the catalogue has none: no score then earns a word).
/// </summary>
public sealed record TextVector(string Module, string Model, string ModelVersion, byte[] Vector, ScoreBands? Bands);

/// <summary>
/// An object that looks like a sentence (1g D14): an event about an object (its own detection, <see cref="FilterEvent.ObjectId"/>,
/// or a module's read naming it, <see cref="FilterEvent.ObjectKey"/>) that has an image vector, of the model and version of a kept vector of <see cref="Text"/>, whose cosine to it reaches the band of
/// <see cref="Strength"/> (<see cref="StrengthWords.Good"/> or <see cref="StrengthWords.Strong"/>, the model's band for the text's language,
/// <see cref="ScoreBands.For"/>). An object passes by its best crop, never by an average of its crops.
/// <para>
/// Stateless: the text's vectors come from the box's cache (<see cref="FilterContext.TextVectors"/>), and the in-memory form reads the
/// object's vectors through <see cref="FilterContext.BestCosine"/>. The query form asks the same of <c>embeddings</c> through
/// <see cref="FilterSqlWriter.CosineFunction"/>. A text with no kept vector (the worker away when it was asked, or no text model
/// installed) passes nothing in either form, and <see cref="FilterConditions.Check(FilterConditions, Func{string, bool}?, bool)"/> reports
/// it, naming the text model when none is installed and the worker otherwise.
/// </para>
/// </summary>
public sealed record DescribesCondition(string Text, string Strength) : EventCondition
{
    public const string Name = "describes";

    /// <summary>The longest text a condition holds.</summary>
    public const int MaxLength = 200;

    /// <summary>The owner kind of an object's vectors in <c>embeddings</c>.</summary>
    public const string OwnerKind = "object";

    /// <summary>The kind of an image vector in <c>embeddings</c>.</summary>
    public const string VectorKind = "image";

    public override string Kind => Name;

    public override bool Passes(FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(context);
        // A reading that can alert asks only once the module has written to the object's event, so a live track's other updates cost nothing.
        if (ObjectOf(e) is not { } objectId || context.TextVectors is null || context.BestCosine is null
            || (context.Alerting && e.ObjectId is not null && !EventEnrichment.Has(e.Data))
            || (context.Alerting && EventEnrichment.IsQuiet(e.Data)))
        {
            return false;
        }

        foreach (TextVector vector in context.TextVectors(Text))
        {
            if (Least(vector) is { } least && context.BestCosine(objectId, vector) is { } score && score >= least)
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
        var any = new List<string>();
        foreach (TextVector vector in context.TextVectors?.Invoke(Text) ?? [])
        {
            if (Least(vector) is not { } least)
            {
                continue;
            }

            string Matches(string v) => $"{v}.module = {sql.Value(vector.Module)} AND {v}.model = {sql.Value(vector.Model)} AND {v}.model_version = {sql.Value(vector.ModelVersion)}"
                + $" AND {FilterSqlWriter.CosineFunction}({v}.vector, {sql.Value(vector.Vector)}) >= {sql.Value(least)}";

            // The order and the indexes are named (the box never runs ANALYZE): the event's object, then that object's vectors.
            string o = sql.NextObjectAlias();
            string v = sql.NextObjectAlias();
            any.Add($"EXISTS (SELECT 1 FROM objects {o} INDEXED BY objects_by_event CROSS JOIN embeddings {v} INDEXED BY embeddings_by_owner"
                + $" ON {v}.owner_kind = {sql.Value(OwnerKind)} AND {v}.owner_id = {o}.id AND {v}.kind = {sql.Value(VectorKind)}"
                + $" WHERE {o}.event_id = {e}.id AND {Matches(v)})");

            // A module's read names its object in its data.
            string named = sql.NextObjectAlias();
            string about = sql.NextObjectAlias();
            any.Add($"EXISTS (SELECT 1 FROM embeddings {named} INDEXED BY embeddings_by_owner CROSS JOIN objects {about} ON {about}.id = {named}.owner_id"
                + $" WHERE {named}.owner_kind = {sql.Value(OwnerKind)} AND {named}.owner_id = json_extract({e}.data, {sql.Value(EventFacts.PathOf(FilterEvent.ObjectKey))})"
                + $" AND {named}.kind = {sql.Value(VectorKind)} AND {Matches(named)})");
        }

        return any.Count switch
        {
            0 => "0",
            1 => any[0],
            _ => "(" + string.Join(" OR ", any) + ")",
        };
    }

    /// <summary>
    /// The best score of the event's object over the text's kept vectors, with its word (none below good); null when the event names no
    /// object, the text has no kept vector, or the object no vector of theirs. What "Why is this here?" shows.
    /// </summary>
    public (double Score, string? Word)? Best(FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(context);
        if (ObjectOf(e) is not { } objectId || context.TextVectors is null || context.BestCosine is null)
        {
            return null;
        }

        (double Score, string? Word)? best = null;
        foreach (TextVector vector in context.TextVectors(Text))
        {
            if (context.BestCosine(objectId, vector) is not { } score)
            {
                continue;
            }

            string? word = vector.Bands is { } bands ? StrengthWords.Of(score, bands.For(Text)) : null;
            if (best is not { } held || Rank(word) > Rank(held.Word) || Rank(word) == Rank(held.Word) && score > held.Score)
            {
                best = (score, word);
            }
        }

        return best;
    }

    /// <summary>The object the event is about: its own, or the one a module's read names.</summary>
    private static string? ObjectOf(FilterEvent e) => e.ObjectId ?? e.Data.GetValueOrDefault(FilterEvent.ObjectKey);

    /// <summary>The cosine the condition asks of this vector: its model's band for the text's language, at the condition's strength.</summary>
    private double? Least(TextVector vector) => vector.Bands is { } bands ? StrengthWords.Least(Strength, bands.For(Text)) : null;

    private static int Rank(string? word) => word switch
    {
        StrengthWords.Strong => 2,
        StrengthWords.Good => 1,
        _ => 0,
    };
}
