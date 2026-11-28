namespace Bullseye.Control.Domain.Faces;

/// <summary>One track's face that would be enrolled from a group: the track, the face's vector with its model, and its quality.</summary>
public sealed record AgreeingCandidate(string Track, IReadOnlyList<float> Vector, string Model, string ModelVersion, double Quality);

/// <summary>The tracks to enrol, best first, and the tracks with a usable face left out because they did not agree.</summary>
public sealed record Agreement(IReadOnlyList<string> Tracks, IReadOnlyList<string> LeftOut);

/// <summary>
/// Which faces of a group of unknown faces may become one person's samples (a named group enrolled another person's
/// faces). A group is linked by single link, so two people can chain into one through a face alike to both; its faces are enrolled only
/// when they agree with each other. An anchor first: the face most like the person added to (their best sample), or the group's best face
/// when there is no one to compare with; then, best quality first, each face whose cosine to every face kept is at least
/// <paramref name="bar"/> in <see cref="Agree"/>, at most <c>most</c>. The rest stay unknown and are counted. Vectors of another model or
/// version never agree. Pure.
/// </summary>
public static class FaceAgreement
{
    /// <summary>The faces that agree, anchored on <paramref name="person"/>'s gallery when it has a comparable sample.</summary>
    public static Agreement Agree(IReadOnlyList<AgreeingCandidate> candidates, double bar, int most, IReadOnlyList<GalleryFace>? person = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        AgreeingCandidate[] ordered = [.. candidates.OrderByDescending(face => face.Quality).ThenBy(face => face.Track, StringComparer.Ordinal)];
        if (ordered.Length == 0 || most <= 0)
        {
            return new Agreement([], []);
        }

        AgreeingCandidate anchor = ordered[0];
        if (person is { Count: > 0 })
        {
            double best = double.NegativeInfinity;
            foreach (AgreeingCandidate face in ordered)
            {
                double score = FaceMatcher.Scores(new FaceCrop(face.Track, face.Vector, face.Model, face.ModelVersion, face.Quality), person)
                    .Select(each => each.Score).DefaultIfEmpty(double.NegativeInfinity).Max();
                if (score > best)
                {
                    (best, anchor) = (score, face);
                }
            }
        }

        var kept = new List<AgreeingCandidate> { anchor };
        var leftOut = new List<string>();
        foreach (AgreeingCandidate face in ordered.Where(face => !ReferenceEquals(face, anchor)))
        {
            if (!kept.All(other => Alike(face, other, bar)))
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

    private static bool Alike(AgreeingCandidate a, AgreeingCandidate b, double bar) =>
        string.Equals(a.Model, b.Model, StringComparison.Ordinal) && string.Equals(a.ModelVersion, b.ModelVersion, StringComparison.Ordinal)
        && a.Vector.Count == b.Vector.Count && FaceMatcher.Cosine(a.Vector, b.Vector) >= bar;
}
