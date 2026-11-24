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
/// and the decision is scored by its best crop. A <see cref="FaceCrop.Small"/> crop (below <see cref="Settings.SettingPaths.FaceMinSize"/>,
/// the owner's guard against false matches) only links a track: it never names, suggests or adds certainty, alone or in agreement.
/// <list type="number">
/// <item><b>Name:</b> the best large crop at or above <see cref="Settings.SettingPaths.FaceMatchThreshold"/> names its best person. Only
/// such a crop ever names anyone.</item>
/// <item><b>Suggestion:</b> otherwise the best large crop at or above the threshold minus <see cref="SuggestMargin"/> suggests its person.</item>
/// <item><b>Method:</b> <see cref="CropsAndBodyMethod"/> when at least <see cref="AgreeingCrops"/> large crops of the best crop's own job,
/// each body-linked there (<see cref="FaceCrop.BodyLinked"/>: the amendment's gallery, gates, top-3 score and link rule), agree on the same
/// person at that level; else <see cref="FaceMethod"/>. Crops of different jobs were never linked to each other, so they never agree. The
/// method changes only what is shown; the confidence stays the best crop's.</item>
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

    /// <summary>How many body-linked large crops of one job must agree on one person for the middle tier's method.</summary>
    public const int AgreeingCrops = 2;

    /// <summary>The track's decision; <see cref="FaceDecision.Unknown"/> when no crop comes near an enrolled person.</summary>
    /// <param name="threshold">The camera's <see cref="Settings.SettingPaths.FaceMatchThreshold"/>.</param>
    public static FaceDecision Decide(IReadOnlyList<FaceCrop> crops, IReadOnlyList<GalleryFace> gallery, double threshold)
    {
        ArgumentNullException.ThrowIfNull(crops);
        ArgumentNullException.ThrowIfNull(gallery);
        // Small crops only link a track: they are never scored for a name, a suggestion or its certainty.
        var scored = new List<(FaceCrop Crop, IdentityScore Top)>();
        foreach (FaceCrop crop in crops.Where(crop => !crop.Small))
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
        if (ranked is not [var best, ..])
        {
            return FaceDecision.Unknown;
        }

        double least = best.Top.Score >= threshold ? threshold : threshold - SuggestMargin;
        if (best.Top.Score < least)
        {
            return FaceDecision.Unknown;
        }

        FaceOutcome outcome = best.Top.Score >= threshold ? FaceOutcome.Named : FaceOutcome.Suggested;
        string[] agreeing = Agreeing(ranked, best, least);
        return agreeing.Length >= AgreeingCrops
            ? new FaceDecision(outcome, best.Top.IdentityId, best.Top.Score, CropsAndBodyMethod, agreeing)
            : new FaceDecision(outcome, best.Top.IdentityId, best.Top.Score, FaceMethod, [best.Crop.Id]);
    }

    /// <summary>
    /// The crops that agree with the best one: body-linked in its own job (crops of two jobs were never linked to each other), the same
    /// best person, at or above <paramref name="least"/>; the best first. None when the best crop is not linked.
    /// </summary>
    private static string[] Agreeing((FaceCrop Crop, IdentityScore Top)[] ranked, (FaceCrop Crop, IdentityScore Top) best, double least) =>
        !best.Crop.BodyLinked || best.Crop.Job is not { } job
            ? []
            : [.. ranked
                .Where(each => each.Crop.BodyLinked && each.Crop.Job == job && each.Top.Score >= least
                    && string.Equals(each.Top.IdentityId, best.Top.IdentityId, StringComparison.Ordinal))
                .Select(each => each.Crop.Id)];
}
