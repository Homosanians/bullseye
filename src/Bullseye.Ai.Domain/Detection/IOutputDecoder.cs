namespace Bullseye.Ai.Domain.Detection;

/// <summary>
/// Turns one family's raw output tensors into detections in model-input coordinates (pixels of the model's input).
/// The outputs come in the order of the entry's <see cref="ModelEntry.OutputNames"/>, which each family documents.
/// </summary>
public interface IOutputDecoder
{
    string Family { get; }

    /// <param name="outputs">The model's outputs, in the order of the entry's output names. Integer outputs arrive as floats.</param>
    /// <param name="entry">The registry entry: input size, class count.</param>
    /// <param name="floor">Detections scoring below it are dropped.</param>
    /// <param name="into">Where the detections are added; the caller clears it.</param>
    /// <exception cref="ArgumentException">The outputs do not have the family's shape.</exception>
    void Decode(IReadOnlyList<OutputTensor> outputs, ModelEntry entry, float floor, List<RawDetection> into);
}

/// <summary>One output tensor of a model: its name, its shape and its values, row-major.</summary>
public readonly record struct OutputTensor(string Name, ReadOnlyMemory<int> Shape, ReadOnlyMemory<float> Values)
{
    /// <summary>The size of dimension <paramref name="index"/>.</summary>
    public int Dimension(int index) => Shape.Span[index];

    public int Rank => Shape.Length;
}

/// <summary>A box in pixels of the model's input, its score and the model's own class index.</summary>
public readonly record struct RawDetection(float X1, float Y1, float X2, float Y2, float Score, int ClassIndex)
{
    /// <summary>The area of the overlap over the area of the union; 0 for boxes that do not overlap.</summary>
    public static float IoU(RawDetection a, RawDetection b)
    {
        float width = Math.Min(a.X2, b.X2) - Math.Max(a.X1, b.X1);
        float height = Math.Min(a.Y2, b.Y2) - Math.Max(a.Y1, b.Y1);
        if (width <= 0f || height <= 0f)
        {
            return 0f;
        }

        float overlap = width * height;
        float union = ((a.X2 - a.X1) * (a.Y2 - a.Y1)) + ((b.X2 - b.X1) * (b.Y2 - b.Y1)) - overlap;
        return union <= 0f ? 0f : overlap / union;
    }
}
