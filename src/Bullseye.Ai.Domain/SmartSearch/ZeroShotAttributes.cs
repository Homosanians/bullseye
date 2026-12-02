using System.Text.Json;

namespace Bullseye.Ai.Domain.SmartSearch;

/// <summary>One zero-shot attribute: the label it is asked of, and one prompt vector per value (unit length, of the image tower's own text tower).</summary>
public sealed record ZeroShotPrompts(string Name, string Label, IReadOnlyList<(string Value, float[] Vector)> Values);

/// <summary>
/// Attributes zero-shot from a crop's vector (no person model gives a clothing colour, so the colours come from here):
/// each value's prompt vector against the crop's, times <see cref="Scale"/>, then a softmax over the attribute's values, the model comparison's rule
/// (<c>attributes_bench.py</c>). The prompt vectors come with the image tower's file (<c>bullseye.prompts</c>), made by its own text
/// tower, so the text tower is never loaded for a job. Pure.
/// </summary>
public sealed class ZeroShotAttributes : IAttributeSource
{
    /// <summary>The metadata key of an image tower's prompts.</summary>
    public const string MetadataKey = "bullseye.prompts";

    private readonly IReadOnlyList<ZeroShotPrompts> _attributes;

    public ZeroShotAttributes(IReadOnlyList<ZeroShotPrompts> attributes, double scale)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);
        int dim = attributes.SelectMany(each => each.Values).Select(value => value.Vector.Length).DefaultIfEmpty(0).First();
        if (attributes.Any(each => each.Values.Count == 0 || each.Values.Any(value => value.Vector.Length != dim)))
        {
            throw new ArgumentException("Every attribute needs values, and every prompt vector the same length.", nameof(attributes));
        }

        _attributes = attributes;
        Scale = scale;
        Dimensions = dim;
    }

    /// <summary>What a cosine is multiplied by before the softmax (the comparison's 100, CLIP's logit scale).</summary>
    public double Scale { get; }

    /// <summary>The prompt vectors' length; 0 when there are none.</summary>
    public int Dimensions { get; }

    public IReadOnlyList<ZeroShotPrompts> Attributes => _attributes;

    /// <summary>
    /// Reads an image tower's <c>bullseye.prompts</c>: <c>{ "scale": 100, "attributes": { "upper_color": { "label": "person", "values":
    /// { "red": [ ... ] } } } }</c>. Throws <see cref="JsonException"/> or <see cref="ArgumentException"/> when it is not that.
    /// </summary>
    public static ZeroShotAttributes Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        double scale = root.GetProperty("scale").GetDouble();
        var attributes = new List<ZeroShotPrompts>();
        foreach (JsonProperty attribute in root.GetProperty("attributes").EnumerateObject())
        {
            var values = new List<(string, float[])>();
            foreach (JsonProperty value in attribute.Value.GetProperty("values").EnumerateObject())
            {
                values.Add((value.Name, [.. value.Value.EnumerateArray().Select(number => number.GetSingle())]));
            }

            attributes.Add(new ZeroShotPrompts(attribute.Name, attribute.Value.GetProperty("label").GetString() ?? string.Empty, values));
        }

        return new ZeroShotAttributes(attributes, scale);
    }

    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> Probabilities(ReadOnlySpan<float> vector, string label)
    {
        ArgumentNullException.ThrowIfNull(label);
        var answer = new Dictionary<string, IReadOnlyDictionary<string, double>>(StringComparer.Ordinal);
        if (label.Length == 0)
        {
            return answer;
        }

        foreach (ZeroShotPrompts attribute in _attributes)
        {
            if (attribute.Label != label)
            {
                continue;
            }

            if (vector.Length != Dimensions)
            {
                throw new ArgumentException($"The vector has {vector.Length} values; the prompts have {Dimensions}.", nameof(vector));
            }

            double[] scores = new double[attribute.Values.Count];
            for (int i = 0; i < scores.Length; i++)
            {
                scores[i] = Scale * TrackVector.Dot(vector, attribute.Values[i].Vector);
            }

            double top = scores.Max();
            double sum = 0;
            for (int i = 0; i < scores.Length; i++)
            {
                scores[i] = Math.Exp(scores[i] - top);
                sum += scores[i];
            }

            var values = new Dictionary<string, double>(StringComparer.Ordinal);
            for (int i = 0; i < scores.Length; i++)
            {
                values[attribute.Values[i].Value] = scores[i] / sum;
            }

            answer[attribute.Name] = values;
        }

        return answer;
    }
}
