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
    /// <summary>How many usable crops have the named person as their top match at or above the threshold; 0 for no name.</summary>
    public int Support { get; init; }

    public static FaceDecision Unknown { get; } = new(FaceOutcome.Unknown, null, 0, null, []);
}

/// <summary>
/// The face decision of one track (1h D5 as amended on 2026-11-24, owner approved), from its face crops scored apart against the enrolled
/// galleries (<see cref="FaceMatcher"/>). No vector of the track is ever averaged (owner rule): each crop keeps its own vector and score,
/// and the track names someone by a vote of its crops, its confidence its best agreeing crop's. A <see cref="FaceCrop.Small"/> crop (below <see cref="Settings.SettingPaths.FaceMinSize"/>,
/// the owner's guard against false matches) only links a track: it never names, suggests or adds certainty, alone or in agreement. A crop
/// under the recognition floor (<see cref="FaceClarity.LeastQuality"/>) is not scored at all.
/// <list type="number">
/// <item><b>Name:</b> the leader of the track's quality-weighted vote (<c>Vote</c>), when its sum clears <see cref="VoteBar"/> and
/// <see cref="NamingCrops"/> usable crops have it as their top person at or above <see cref="Settings.SettingPaths.FaceMatchThreshold"/>
/// (one, when the track has one usable crop). The name rests on the best of those crops.</item>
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

    /// <summary>How many body-linked large crops of one job must agree on one person for the middle tier's method.</summary>
    public const int AgreeingCrops = 2;

    /// <summary>
    /// The least quality-weighted sum of a track's vote that names its leader: the track as a whole on the person's side of the match
    /// threshold. Zero, so a track's single usable crop names exactly as before (at or above the threshold) and no new number waits for
    /// calibration; the guard against one lucky crop is <see cref="NamingCrops"/> and the crops that count against it.
    /// </summary>
    public const double VoteBar = 0;

    /// <summary>How many usable crops must have the named person as their top match at or above the threshold (one on a single-crop track).</summary>
    public const int NamingCrops = 2;

    /// <summary>The track's decision; <see cref="FaceDecision.Unknown"/> when no crop comes near an enrolled person.</summary>
    /// <param name="threshold">The camera's <see cref="Settings.SettingPaths.FaceMatchThreshold"/>.</param>
    public static FaceDecision Decide(IReadOnlyList<FaceCrop> crops, IReadOnlyList<GalleryFace> gallery, double threshold)
    {
        ArgumentNullException.ThrowIfNull(crops);
        ArgumentNullException.ThrowIfNull(gallery);
        // Small crops only link a track, and unclear ones (under the recognition floor) not even that: neither is ever scored for a name,
        // a suggestion or its certainty. The rest are the track's usable crops, each with every enrolled person's score.
        var usable = new List<(FaceCrop Crop, IReadOnlyList<IdentityScore> Scores)>();
        foreach (FaceCrop crop in crops.Where(crop => !crop.Small && FaceClarity.IsClear(crop.Quality)))
        {
            if (FaceMatcher.Scores(crop, gallery) is { Count: > 0 } scores)
            {
                usable.Add((crop, scores));
            }
        }

        // Best first; a tie to the crop given first.
        (FaceCrop Crop, IdentityScore Top)[] ranked = [.. usable.Select((each, index) => (Each: (each.Crop, Top: each.Scores[0]), Index: index))
            .OrderByDescending(each => each.Each.Top.Score)
            .ThenBy(each => each.Index)
            .Select(each => each.Each)];
        if (ranked is not [var best, ..])
        {
            return FaceDecision.Unknown;
        }

        if (Vote(usable, threshold) is { } named)
        {
            (FaceCrop Crop, IdentityScore Top) lead = ranked.First(each => each.Top.IdentityId == named);
            return Decision(FaceOutcome.Named, ranked, lead, threshold) with
            {
                Support = ranked.Count(each => each.Top.IdentityId == named && each.Top.Score >= threshold),
            };
        }

        // No name: the best crop may still suggest its person, never alerting. One lucky crop the track outvoted lands here too.
        return best.Top.Score >= threshold - SuggestMargin
            ? Decision(FaceOutcome.Suggested, ranked, best, threshold - SuggestMargin)
            : FaceDecision.Unknown;
    }

    /// <summary>
    /// Whether a track's decision is settled, so its second look may be skipped (it costs up to about a second of one core per
    /// track): a name resting on at least <see cref="NamingCrops"/> agreeing crops whose lead (<see cref="FaceDecision.Crops"/>'
    /// first) is fit to be a sample, at least <see cref="FaceEnrolment.LeastSizePx"/> high and of <see cref="FaceEnrolment.LeastQuality"/>.
    /// A name on one crop, or on a small or soft best face, and a track named by no one, still get it: the near moment may do better.
    /// </summary>
    /// <param name="leadSizePx">The lead crop's height in the main stream's pixels.</param>
    /// <param name="leadQuality">The lead crop's quality.</param>
    public static bool Settled(FaceDecision decision, int leadSizePx, double leadQuality)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return decision.Outcome == FaceOutcome.Named && decision.Support >= NamingCrops
            && leadSizePx >= FaceEnrolment.LeastSizePx && leadQuality >= FaceEnrolment.LeastQuality;
    }

    /// <summary>
    /// The person the track's usable crops name, or null. Each crop adds, for every enrolled person it is comparable
    /// with, (its score - <paramref name="threshold"/>) x its quality: so a crop that does not look like a person counts against them,
    /// a sharp one more than a soft one. The person with the highest sum is named when the sum is at least <see cref="VoteBar"/> and above
    /// every other person's (a tie names no one), and at least <see cref="NamingCrops"/> crops have them as their top person at or above the
    /// threshold; a track with a single usable crop needs that one alone. No vector is averaged: each crop is scored apart.
    /// </summary>
    private static string? Vote(List<(FaceCrop Crop, IReadOnlyList<IdentityScore> Scores)> usable, double threshold)
    {
        var sums = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach ((FaceCrop crop, IReadOnlyList<IdentityScore> scores) in usable)
        {
            foreach (IdentityScore score in scores)
            {
                sums[score.IdentityId] = sums.GetValueOrDefault(score.IdentityId) + ((score.Score - threshold) * crop.Quality);
            }
        }

        KeyValuePair<string, double>[] order = [.. sums.OrderByDescending(each => each.Value).ThenBy(each => each.Key, StringComparer.Ordinal)];
        if (order is not [var leader, ..] || leader.Value < VoteBar || (order.Length > 1 && order[1].Value >= leader.Value))
        {
            return null;
        }

        int agreeing = usable.Count(each => each.Scores[0].IdentityId == leader.Key && each.Scores[0].Score >= threshold);
        return agreeing >= Math.Min(NamingCrops, usable.Count) ? leader.Key : null;
    }

    /// <summary>
    /// The decision resting on <paramref name="lead"/>: its person and score, with <see cref="CropsAndBodyMethod"/> when enough body-linked
    /// crops of its job agree at <paramref name="least"/>, else <see cref="FaceMethod"/> on the lead alone.
    /// </summary>
    private static FaceDecision Decision(FaceOutcome outcome, (FaceCrop Crop, IdentityScore Top)[] ranked, (FaceCrop Crop, IdentityScore Top) lead, double least)
    {
        string[] agreeing = Agreeing(ranked, lead, least);
        return agreeing.Length >= AgreeingCrops
            ? new FaceDecision(outcome, lead.Top.IdentityId, lead.Top.Score, CropsAndBodyMethod, agreeing)
            : new FaceDecision(outcome, lead.Top.IdentityId, lead.Top.Score, FaceMethod, [lead.Crop.Id]);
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
