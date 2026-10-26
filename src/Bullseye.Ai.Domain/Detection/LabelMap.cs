namespace Bullseye.Ai.Domain.Detection;

/// <summary>
/// A model's class indices mapped to our labels (D2): <c>person</c>; car, truck, bus, motorcycle and bicycle are
/// <c>vehicle</c> with the class as sub-label; cat, dog and bird are <c>animal</c>. The mapping is the entry's data; an
/// index the entry does not list, or lists with no label, is dropped.
/// </summary>
public sealed class LabelMap
{
    private readonly Dictionary<int, ClassMapping> _byIndex;

    /// <exception cref="ArgumentException">Two mappings name one index.</exception>
    public LabelMap(IReadOnlyList<ClassMapping> classes)
    {
        ArgumentNullException.ThrowIfNull(classes);
        _byIndex = [];
        foreach (ClassMapping mapping in classes)
        {
            if (!_byIndex.TryAdd(mapping.Index, mapping))
            {
                throw new ArgumentException($"The class index {mapping.Index} is mapped twice.", nameof(classes));
            }
        }
    }

    /// <summary>Our label and sub-label for a class index; false when the class is dropped.</summary>
    public bool TryMap(int classIndex, out string label, out string? subLabel)
    {
        if (_byIndex.TryGetValue(classIndex, out ClassMapping? mapping) && mapping.Label is { Length: > 0 } found)
        {
            label = found;
            subLabel = mapping.SubLabel;
            return true;
        }

        label = string.Empty;
        subLabel = null;
        return false;
    }

    /// <summary>Maps raw detections in input pixels to detections in fractions of the frame; dropped classes are left out.</summary>
    public void MapInto(IReadOnlyList<RawDetection> raw, Letterbox letterbox, List<Detection> into)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(letterbox);
        ArgumentNullException.ThrowIfNull(into);
        foreach (RawDetection detection in raw)
        {
            if (TryMap(detection.ClassIndex, out string label, out string? subLabel))
            {
                into.Add(new Detection(letterbox.ToFrame(detection.X1, detection.Y1, detection.X2, detection.Y2), detection.Score, label, subLabel));
            }
        }
    }
}
