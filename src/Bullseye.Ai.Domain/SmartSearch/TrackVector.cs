using System.Text.Json;
using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Domain.SmartSearch;

/// <summary>
/// A smart search job's answer (1g D3), pure: each of the job's best <c>k</c> crops (the largest) is one <c>appearance</c> answer with its
/// own unit vector, never averaged (an average hides what shows on one crop only), its own moment and its own
/// attributes at or above the floor, its confidence the crop's quality; the control host takes each value's best over the crops (Task 6).
/// A scene (a finding with no crop) answers one <c>scene</c> vector and no attributes. The wire shape is written in <c>ai_host.proto</c>
/// (<c>Enrichment.vector</c>).
/// </summary>
public static class TrackVector
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>The vector at unit length. Throws when it has no length or a value that is not finite.</summary>
    public static float[] Unit(ReadOnlySpan<float> vector)
    {
        double sum = 0;
        foreach (float value in vector)
        {
            if (!float.IsFinite(value))
            {
                throw new ArgumentException("The vector has a value that is not finite.", nameof(vector));
            }

            sum += (double)value * value;
        }

        if (sum <= 0)
        {
            throw new ArgumentException("The vector has no length.", nameof(vector));
        }

        double length = Math.Sqrt(sum);
        float[] unit = new float[vector.Length];
        for (int i = 0; i < unit.Length; i++)
        {
            unit[i] = (float)(vector[i] / length);
        }

        return unit;
    }

    /// <summary>The dot product; the cosine of two unit vectors.</summary>
    public static double Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length != b.Length)
        {
            throw new ArgumentException("The vectors differ in length.", nameof(b));
        }

        double sum = 0;
        for (int i = 0; i < a.Length; i++)
        {
            sum += (double)a[i] * b[i];
        }

        return sum;
    }

    /// <summary>One crop's finding: its vector, and its attributes (attribute, value, probability) as its value.</summary>
    public static Tier2Finding Finding(float[] vector, IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> attributes, PixelRect crop)
    {
        ArgumentNullException.ThrowIfNull(vector);
        ArgumentNullException.ThrowIfNull(attributes);
        return new Tier2Finding(SmartSearchModule.ImageKind, JsonSerializer.Serialize(new CropValue(attributes), Json), 1.0, crop) { Vector = vector };
    }

    /// <summary>The job's answer from its findings (see the class).</summary>
    /// <param name="found">The job's findings, in the order found; only <c>image</c> findings with a vector count.</param>
    /// <param name="inputSize">The image tower's square input side, which a crop's quality is measured against.</param>
    /// <param name="k">How many crops keep a vector: the largest ones, the earlier on a tie.</param>
    public static IReadOnlyList<Tier2Conclusion> Conclude(IReadOnlyList<Tier2Finding> found, int inputSize, int k = SmartSearchModule.BestCrops)
    {
        ArgumentNullException.ThrowIfNull(found);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(inputSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(k);
        int[] crops = [.. Enumerable.Range(0, found.Count).Where(i => found[i].Kind == SmartSearchModule.ImageKind && found[i].Vector is { Length: > 0 })];
        if (crops.Length == 0)
        {
            return [];
        }

        // A scene has no crop: its one picture is the whole frame.
        if (crops.All(i => found[i].Crop.Width <= 0 || found[i].Crop.Height <= 0))
        {
            return [Scene(crops[0], found[crops[0]])];
        }

        int[] kept = [.. crops.Where(i => found[i].Crop.Width > 0 && found[i].Crop.Height > 0)
            .OrderByDescending(i => (long)found[i].Crop.Width * found[i].Crop.Height)
            .ThenBy(i => i)
            .Take(k)
            .Order()];
        return [.. kept.Select(i => Appearance(i, found[i], inputSize))];
    }

    /// <summary>
    /// A crop's quality, its conclusion's confidence: its size against the image tower's input (<paramref name="inputSize"/>), 1 at or
    /// above it; a smaller crop holds fewer of the model's pixels.
    /// </summary>
    public static double Quality(PixelRect crop, int inputSize) =>
        crop.Width <= 0 || crop.Height <= 0 || inputSize <= 0 ? 0 : Math.Min(1.0, Math.Sqrt((double)crop.Width * crop.Height) / inputSize);

    /// <summary>A kept crop: its own vector and its own attributes, the values under the floor left out.</summary>
    private static Tier2Conclusion Appearance(int index, Tier2Finding finding, int inputSize)
    {
        var attributes = new SortedDictionary<string, IReadOnlyDictionary<string, double>>(StringComparer.Ordinal);
        foreach ((string attribute, Dictionary<string, double> values) in Attributes(finding.ValueJson))
        {
            var kept = new SortedDictionary<string, double>(StringComparer.Ordinal);
            foreach ((string value, double probability) in values)
            {
                if (double.IsFinite(probability) && probability >= SmartSearchModule.AttributeFloor)
                {
                    kept[value] = Math.Min(1.0, probability);
                }
            }

            if (kept.Count > 0)
            {
                attributes[attribute] = kept;
            }
        }

        return new Tier2Conclusion(index, JsonSerializer.Serialize(new CropValue(attributes), Json), Quality(finding.Crop, inputSize))
        {
            Kind = SmartSearchModule.AppearanceKind,
            Vector = finding.Vector,
        };
    }

    private static Tier2Conclusion Scene(int index, Tier2Finding finding) =>
        new(index, "{}", 1.0) { Kind = SmartSearchModule.SceneKind, Vector = finding.Vector };

    private static Dictionary<string, Dictionary<string, double>> Attributes(string valueJson)
    {
        try
        {
            return JsonSerializer.Deserialize<CropValue>(valueJson, Json)?.Attributes is { } read
                ? read.ToDictionary(pair => pair.Key, pair => pair.Value.ToDictionary(), StringComparer.Ordinal)
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>A crop finding's value: its label's attributes.</summary>
    private sealed record CropValue(IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>>? Attributes);

}
