using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Detection.Decoders;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>The <c>yolo-e2e</c> family (YOLO26): the model's own head gives the final boxes, so the decoder keeps them as they are.</summary>
public class YoloE2eDecoderTests
{
    private static readonly ModelEntry Entry = new(
        "synthetic", "1", YoloE2eDecoder.FamilyName, null, null, 640, 640, ModelEntry.LetterboxResize, ModelEntry.Rgb, 1f / 255f, null, null,
        ["output0"], [], "test", null, "test", ["onnx"]);

    /// <summary>An output <c>[1, N, 6]</c>: one row per box, x1, y1, x2, y2, score, class.</summary>
    private static OutputTensor Boxes(params (float X1, float Y1, float X2, float Y2, float Score, float Class)[] rows)
    {
        float[] values = [.. rows.SelectMany(row => new[] { row.X1, row.Y1, row.X2, row.Y2, row.Score, row.Class })];
        return new OutputTensor("output0", DecoderFixture.Dims(1, rows.Length, 6), values);
    }

    [Fact]
    public void Each_row_is_a_box_in_input_pixels_with_its_score_and_class()
    {
        var found = new List<RawDetection>();
        new YoloE2eDecoder().Decode([Boxes((10, 20, 110, 220, 0.9f, 0), (300, 300, 340, 330, 0.5f, 2))], Entry, 0.3f, found);

        Assert.Equal([new RawDetection(10, 20, 110, 220, 0.9f, 0), new RawDetection(300, 300, 340, 330, 0.5f, 2)], found);
    }

    [Fact]
    public void Rows_below_the_floor_are_dropped_and_the_empty_slots_of_the_head_with_them()
    {
        // The head always gives its 300 rows; the slots past the last box score zero.
        var found = new List<RawDetection>();
        new YoloE2eDecoder().Decode([Boxes((10, 20, 110, 220, 0.9f, 0), (300, 300, 340, 330, 0.2f, 2), (0, 0, 0, 0, 0f, 0))], Entry, 0.3f, found);

        Assert.Equal(0, Assert.Single(found).ClassIndex);
    }

    [Fact]
    public void Overlapping_boxes_are_both_kept_because_the_model_already_chose_them()
    {
        // No NMS: two people side by side may overlap, and the model's one-to-one head kept both.
        var found = new List<RawDetection>();
        new YoloE2eDecoder().Decode([Boxes((100, 100, 132, 132, 0.9f, 0), (108, 100, 140, 132, 0.6f, 0))], Entry, 0.3f, found);

        Assert.Equal(2, found.Count);
    }

    [Fact]
    public void A_class_written_as_a_float_is_read_as_the_nearest_index()
    {
        var found = new List<RawDetection>();
        new YoloE2eDecoder().Decode([Boxes((10, 20, 110, 220, 0.9f, 15.0000019f))], Entry, 0.3f, found);

        Assert.Equal(15, Assert.Single(found).ClassIndex);
    }

    [Theory]
    [InlineData("yolo26n")]
    [InlineData("yolo26s")]
    public void A_shipped_yolo26_entry_is_this_family_and_its_output_decodes_as_640_letterboxed_boxes(string name)
    {
        // Both exports: images letterboxed into at most 640 x 640 (yolo26n's input is dynamic, sized per frame), output0 [1,300,6]
        // at every input size (deploy/licenses/models/<name>/MODEL.md).
        ModelEntry shipped = Assert.Single(LabelMapTests.BuiltIn(), e => e.Name == name);
        Assert.Equal(YoloE2eDecoder.FamilyName, shipped.Family);
        Assert.Equal(["output0"], shipped.OutputNames);
        Assert.Equal((640, 640, ModelEntry.LetterboxResize), (shipped.InputWidth, shipped.InputHeight, shipped.Resize));

        var found = new List<RawDetection>();
        float[] values = new float[300 * 6];
        float[] person = [10, 20, 110, 220, 0.9f, 0];
        person.CopyTo(values, 0);
        new YoloE2eDecoder().Decode([new OutputTensor("output0", DecoderFixture.Dims(1, 300, 6), values)], shipped, 0.3f, found);

        Assert.Equal(new RawDetection(10, 20, 110, 220, 0.9f, 0), Assert.Single(found));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(84)]
    public void An_output_that_is_not_six_values_a_row_is_refused(int width)
    {
        var output = new OutputTensor("output0", DecoderFixture.Dims(1, 2, width), new float[2 * width]);

        Assert.Throws<ArgumentException>(() => new YoloE2eDecoder().Decode([output], Entry, 0.3f, []));
    }
}
