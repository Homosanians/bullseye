namespace Bullseye.Control.Domain.Faces;

/// <summary>One track's face that would be enrolled from a group: the track, the face's vector with its model, and its quality.</summary>
public sealed record AgreeingCandidate(string Track, IReadOnlyList<float> Vector, string Model, string ModelVersion, double Quality);

/// <summary>The tracks to enrol, best first, and the tracks with a usable face left out because they did not agree.</summary>
public sealed record Agreement(IReadOnlyList<string> Tracks, IReadOnlyList<string> LeftOut);

/// <summary>
/// Which faces of a group of unknown faces may become one person's samples (a named group enrolled another person's
/// faces). A group is linked by single link, so two people can chain into one through a face alike to both; its faces are enrolled only
/// when they agree.
/// <list type="bullet">
/// <item>Added to someone with a comparable sample: only faces whose best score to that person is at least <paramref name="bar"/> may be
/// kept, the one most like them the anchor. None is: nothing is kept (PR 532 review: a face just over the match threshold never lets
/// another person's faces through).</item>
/// <item>Else the group's best face is the anchor.</item>
/// <item>Then, best quality first, each face whose cosine to every face kept is at least <paramref name="bar"/>, at most <c>most</c>.</item>
/// <item>Last, a kept face more like a face left out than like the person (or, naming, the anchor) is left out too, until none is: a face
/// between two people goes with the one it is nearer, never into the other's gallery.</item>
/// </list>
/// The rest stay unknown. Vectors of another model or version never agree. Pure.
/// </summary>
public static class FaceAgreement
{
    /// <summary>The faces that agree, checked against <paramref name="person"/>'s gallery when it has a comparable sample.</summary>
    public static Agreement Agree(IReadOnlyList<AgreeingCandidate> candidates, double bar, int most, IReadOnlyList<GalleryFace>? person = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        AgreeingCandidate[] ordered = [.. candidates.OrderByDescending(face => face.Quality).ThenBy(face => face.Track, StringComparer.Ordinal)];
        if (ordered.Length == 0 || most <= 0)
        {
            return new Agreement([], [.. ordered.Select(face => face.Track)]);
        }

        // A person is compared with only when some face can be: a gallery of another model alone says nothing.
        Dictionary<AgreeingCandidate, double>? toPerson = null;
        if (person is { Count: > 0 })
        {
            Dictionary<AgreeingCandidate, double> scores = ordered.ToDictionary(face => face, face => ScoreTo(face, person));
            if (scores.Values.Any(double.IsFinite))
            {
                toPerson = scores;
            }
        }

        AgreeingCandidate[] eligible = toPerson is null ? ordered : [.. ordered.Where(face => toPerson[face] >= bar)];
        if (eligible.Length == 0)
        {
            return new Agreement([], [.. ordered.Select(face => face.Track)]);
        }

        AgreeingCandidate anchor = toPerson is null ? eligible[0] : eligible.MaxBy(face => toPerson[face])!;
        var kept = new List<AgreeingCandidate> { anchor };
        foreach (AgreeingCandidate face in eligible.Where(face => !ReferenceEquals(face, anchor)))
        {
            if (kept.Count < most && kept.All(other => Alike(face, other) >= bar))
            {
                kept.Add(face);
            }
        }

        // Faces that agreed but fell past the cap are not left out; every other face is, and a kept face nearer to one of them goes too.
        var past = new HashSet<AgreeingCandidate>(eligible.Where(face => !kept.Contains(face) && kept.All(other => Alike(face, other) >= bar)));
        var left = new List<AgreeingCandidate>(ordered.Where(face => !kept.Contains(face) && !past.Contains(face)));
        bool moved = true;
        while (moved)
        {
            moved = false;
            foreach (AgreeingCandidate face in kept.ToList())
            {
                if (toPerson is null && ReferenceEquals(face, anchor))
                {
                    continue;
                }

                double own = toPerson is null ? Alike(face, anchor) : toPerson[face];
                if (left.Any(other => Alike(face, other) > own))
                {
                    kept.Remove(face);
                    left.Add(face);
                    moved = true;
                }
            }
        }

        return new Agreement([.. kept.Select(face => face.Track)], [.. left.Select(face => face.Track)]);
    }

    private static double ScoreTo(AgreeingCandidate face, IReadOnlyList<GalleryFace> person) =>
        FaceMatcher.Scores(new FaceCrop(face.Track, face.Vector, face.Model, face.ModelVersion, face.Quality), person)
            .Select(each => each.Score).DefaultIfEmpty(double.NegativeInfinity).Max();

    private static double Alike(AgreeingCandidate a, AgreeingCandidate b) =>
        string.Equals(a.Model, b.Model, StringComparison.Ordinal) && string.Equals(a.ModelVersion, b.ModelVersion, StringComparison.Ordinal)
        && a.Vector.Count == b.Vector.Count ? FaceMatcher.Cosine(a.Vector, b.Vector) : double.NegativeInfinity;
}
