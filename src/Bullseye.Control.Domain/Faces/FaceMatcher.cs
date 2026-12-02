namespace Bullseye.Control.Domain.Faces;

/// <summary>
/// One face crop of a track as the matcher sees it (1h D3 to D5): its unit vector with the embedder's name and version, and its quality.
/// </summary>
public sealed record FaceCrop(string Id, IReadOnlyList<float> Vector, string Model, string ModelVersion, double Quality)
{
    /// <summary>The face is below <see cref="Settings.SettingPaths.FaceMinSize"/>: kept for the middle tier only, it never names a person alone.</summary>
    public bool Small { get; init; }

    /// <summary>
    /// Its body re-ID score against the body gallery of the frames of its job (the 2026-11-24 amendment's top-3 score); null when body
    /// re-ID did not check it (the middle tier off, the person's box failed a gate, or no other frame to compare with).
    /// </summary>
    public double? Body { get; init; }

    /// <summary>Body re-ID linked the crop's person to the track (score at or above the re-ID model's T): it may agree in the middle tier.</summary>
    public bool BodyLinked { get; init; }

    /// <summary>
    /// The job the crop came from: body re-ID linked it only against that job's frames, so crops agree only within one job. Null: it
    /// agrees with none.
    /// </summary>
    public string? Job { get; init; }
}

/// <summary>One gallery vector of an enrolled person: a sample of <c>faces_samples</c>, with the model and version that made it.</summary>
public sealed record GalleryFace(string IdentityId, string Model, string ModelVersion, IReadOnlyList<float> Vector)
{
    /// <summary>The sample's id, so a name can say which sample it matched; null where none is known.</summary>
    public string? SampleId { get; init; }
}

/// <summary>An enrolled person's score for one crop: the cosine to their best gallery member.</summary>
public sealed record IdentityScore(string IdentityId, double Score);

/// <summary>
/// Matching only against enrolled people (1h D4): a crop's cosine to each person's gallery vectors, each person scored by their best member,
/// never by a mean of the members (owner rule: averaging loses brief moments). Vectors of another model or version are never compared.
/// Brute force: the galleries are small (at most 20 samples a person). Pure.
/// </summary>
public static class FaceMatcher
{
    /// <summary>Every enrolled person with a comparable gallery member, best first; a tie by identity id.</summary>
    public static IReadOnlyList<IdentityScore> Scores(FaceCrop crop, IReadOnlyList<GalleryFace> gallery)
    {
        ArgumentNullException.ThrowIfNull(crop);
        ArgumentNullException.ThrowIfNull(gallery);
        var best = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (GalleryFace member in gallery)
        {
            if (!string.Equals(member.Model, crop.Model, StringComparison.Ordinal)
                || !string.Equals(member.ModelVersion, crop.ModelVersion, StringComparison.Ordinal)
                || member.Vector.Count != crop.Vector.Count)
            {
                continue;
            }

            double score = Cosine(crop.Vector, member.Vector);
            if (double.IsFinite(score) && (!best.TryGetValue(member.IdentityId, out double held) || score > held))
            {
                best[member.IdentityId] = score;
            }
        }

        return [.. best
            .Select(each => new IdentityScore(each.Key, each.Value))
            .OrderByDescending(each => each.Score)
            .ThenBy(each => each.IdentityId, StringComparer.Ordinal)];
    }

    /// <summary>
    /// The person's gallery member most alike to any of <paramref name="crops"/> (a named sighting shows the sample it
    /// matched): the one a name on those crops rests on. Null when none of their members can be compared with them.
    /// </summary>
    public static GalleryFace? BestMember(IEnumerable<FaceCrop> crops, IReadOnlyList<GalleryFace> gallery, string identityId)
    {
        ArgumentNullException.ThrowIfNull(crops);
        ArgumentNullException.ThrowIfNull(gallery);
        GalleryFace? best = null;
        double held = double.NegativeInfinity;
        foreach (FaceCrop crop in crops)
        {
            foreach (GalleryFace member in gallery)
            {
                if (!string.Equals(member.IdentityId, identityId, StringComparison.Ordinal)
                    || !string.Equals(member.Model, crop.Model, StringComparison.Ordinal)
                    || !string.Equals(member.ModelVersion, crop.ModelVersion, StringComparison.Ordinal)
                    || member.Vector.Count != crop.Vector.Count)
                {
                    continue;
                }

                double score = Cosine(crop.Vector, member.Vector);
                if (double.IsFinite(score) && score > held)
                {
                    (best, held) = (member, score);
                }
            }
        }

        return best;
    }

    /// <summary>The dot product of two unit vectors of one length: their cosine.</summary>
    public static double Cosine(IReadOnlyList<float> a, IReadOnlyList<float> b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.Count != b.Count)
        {
            throw new ArgumentException("Two face vectors of different lengths are never compared.", nameof(b));
        }

        double dot = 0;
        for (int i = 0; i < a.Count; i++)
        {
            dot += (double)a[i] * b[i];
        }

        return dot;
    }
}
