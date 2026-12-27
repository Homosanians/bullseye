using System.Text.Json.Nodes;

namespace Bullseye.Control.Domain.SmartSearch;

/// <summary>
/// One embedding model's scores for comparing pictures with pictures ("Find similar"): the catalogue entry's <c>imageScoreBands</c>. A
/// picture of the same scene scores far above any sentence (SigLIP 2: the median pair 0.79, a query's best 0.95), so a sentence's bands mean
/// nothing here.
/// </summary>
/// <param name="Least">Under it nothing is answered, however near the query's best.</param>
/// <param name="Margin">How far under the query's best a result may lie.</param>
/// <param name="Good">From it a result reads "good"; under it, "possible".</param>
/// <param name="Strong">From it a result reads "strong".</param>
public sealed record ImageScoreBands(double Least, double Margin, double Good, double Strong)
{
    /// <summary>The words' scores, as a ranked result's word is read from them.</summary>
    public ScoreBand Words => new(Good, Strong);

    /// <summary>
    /// The floors of the labels measured on their own, the entry's <c>labels</c>: how near two pictures of one vehicle lie says nothing of two
    /// pictures of one person.
    /// </summary>
    private Dictionary<string, (double Least, double Margin)> Labels { get; init; } = new(StringComparer.Ordinal);

    /// <summary>The bands for comparing a label with itself: with the label's own floor when it has one. The words stay the model's.</summary>
    public ImageScoreBands For(string? label) =>
        label is not null && Labels.TryGetValue(label, out (double Least, double Margin) floor) ? this with { Least = floor.Least, Margin = floor.Margin } : this;

    /// <summary>The bands of a catalogue entry; null when there are none or they are out of order (no result is then better than a guessed one).</summary>
    public static ImageScoreBands? Parse(JsonNode? node)
    {
        if (node is not JsonObject bands || Number(bands["least"]) is not { } least || Number(bands["margin"]) is not { } margin
            || Number(bands["good"]) is not { } good || Number(bands["strong"]) is not { } strong
            || margin <= 0 || least > good || good > strong)
        {
            return null;
        }

        return LabelFloors(bands["labels"], good) is { } labels ? new ImageScoreBands(least, margin, good, strong) { Labels = labels } : null;
    }

    /// <summary>The labels' own floors, none when the entry names none; null when one is not whole.</summary>
    private static Dictionary<string, (double Least, double Margin)>? LabelFloors(JsonNode? node, double good)
    {
        var floors = new Dictionary<string, (double Least, double Margin)>(StringComparer.Ordinal);
        if (node is null)
        {
            return floors;
        }

        if (node is not JsonObject labels)
        {
            return null;
        }

        foreach ((string label, JsonNode? value) in labels)
        {
            if (value is not JsonObject floor || Number(floor["least"]) is not { } least || Number(floor["margin"]) is not { } margin
                || margin <= 0 || least > good)
            {
                return null;
            }

            floors[label] = (least, margin);
        }

        return floors;
    }

    private static double? Number(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue(out double number) && double.IsFinite(number) ? number : null;
}

/// <summary>
/// What a search by an example is ranked from: objects only (a crop's score against a whole picture was not measured), never the example
/// itself, and only those of <paramref name="allowed"/> when it is given (the example's own label, unless the user widened it). The others
/// are dropped here, before anything is held, so they neither answer nor count as the best the floor is read from.
/// </summary>
public sealed class ExampleSink(IScoreSink inner, string example, string objectKind, IReadOnlySet<string>? allowed = null) : IScoreSink
{
    public void Offer(string ownerKind, string ownerId, string cameraId, float score, long atMs)
    {
        if (ownerKind == objectKind && !string.Equals(ownerId, example, StringComparison.Ordinal) && allowed?.Contains(ownerId) != false)
        {
            inner.Offer(ownerKind, ownerId, cameraId, score, atMs);
        }
    }
}

/// <summary>
/// Which results a search by an example answers: those within <see cref="ImageScoreBands.Margin"/> of the best in the cameras and time asked,
/// and at least <see cref="ImageScoreBands.Least"/>. The best is taken before the other conditions, so a filter only narrows.
/// <para>
/// Measured on a real server (SigLIP 2, 2,049 objects, 400 sources, each owner by its best pair of crops). Scores are compressed
/// and how high a source's best lies varies, so a fixed score alone is the weaker floor: at 0.90 it keeps 87% of the same label, near the best
/// (with the page's 50) it keeps 94%; the least only stops a scope with nothing alike from answering its nearest. Results now keep the
/// example's label by default: among them, those that share a described colour with it are 49% against 15% by chance (37% against 12% on
/// other cameras only). The bands were measured with main-stream crops as the example; rows read from the sub stream are compared too, and
/// were no worse (46 rows of 17 objects: 59% against 48%, too few to say more).
/// </para>
/// </summary>
public static class ExampleFloor
{
    /// <summary>The results answered, best first, all held to one floor.</summary>
    public static IReadOnlyList<RankedOwner> Keep(KindAnswer answer, ImageScoreBands bands) => Keep(answer, _ => bands);

    /// <summary>The results answered, best first, each held to the floor of the bands <paramref name="bandsOf"/> gives for it.</summary>
    public static IReadOnlyList<RankedOwner> Keep(KindAnswer answer, Func<RankedOwner, ImageScoreBands> bandsOf)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(bandsOf);
        if (answer.Top.Count == 0)
        {
            return [];
        }

        double best = answer.Top[0].Score;
        return [.. answer.Best.Where(owner => bandsOf(owner) is var bands && owner.Score >= Math.Max(bands.Least, best - bands.Margin))];
    }
}
