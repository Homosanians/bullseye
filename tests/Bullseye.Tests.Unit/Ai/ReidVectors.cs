namespace Bullseye.Tests.Unit.Ai;

/// <summary>Synthetic body vectors for the re-ID tests: unit vectors built from weights on named axes, so each cosine is known.</summary>
internal static class ReidVectors
{
    public const int Dim = 512;

    /// <summary>A vector with the given weight on each axis, L2-normalised.</summary>
    public static float[] Vec(params (int Axis, double Weight)[] parts)
    {
        var vector = new float[Dim];
        foreach ((int axis, double weight) in parts)
        {
            vector[axis] += (float)weight;
        }

        double norm = Math.Sqrt(vector.Sum(value => (double)value * value));
        return [.. vector.Select(value => (float)(value / norm))];
    }

    /// <summary>
    /// A vector whose cosine to the unit axis <paramref name="axis"/> is exactly <paramref name="cosine"/>, the rest on its own
    /// <paramref name="own"/> axis (orthogonal to every other vector built on another own axis).
    /// </summary>
    public static float[] At(int axis, double cosine, int own) => Vec((axis, cosine), (own, Math.Sqrt(1 - (cosine * cosine))));

    public static double Cosine(float[] a, float[] b) => a.Zip(b, (x, y) => (double)x * y).Sum();
}
