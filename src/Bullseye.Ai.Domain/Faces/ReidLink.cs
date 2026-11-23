namespace Bullseye.Ai.Domain.Faces;

/// <summary>A live person track and its body gallery.</summary>
public sealed record ReidTrack(string Id, ReidGallery Gallery);

/// <summary>
/// A link decision: the linked track or null, the best track's score (null when no track had a gallery to score against) and its lead
/// over the next live track (null when no other track was scored).
/// </summary>
public sealed record ReidLinkResult(string? Track, double? Score, double? Margin);

/// <summary>
/// The link rule of body re-ID (1h Task 5, amendment 2026-11-24): a crop that passed the gates is linked to the live track that scores it
/// best (<see cref="ReidGallery.Score"/>) only when that score is at or above T and leads the next live track's by at least
/// <see cref="BodyReid.LinkMargin"/>. A track with an empty gallery is passed over. With one scored track there is no one to confuse it
/// with, so the margin holds. Deciding never changes a gallery: the caller admits the crop to the linked track's gallery only, so one
/// person's crops never enter another's. Pure.
/// </summary>
public static class ReidLink
{
    /// <param name="vector">The crop's body vector.</param>
    /// <param name="live">The live person tracks it may belong to.</param>
    /// <param name="threshold">T of the model that made the vectors (<see cref="BodyReid.ThresholdOf"/>).</param>
    public static ReidLinkResult Decide(ReadOnlySpan<float> vector, IReadOnlyList<ReidTrack> live, double threshold)
    {
        ArgumentNullException.ThrowIfNull(live);
        var scores = new List<(string Track, double Score)>(live.Count);
        foreach (ReidTrack track in live)
        {
            if (track.Gallery.Score(vector) is { } score)
            {
                scores.Add((track.Id, score));
            }
        }

        return Decide(scores, threshold);
    }

    /// <summary>The rule on the scores of the live tracks that had a gallery to score against.</summary>
    public static ReidLinkResult Decide(IReadOnlyList<(string Track, double Score)> scores, double threshold)
    {
        ArgumentNullException.ThrowIfNull(scores);
        string? bestTrack = null;
        double? best = null, second = null;
        foreach ((string track, double score) in scores)
        {
            if (best is null || score > best)
            {
                second = best;
                best = score;
                bestTrack = track;
            }
            else if (second is null || score > second)
            {
                second = score;
            }
        }

        // NaN scores never link: every comparison with NaN is false.
        double? margin = best - second;
        bool linked = best >= threshold && (margin is null || margin >= BodyReid.LinkMargin);
        return new ReidLinkResult(linked ? bestTrack : null, best, margin);
    }
}
