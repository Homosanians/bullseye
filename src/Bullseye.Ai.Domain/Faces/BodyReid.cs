namespace Bullseye.Ai.Domain.Faces;

/// <summary>
/// The faces module's body re-ID (1h Task 5, amended and owner-approved on 2026-11-24): is the person in this crop the person of the
/// track? Each track keeps a bounded gallery of separate body vectors (<see cref="ReidGallery"/>), crops pass quality gates first
/// (<see cref="ReidGates"/>), and a crop is linked to a track only by score and margin (<see cref="ReidLink"/>). A track is never
/// averaged into one vector (owner rule). The values here are the amendment's starting points: named constants, not settings
///, to be calibrated per model on the owner's footage.
/// </summary>
public static class BodyReid
{
    /// <summary>The model library's task of the body re-ID model (<c>models.json</c>, the faces manifest's <c>models</c>).</summary>
    public const string Task = "reid";

    /// <summary>The catalogue name of OSNet x0.25 (torchreid's <c>osnet_x0_25</c>), the amendment's pick.</summary>
    public const string OsnetX025 = "osnet-x0-25";

    /// <summary>The model's input width, in pixels (torchreid's 256 x 128, height first).</summary>
    public const int InputWidth = 128;

    /// <summary>The model's input height, in pixels.</summary>
    public const int InputHeight = 256;

    /// <summary>The length of OSNet's body vector.</summary>
    public const int Dim = 512;

    /// <summary>The scale of each 0..255 value before the mean and std: torchreid's <c>ToTensor</c>.</summary>
    public const float Scale = 1 / 255f;

    /// <summary>torchreid's normalisation: ImageNet's mean per RGB channel.</summary>
    public static ReadOnlySpan<float> Mean => [0.485f, 0.456f, 0.406f];

    /// <summary>ImageNet's std per RGB channel.</summary>
    public static ReadOnlySpan<float> Std => [0.229f, 0.224f, 0.225f];

    /// <summary>
    /// T of OSNet x0.25: a crop links to a track only when its score is at or above it. Not calibrated for this model: 0.67 is the 1h
    /// spike's threshold for OpenVINO's OSNet-class person-reidentification-retail-0288 with a medoid anchor (same person p50 0.88,
    /// anyone 0.10, a look-alike 0.26), the nearest measured figure. To be calibrated on the owner's clips.
    /// </summary>
    public const double OsnetX025Threshold = 0.67;

    /// <summary>The least lead of the best track's score over the next live track's for a link.</summary>
    public const double LinkMargin = 0.1;

    private static readonly Dictionary<string, double> Thresholds = new(StringComparer.Ordinal)
    {
        [OsnetX025] = OsnetX025Threshold,
    };

    /// <summary>T of a re-ID model by its catalogue name; null for a model with none, which then links nothing.</summary>
    public static double? ThresholdOf(string model) => Thresholds.TryGetValue(model, out double threshold) ? threshold : null;

    /// <summary>The vector scaled to length 1. Throws when it is empty, zero or not finite.</summary>
    public static float[] Normalise(ReadOnlySpan<float> vector)
    {
        double squares = 0;
        foreach (float value in vector)
        {
            squares += (double)value * value;
        }

        if (vector.Length == 0 || !double.IsFinite(squares) || squares <= 0)
        {
            throw new ArgumentException("A body vector must be non-empty, finite and not zero.", nameof(vector));
        }

        double norm = Math.Sqrt(squares);
        var unit = new float[vector.Length];
        for (int i = 0; i < unit.Length; i++)
        {
            unit[i] = (float)(vector[i] / norm);
        }

        return unit;
    }

    /// <summary>The dot product of two unit vectors: their cosine similarity.</summary>
    public static double Cosine(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length != b.Length)
        {
            throw new ArgumentException("Two body vectors of different lengths are never compared.", nameof(b));
        }

        double dot = 0;
        for (int i = 0; i < a.Length; i++)
        {
            dot += (double)a[i] * b[i];
        }

        return dot;
    }
}

/// <summary>A body re-ID model on one device: a person crop in, one body vector out. One call at a time.</summary>
public interface IBodyEmbedder : IDisposable
{
    string Model { get; }

    string ModelVersion { get; }

    string Device { get; }

    /// <summary>The crop's body vector, as the model gives it (not normalised).</summary>
    /// <param name="bgr">The person crop, packed BGR, <paramref name="width"/> x <paramref name="height"/>.</param>
    float[] Embed(ReadOnlySpan<byte> bgr, int width, int height, CancellationToken cancellation);
}
