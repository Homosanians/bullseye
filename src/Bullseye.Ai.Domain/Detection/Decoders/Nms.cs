namespace Bullseye.Ai.Domain.Detection.Decoders;

/// <summary>Class-wise non-maximum suppression: of two boxes of one class that overlap by at least the IoU, the higher score stays.</summary>
public static class Nms
{
    /// <summary>The IoU of Task 1's conventions for the YOLO and YOLOX families.</summary>
    public const float DefaultIoU = 0.45f;

    /// <summary>Suppresses in place; the boxes that stay are left in descending score order (ties in their first order).</summary>
    public static void Apply(List<RawDetection> boxes, float iou = DefaultIoU)
    {
        ArgumentNullException.ThrowIfNull(boxes);
        if (boxes.Count < 2)
        {
            return;
        }

        RawDetection[] sorted = [.. boxes.Select((box, index) => (box, index)).OrderByDescending(pair => pair.box.Score).ThenBy(pair => pair.index).Select(pair => pair.box)];
        boxes.Clear();
        foreach (RawDetection candidate in sorted)
        {
            bool suppressed = false;
            foreach (RawDetection kept in boxes)
            {
                if (kept.ClassIndex == candidate.ClassIndex && RawDetection.IoU(kept, candidate) >= iou)
                {
                    suppressed = true;
                    break;
                }
            }

            if (!suppressed)
            {
                boxes.Add(candidate);
            }
        }
    }
}
