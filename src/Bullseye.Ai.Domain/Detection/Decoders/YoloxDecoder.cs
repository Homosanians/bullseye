namespace Bullseye.Ai.Domain.Detection.Decoders;

/// <summary>
/// The <c>yolox</c> family: one output <c>[1, N, 5 + classes]</c> of raw cells (Task 1: YOLOX's published ONNX export does
/// not decode, so the grid is always applied here). Each row is x, y, w, h relative to its cell, objectness, then one
/// score per class. Cells run stride 8, then 16, then 32, row by row. Score = objectness × the best class score; then
/// class-wise NMS at IoU 0.45.
/// </summary>
public sealed class YoloxDecoder : IOutputDecoder
{
    public const string FamilyName = "yolox";

    private static readonly int[] Strides = [8, 16, 32];

    public string Family => FamilyName;

    public void Decode(IReadOnlyList<OutputTensor> outputs, ModelEntry entry, float floor, List<RawDetection> into)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(into);
        OutputTensor output = Shapes.Single(outputs, FamilyName);
        Shapes.Require(output, 3, FamilyName);
        int cells = output.Dimension(1);
        int width = output.Dimension(2);
        int classes = width - 5;
        if (classes < 1 || cells != CellCount(entry.InputWidth, entry.InputHeight))
        {
            throw new ArgumentException($"The yolox output [1, {cells}, {width}] does not fit a {entry.InputWidth} x {entry.InputHeight} input with strides 8, 16 and 32.", nameof(outputs));
        }

        ReadOnlySpan<float> values = output.Values.Span;
        var found = new List<RawDetection>();
        int cell = 0;
        foreach (int stride in Strides)
        {
            int across = entry.InputWidth / stride;
            int down = entry.InputHeight / stride;
            for (int gy = 0; gy < down; gy++)
            {
                for (int gx = 0; gx < across; gx++, cell++)
                {
                    ReadOnlySpan<float> row = values.Slice(cell * width, width);
                    float objectness = row[4];
                    if (objectness < floor)
                    {
                        continue;
                    }

                    int best = 0;
                    float bestScore = row[5];
                    for (int c = 1; c < classes; c++)
                    {
                        if (row[5 + c] > bestScore)
                        {
                            bestScore = row[5 + c];
                            best = c;
                        }
                    }

                    float score = objectness * bestScore;
                    if (score < floor)
                    {
                        continue;
                    }

                    float cx = (row[0] + gx) * stride;
                    float cy = (row[1] + gy) * stride;
                    float w = MathF.Exp(row[2]) * stride;
                    float h = MathF.Exp(row[3]) * stride;
                    found.Add(new RawDetection(cx - (w / 2f), cy - (h / 2f), cx + (w / 2f), cy + (h / 2f), score, best));
                }
            }
        }

        Nms.Apply(found);
        into.AddRange(found);
    }

    private static int CellCount(int width, int height) => Strides.Sum(stride => width / stride * (height / stride));
}
