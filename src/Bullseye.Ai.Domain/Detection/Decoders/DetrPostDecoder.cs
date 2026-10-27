namespace Bullseye.Ai.Domain.Detection.Decoders;

/// <summary>
/// The <c>detr-post</c> family: exports that include the post-processor, as RT-DETR's and D-FINE's deploy exports do
/// (Task 1). Outputs, in this order: <c>labels</c> <c>[1, Q]</c> (int64 in the model, floats here), <c>boxes</c>
/// <c>[1, Q, 4]</c> as x1, y1, x2, y2 in pixels of the size input, and <c>scores</c> <c>[1, Q]</c>, already probabilities.
/// The runner feeds the size input (<c>orig_target_sizes</c>) with the model's own input size, so the boxes come back in
/// input pixels and are mapped back through the letterbox like every other family's. No NMS.
/// </summary>
public sealed class DetrPostDecoder : IOutputDecoder
{
    public const string FamilyName = "detr-post";

    public string Family => FamilyName;

    public void Decode(IReadOnlyList<OutputTensor> outputs, ModelEntry entry, float floor, List<RawDetection> into)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        ArgumentNullException.ThrowIfNull(into);
        Shapes.Require(outputs, 3, FamilyName);
        OutputTensor labels = outputs[0];
        OutputTensor boxes = outputs[1];
        OutputTensor scores = outputs[2];
        Shapes.Require(labels, 2, FamilyName);
        Shapes.Require(boxes, 3, FamilyName);
        Shapes.Require(scores, 2, FamilyName);
        int queries = scores.Dimension(1);
        if (labels.Dimension(1) != queries || boxes.Dimension(1) != queries || boxes.Dimension(2) != 4)
        {
            throw new ArgumentException($"The detr-post outputs labels [1, {labels.Dimension(1)}], boxes [1, {boxes.Dimension(1)}, {boxes.Dimension(2)}] and scores [1, {queries}] do not pair.", nameof(outputs));
        }

        ReadOnlySpan<float> label = labels.Values.Span;
        ReadOnlySpan<float> box = boxes.Values.Span;
        ReadOnlySpan<float> score = scores.Values.Span;
        for (int q = 0; q < queries; q++)
        {
            if (score[q] < floor)
            {
                continue;
            }

            into.Add(new RawDetection(box[q * 4], box[(q * 4) + 1], box[(q * 4) + 2], box[(q * 4) + 3], score[q], (int)label[q]));
        }
    }
}
