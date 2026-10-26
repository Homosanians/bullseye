namespace Bullseye.Ai.Domain.Detection.Decoders;

/// <summary>
/// The <c>detr</c> family: raw DETR outputs, as RF-DETR exports them (Task 1). Outputs, in this order: boxes
/// <c>[1, Q, 4]</c> as normalised cx, cy, w, h, then class logits <c>[1, Q, C]</c>. The sigmoid is applied here (the
/// export does not); the score is the sigmoid of the best logit. The top 100 queries by score are kept, with no NMS.
/// RF-DETR's class indices are COCO's 91 ids (person is 1); the entry's class map says so.
/// </summary>
public sealed class DetrDecoder : IOutputDecoder
{
    public const string FamilyName = "detr";

    /// <summary>How many queries are kept, best first.</summary>
    public const int TopK = 100;

    public string Family => FamilyName;

    public void Decode(IReadOnlyList<OutputTensor> outputs, ModelEntry entry, float floor, List<RawDetection> into)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(into);
        Shapes.Require(outputs, 2, FamilyName);
        OutputTensor boxes = outputs[0];
        OutputTensor logits = outputs[1];
        Shapes.Require(boxes, 3, FamilyName);
        Shapes.Require(logits, 3, FamilyName);
        int queries = boxes.Dimension(1);
        int classes = logits.Dimension(2);
        if (boxes.Dimension(2) != 4 || logits.Dimension(1) != queries)
        {
            throw new ArgumentException($"The detr outputs [1, {queries}, {boxes.Dimension(2)}] and [1, {logits.Dimension(1)}, {classes}] do not pair.", nameof(outputs));
        }

        ReadOnlySpan<float> box = boxes.Values.Span;
        ReadOnlySpan<float> logit = logits.Values.Span;
        var found = new List<RawDetection>();
        for (int q = 0; q < queries; q++)
        {
            ReadOnlySpan<float> row = logit.Slice(q * classes, classes);
            int best = 0;
            for (int c = 1; c < classes; c++)
            {
                if (row[c] > row[best])
                {
                    best = c;
                }
            }

            float score = 1f / (1f + MathF.Exp(-row[best]));
            if (score < floor)
            {
                continue;
            }

            float cx = box[q * 4] * entry.InputWidth;
            float cy = box[(q * 4) + 1] * entry.InputHeight;
            float w = box[(q * 4) + 2] * entry.InputWidth;
            float h = box[(q * 4) + 3] * entry.InputHeight;
            found.Add(new RawDetection(cx - (w / 2f), cy - (h / 2f), cx + (w / 2f), cy + (h / 2f), score, best));
        }

        into.AddRange(found.Select((detection, index) => (detection, index))
            .OrderByDescending(pair => pair.detection.Score)
            .ThenBy(pair => pair.index)
            .Take(TopK)
            .Select(pair => pair.detection));
    }
}
