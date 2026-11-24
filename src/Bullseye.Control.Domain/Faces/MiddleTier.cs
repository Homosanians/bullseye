namespace Bullseye.Control.Domain.Faces;

/// <summary>What a track's faces say about who it is.</summary>
public enum FaceOutcome
{
    /// <summary>No enrolled person is close enough: the face stays unknown.</summary>
    Unknown,

    /// <summary>An enrolled person is named: the only outcome that may alert (the fusion rule).</summary>
    Named,

    /// <summary>A near miss: shown on the review item only; it never alerts, fires a rule or puts the track on a list.</summary>
    Suggested,
}

/// <summary>
/// A track's face decision: the person named or suggested, the confidence (the best supporting crop's score), the method shown beside it
/// (<see cref="MiddleTier.FaceMethod"/> or <see cref="MiddleTier.CropsAndBodyMethod"/>) and the crops it rests on.
/// </summary>
public sealed record FaceDecision(FaceOutcome Outcome, string? IdentityId, double Confidence, string? Method, IReadOnlyList<string> Crops)
{
    public static FaceDecision Unknown { get; } = new(FaceOutcome.Unknown, null, 0, null, []);
}

/// <summary>
/// The face decision of one track (1h D5 as amended on 2026-11-24, owner approved), from its face crops scored apart against the enrolled
/// galleries (<see cref="FaceMatcher"/>). No vector of the track is ever averaged (owner rule): each crop keeps its own vector and score,
/// and the decision is scored by its best crop. In order:
/// <list type="number">
/// <item><b>Face:</b> a crop at or above <see cref="Settings.SettingPaths.FaceMatchThreshold"/> that is not <see cref="FaceCrop.Small"/> names its best person.</item>
/// <item><b>Face crops + body (the middle tier):</b> at least <see cref="AgreeingCrops"/> crops that body re-ID linked to the track
/// (<see cref="FaceCrop.BodyLinked"/>: the amendment's gallery, gates, top-3 score and link rule, run on the AI host within the job), each at
/// or above the threshold with the same best person, name that person; small crops may take part.</item>
/// <item><b>Suggestion:</b> otherwise the best crop at or above the threshold minus <see cref="SuggestMargin"/> suggests its person, with
/// the middle tier's method when two linked crops agree at that level.</item>
/// </list>
/// Pure.
/// </summary>
public static class MiddleTier
{
    /// <summary>The method of a name or suggestion made by one crop.</summary>
    public const string FaceMethod = "face";

    /// <summary>The method of a name or suggestion made by the middle tier: several crops of the track, checked by body re-ID.</summary>
    public const string CropsAndBodyMethod = "face crops + body";

    /// <summary>
    /// How far below the threshold a crop still suggests (D5's constant until calibration; the 1h spike: about 1 false match in 1,000 for
    /// ResNet-50). Not a setting: no working feature would read one yet.
    /// </summary>
    public const double SuggestMargin = 0.05;

    /// <summary>
    /// The confidence word of every name before calibration (Q1): "likely" at most, never "high". Task 9 brings the calibrated words.
    /// </summary>
    public const string UncalibratedWord = "likely";

    /// <summary>How many body-linked crops must agree on one person for the middle tier to name them.</summary>
    public const int AgreeingCrops = 2;

    /// <summary>The track's decision; <see cref="FaceDecision.Unknown"/> when no crop comes near an enrolled person.</summary>
    /// <param name="threshold">The camera's <see cref="Settings.SettingPaths.FaceMatchThreshold"/>.</param>
    public static FaceDecision Decide(IReadOnlyList<FaceCrop> crops, IReadOnlyList<GalleryFace> gallery, double threshold)
    {
        ArgumentNullException.ThrowIfNull(crops);
        ArgumentNullException.ThrowIfNull(gallery);
        var scored = new List<(FaceCrop Crop, IdentityScore Top)>();
        foreach (FaceCrop crop in crops)
        {
            if (FaceMatcher.Scores(crop, gallery) is [{ } top, ..])
            {
                scored.Add((crop, top));
            }
        }

        // Best first; a tie to the crop given first.
        (FaceCrop Crop, IdentityScore Top)[] ranked = [.. scored.Select((each, index) => (each, index))
            .OrderByDescending(each => each.each.Top.Score)
            .ThenBy(each => each.index)
            .Select(each => each.each)];

        foreach ((FaceCrop crop, IdentityScore top) in ranked)
        {
            if (!crop.Small && top.Score >= threshold)
            {
                return new FaceDecision(FaceOutcome.Named, top.IdentityId, top.Score, FaceMethod, [crop.Id]);
            }
        }

        if (Agreeing(ranked, threshold) is { } named)
        {
            return named with { Outcome = FaceOutcome.Named };
        }

        double near = threshold - SuggestMargin;
        if (Agreeing(ranked, near) is { } agreed)
        {
            return agreed with { Outcome = FaceOutcome.Suggested };
        }

        return ranked.FirstOrDefault(each => each.Top.Score >= near) is { Crop: { } best, Top: { } person }
            ? new FaceDecision(FaceOutcome.Suggested, person.IdentityId, person.Score, FaceMethod, [best.Id])
            : FaceDecision.Unknown;
    }

    /// <summary>The person at least <see cref="AgreeingCrops"/> body-linked crops at or above <paramref name="least"/> agree on; the best such group.</summary>
    private static FaceDecision? Agreeing((FaceCrop Crop, IdentityScore Top)[] ranked, double least)
    {
        IGrouping<string, (FaceCrop Crop, IdentityScore Top)>? group = ranked
            .Where(each => each.Crop.BodyLinked && each.Top.Score >= least)
            .GroupBy(each => each.Top.IdentityId, StringComparer.Ordinal)
            .FirstOrDefault(each => each.Count() >= AgreeingCrops);
        return group is null
            ? null
            : new FaceDecision(FaceOutcome.Named, group.Key, group.First().Top.Score, CropsAndBodyMethod, [.. group.Select(each => each.Crop.Id)]);
    }
}
