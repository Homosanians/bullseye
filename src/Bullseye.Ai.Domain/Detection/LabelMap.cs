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

    /// <summary>
    /// Maps raw detections in input pixels to detections in fractions of the frame. Dropped classes are left out, and so are
    /// boxes with no area once clamped to the frame (a box wholly in the letterbox's padding). Two classes that map to one
    /// label (a car and a truck, both <c>vehicle</c>) overlapping by the NMS IoU are one object: the lower is left out, so one
    /// vehicle never becomes two tracks. Two boxes of one class are left as the family's decoder left them (DETR has no NMS
    /// on purpose).
    /// </summary>
    public void MapInto(IReadOnlyList<RawDetection> raw, Letterbox letterbox, List<Detection> into)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(letterbox);
        ArgumentNullException.ThrowIfNull(into);
        var mapped = new List<(Detection Detection, int ClassIndex)>(raw.Count);
        foreach (RawDetection detection in raw)
        {
            if (!TryMap(detection.ClassIndex, out string label, out string? subLabel))
            {
                continue;
            }

            Box box = letterbox.ToFrame(detection.X1, detection.Y1, detection.X2, detection.Y2);
            if (box.Width > 0f && box.Height > 0f)
            {
                mapped.Add((new Detection(box, detection.Score, label, subLabel), detection.ClassIndex));
            }
        }

        var kept = new List<(Detection Detection, int ClassIndex)>(mapped.Count);
        foreach ((Detection detection, int classIndex) candidate in mapped.Select((pair, order) => (pair, order)).OrderByDescending(x => x.pair.Detection.Score).ThenBy(x => x.order).Select(x => x.pair))
        {
            bool merged = kept.Exists(k => k.ClassIndex != candidate.classIndex && k.Detection.Label == candidate.detection.Label
                && Box.IoU(k.Detection.Box, candidate.detection.Box) >= Decoders.Nms.DefaultIoU);
            if (!merged)
            {
                kept.Add(candidate);
            }
        }

        // Back in the decoder's order, so a caller sees the detections as the family produced them.
        into.AddRange(mapped.Where(kept.Contains).Select(pair => pair.Detection));
    }
}
