namespace Bullseye.Ai.Domain.Detection.Decoders;

/// <summary>
/// The <c>yolo</c> family (v8 and 11 style): one output <c>[1, 4 + classes, N]</c> (Ultralytics' export) or its transpose
/// <c>[1, N, 4 + classes]</c>. Which one is told by the shape: the anchors (thousands) outnumber the rows (4 + classes).
/// Rows are cx, cy, w, h in input pixels, then one score per class, with no objectness. The best class score is the
/// score; then class-wise NMS at IoU 0.45.
/// </summary>
public sealed class YoloDecoder : IOutputDecoder
{
    public const string FamilyName = "yolo";

    public string Family => FamilyName;

    public void Decode(IReadOnlyList<OutputTensor> outputs, ModelEntry entry, float floor, List<RawDetection> into)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        ArgumentNullException.ThrowIfNull(into);
        OutputTensor output = Shapes.Single(outputs, FamilyName);
        Shapes.Require(output, 3, FamilyName);
        int a = output.Dimension(1);
        int b = output.Dimension(2);
        bool transposed = a > b;
        int rows = transposed ? b : a;
        int anchors = transposed ? a : b;
        int classes = rows - 4;
        if (classes < 1)
        {
            throw new ArgumentException($"The yolo output [1, {a}, {b}] has no class rows.", nameof(outputs));
        }

        ReadOnlySpan<float> values = output.Values.Span;
        var found = new List<RawDetection>();
        for (int i = 0; i < anchors; i++)
        {
            int best = 0;
            float bestScore = float.NegativeInfinity;
            for (int c = 0; c < classes; c++)
            {
                float score = At(values, transposed, rows, anchors, i, 4 + c);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = c;
                }
            }

            if (bestScore < floor)
            {
                continue;
            }

            float cx = At(values, transposed, rows, anchors, i, 0);
            float cy = At(values, transposed, rows, anchors, i, 1);
            float w = At(values, transposed, rows, anchors, i, 2);
            float h = At(values, transposed, rows, anchors, i, 3);
            found.Add(new RawDetection(cx - (w / 2f), cy - (h / 2f), cx + (w / 2f), cy + (h / 2f), bestScore, best));
        }

        Nms.Apply(found);
        into.AddRange(found);
    }

    private static float At(ReadOnlySpan<float> values, bool transposed, int rows, int anchors, int anchor, int row) =>
        transposed ? values[(anchor * rows) + row] : values[(row * anchors) + anchor];
}
