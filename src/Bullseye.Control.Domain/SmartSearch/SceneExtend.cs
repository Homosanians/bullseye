namespace Bullseye.Control.Domain.SmartSearch;

/// <summary>
/// Whether a new scene's vector extends the camera's last scene instead of making a row of its own (1g D8, as amended): the two
/// vectors' cosine reaches the image model's <c>sceneExtend</c>, which the model catalogue holds per model (0.95 for SigLIP 2), never a
/// constant here. Only vectors of one model and version are ever compared; the caller picks the last scene by them. Pure.
/// </summary>
public static class SceneExtend
{
    /// <summary>The cosine of two vectors; null when they cannot be compared (lengths differ, empty, or one is all zero).</summary>
    public static double? Cosine(IReadOnlyList<float> a, IReadOnlyList<float> b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.Count == 0 || a.Count != b.Count)
        {
            return null;
        }

        double dot = 0, aa = 0, bb = 0;
        for (int i = 0; i < a.Count; i++)
        {
            dot += (double)a[i] * b[i];
            aa += (double)a[i] * a[i];
            bb += (double)b[i] * b[i];
        }

        return aa <= 0 || bb <= 0 ? null : dot / Math.Sqrt(aa * bb);
    }

    /// <summary>True when <paramref name="next"/> is the same still picture as <paramref name="previous"/>: their cosine is at least <paramref name="least"/>.</summary>
    public static bool Extends(IReadOnlyList<float> previous, IReadOnlyList<float> next, double least) =>
        Cosine(previous, next) is { } cosine && cosine >= least;
}
