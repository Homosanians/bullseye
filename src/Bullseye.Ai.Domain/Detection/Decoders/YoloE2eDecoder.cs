namespace Bullseye.Ai.Domain.Detection.Decoders;

/// <summary>
/// The <c>yolo-e2e</c> family (YOLO26, end to end): one output <c>[1, N, 6]</c> whose rows are the final boxes, x1, y1, x2, y2 in
/// input pixels, then the score and the class index (written as a float). The model's one-to-one head has already chosen them,
/// so there is no NMS here: two boxes that overlap are two objects. N is the head's fixed count (300); the slots past the last
/// box score zero and fall under the floor.
/// </summary>
public sealed class YoloE2eDecoder : IOutputDecoder
{
    public const string FamilyName = "yolo-e2e";

    private const int RowWidth = 6;

    public string Family => FamilyName;

    public void Decode(IReadOnlyList<OutputTensor> outputs, ModelEntry entry, float floor, List<RawDetection> into)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        ArgumentNullException.ThrowIfNull(into);
        OutputTensor output = Shapes.Single(outputs, FamilyName);
        Shapes.Require(output, 3, FamilyName);
        int rows = output.Dimension(1);
        int width = output.Dimension(2);
        if (width != RowWidth)
        {
            throw new ArgumentException($"The yolo-e2e output [1, {rows}, {width}] is not {RowWidth} values a box.", nameof(outputs));
        }

        ReadOnlySpan<float> values = output.Values.Span;
        for (int i = 0; i < rows; i++)
        {
            ReadOnlySpan<float> row = values.Slice(i * RowWidth, RowWidth);
            if (row[4] < floor)
            {
                continue;
            }

            into.Add(new RawDetection(row[0], row[1], row[2], row[3], row[4], (int)MathF.Round(row[5])));
        }
    }
}
