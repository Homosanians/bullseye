namespace Bullseye.Ai.Domain.Faces;

/// <summary>
/// One person track's body reference (1h Task 5, amendment 2026-11-24): up to <see cref="Capacity"/> separate L2-normalised vectors,
/// never averaged into one (owner rule: an average loses the brief moments). A vector joins only when its best cosine to the gallery is
/// below <see cref="AdmitBelow"/>, so near-copies of one pose do not crowd out the others. The first <see cref="Anchors"/> admitted are
/// anchors and are never evicted, so a track that drifts keeps its start. When the gallery is full, the non-anchor most like another
/// vector of the gallery (its highest cosine to any other) makes room; of equals, the oldest. A frame scores as the mean of its best
/// <see cref="TopK"/> cosines, or its best one while the gallery holds <see cref="TopK"/> or fewer. Pure; not thread-safe.
/// </summary>
public sealed class ReidGallery
{
    /// <summary>The most vectors a track keeps.</summary>
    public const int Capacity = 16;

    /// <summary>How many of the first admitted vectors are anchors.</summary>
    public const int Anchors = 2;

    /// <summary>A vector whose best cosine to the gallery is at or above this is a near-copy and is not admitted.</summary>
    public const double AdmitBelow = 0.92;

    /// <summary>How many of the best cosines a frame's score averages, once the gallery holds more than this.</summary>
    public const int TopK = 3;

    // In admission order: the anchors are always the first AnchorCount, since they are never removed.
    private readonly List<float[]> _vectors = [];

    /// <summary>How many vectors the gallery holds.</summary>
    public int Count => _vectors.Count;

    /// <summary>How many of them are anchors.</summary>
    public int AnchorCount => Math.Min(_vectors.Count, Anchors);

    /// <summary>The kept vectors, unit length, in admission order (the anchors first). Each is kept apart; none is a mean.</summary>
    public IReadOnlyList<float[]> Vectors => _vectors;

    /// <summary>
    /// The frame's score against this track: the mean of its best <see cref="TopK"/> cosines, or its best cosine while the gallery
    /// holds <see cref="TopK"/> or fewer vectors; null for an empty gallery.
    /// </summary>
    public double? Score(ReadOnlySpan<float> vector)
    {
        float[] unit = BodyReid.Normalise(vector);
        if (_vectors.Count == 0)
        {
            return null;
        }

        var cosines = new double[_vectors.Count];
        for (int i = 0; i < cosines.Length; i++)
        {
            cosines[i] = BodyReid.Cosine(unit, _vectors[i]);
        }

        if (cosines.Length <= TopK)
        {
            return cosines.Max();
        }

        Array.Sort(cosines);
        return cosines.AsSpan(cosines.Length - TopK).ToArray().Average();
    }

    /// <summary>
    /// Offers a crop's vector that passed the gates and is linked to this track. Returns whether it was admitted: the first always is,
    /// a later one only when its best cosine to the gallery is below <see cref="AdmitBelow"/>.
    /// </summary>
    public bool Admit(ReadOnlySpan<float> vector)
    {
        float[] unit = BodyReid.Normalise(vector);
        double best = double.NegativeInfinity;
        foreach (float[] kept in _vectors)
        {
            best = Math.Max(best, BodyReid.Cosine(unit, kept));
        }

        if (best >= AdmitBelow)
        {
            return false;
        }

        if (_vectors.Count == Capacity)
        {
            _vectors.RemoveAt(MostRedundant(unit));
        }

        _vectors.Add(unit);
        return true;
    }

    /// <summary>The index of the non-anchor with the highest cosine to any other vector, the newcomer included; of equals, the oldest.</summary>
    private int MostRedundant(float[] newcomer)
    {
        int worst = -1;
        double worstSimilarity = double.NegativeInfinity;
        for (int i = Anchors; i < _vectors.Count; i++)
        {
            double similarity = BodyReid.Cosine(_vectors[i], newcomer);
            for (int j = 0; j < _vectors.Count; j++)
            {
                if (j != i)
                {
                    similarity = Math.Max(similarity, BodyReid.Cosine(_vectors[i], _vectors[j]));
                }
            }

            if (similarity > worstSimilarity)
            {
                worst = i;
                worstSimilarity = similarity;
            }
        }

        return worst;
    }
}
