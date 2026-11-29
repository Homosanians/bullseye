namespace Bullseye.Control.Domain.Faces;

/// <summary>
/// One track's face that would be enrolled from a group: the track, the face's vector with its model, its quality, and the match threshold
/// of its camera (null: the threshold given to <see cref="FaceAgreement.Agree"/>).
/// </summary>
public sealed record AgreeingCandidate(string Track, IReadOnlyList<float> Vector, string Model, string ModelVersion, double Quality, double? Threshold = null);

/// <summary>
/// The tracks to enrol, best first, and the tracks with a usable face left out because they did not agree. <paramref name="Incomparable"/>:
/// the person added to has samples, but none of a model any face can be compared with, so nothing is added.
/// </summary>
public sealed record Agreement(IReadOnlyList<string> Tracks, IReadOnlyList<string> LeftOut, bool Incomparable = false);

/// <summary>
/// Which faces of a group of unknown faces may become one person's samples (a named group enrolled another person's
/// faces; PR 532 reviews). A group is linked by single link, so two people can chain into one through a face alike to both.
/// <list type="bullet">
/// <item>Naming a new person: the group's best face is the anchor.</item>
/// <item>Adding to someone with samples: a face is eligible when it scores at least the match threshold to one of their samples (the
/// matcher's own rule: its camera's threshold), the most alike the anchor. A face under it is never added, however it is chained.
/// Samples of no comparable model: nothing is added (<see cref="Agreement.Incomparable"/>).</item>
/// <item>Then, best quality first, each face whose cosine to every face kept is at least <paramref name="bar"/> (complete link within the
/// group), at most <c>most</c>.</item>
/// </list>
/// Ties count, as in the matcher. A face between two people, alike enough to both, can still be kept: a person's eye is the guard
/// there (the next faces PR shows each face with a checkbox). The rest stay unknown. Vectors of another model or version never agree. Pure.
/// </summary>
public static class FaceAgreement
{
    /// <summary>
    /// The faces that agree; added to <paramref name="person"/> when given, each face eligible at its camera's threshold, or
    /// <paramref name="threshold"/>.
    /// </summary>
    public static Agreement Agree(IReadOnlyList<AgreeingCandidate> candidates, double bar, int most, IReadOnlyList<GalleryFace>? person = null,
        double threshold = 0)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        AgreeingCandidate[] ordered = [.. candidates.OrderByDescending(face => face.Quality).ThenBy(face => face.Track, StringComparer.Ordinal)];
        if (ordered.Length == 0 || most <= 0)
        {
            return new Agreement([], [.. ordered.Select(face => face.Track)]);
        }

        AgreeingCandidate[] eligible = ordered;
        AgreeingCandidate anchor = ordered[0];
        if (person is { Count: > 0 })
        {
            Dictionary<string, double> toPerson = ordered.ToDictionary(face => face.Track, face => ScoreTo(face, person), StringComparer.Ordinal);
            if (!toPerson.Values.Any(double.IsFinite))
            {
                return new Agreement([], [.. ordered.Select(face => face.Track)], Incomparable: true);
            }

            eligible = [.. ordered.Where(face => toPerson[face.Track] >= (face.Threshold ?? threshold))];
            if (eligible.Length == 0)
            {
                return new Agreement([], [.. ordered.Select(face => face.Track)]);
            }

            anchor = eligible.MaxBy(face => toPerson[face.Track])!;
        }

        var kept = new List<AgreeingCandidate> { anchor };
        var leftOut = new List<string>();
        foreach (AgreeingCandidate face in ordered.Where(face => !ReferenceEquals(face, anchor)))
        {
            // Faces that agreed but fell past the cap are not left out; a face not eligible, or not agreeing, is.
            if (!eligible.Contains(face) || !kept.All(other => Alike(face, other) >= bar))
            {
                leftOut.Add(face.Track);
            }
            else if (kept.Count < most)
            {
                kept.Add(face);
            }
        }

        return new Agreement([.. kept.Select(face => face.Track)], leftOut);
    }

    private static double ScoreTo(AgreeingCandidate face, IReadOnlyList<GalleryFace> person) =>
        FaceMatcher.Scores(new FaceCrop(face.Track, face.Vector, face.Model, face.ModelVersion, face.Quality), person)
            .Select(each => each.Score).DefaultIfEmpty(double.NegativeInfinity).Max();

    private static double Alike(AgreeingCandidate a, AgreeingCandidate b) =>
        string.Equals(a.Model, b.Model, StringComparison.Ordinal) && string.Equals(a.ModelVersion, b.ModelVersion, StringComparison.Ordinal)
        && a.Vector.Count == b.Vector.Count ? FaceMatcher.Cosine(a.Vector, b.Vector) : double.NegativeInfinity;
}
