using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Detection.Decoders;

namespace Bullseye.Tests.Unit.Ai;

public class YoloxDecoderTests
{
    // A 64 x 64 input: 8 x 8 cells at stride 8, 4 x 4 at 16 and 2 x 2 at 32, 84 rows.
    private static readonly ModelEntry Entry = new(
        "synthetic", "1", YoloxDecoder.FamilyName, null, null, 64, 64, ModelEntry.LetterboxResize, ModelEntry.Bgr, 1f, null, null,
        ["output"], [], "test", null, "test", ["onnx"]);

    [Fact]
    public void The_captured_output_gives_the_recorded_boxes()
    {
        DecoderFixture fixture = DecoderFixture.Load("yolox-s");

        fixture.AssertRecorded(fixture.Decode(new YoloxDecoder(), DecoderFixture.SpikeFloor));
    }

    [Fact]
    public void Scores_below_the_floor_are_dropped()
    {
        DecoderFixture fixture = DecoderFixture.Load("yolox-s");
        float top = fixture.Expected.Max(e => e.Score);

        IReadOnlyList<DecoderFixture.ExpectedBox> decoded = fixture.Decode(new YoloxDecoder(), top - 0.01f);

        DecoderFixture.ExpectedBox best = Assert.Single(decoded);
        Assert.Equal(top, best.Score, 4);
        Assert.Empty(fixture.Decode(new YoloxDecoder(), top + 0.01f));
    }

    [Fact]
    public void Two_overlapping_boxes_of_one_class_keep_the_higher()
    {
        // Cells (3, 3) and (4, 3) of stride 8, 32 px boxes 8 px apart: an IoU of 0.6.
        OutputTensor output = Cells((3, 3, 0, 0.6f), (4, 3, 0, 0.9f));

        var found = new List<RawDetection>();
        new YoloxDecoder().Decode([output], Entry, 0.1f, found);

        RawDetection kept = Assert.Single(found);
        Assert.Equal(0.9f, kept.Score, 4);
        Assert.Equal(20f, kept.X1, 3);
        Assert.Equal(12f, kept.Y1, 3);
    }

    [Fact]
    public void Two_overlapping_boxes_of_two_classes_keep_both()
    {
        OutputTensor output = Cells((3, 3, 0, 0.6f), (4, 3, 1, 0.9f));

        var found = new List<RawDetection>();
        new YoloxDecoder().Decode([output], Entry, 0.1f, found);

        Assert.Equal(2, found.Count);
    }

    [Fact]
    public void An_output_that_does_not_fit_the_input_grid_is_refused()
    {
        var output = new OutputTensor("output", DecoderFixture.Dims(1, 83, 7), new float[83 * 7]);

        Assert.Throws<ArgumentException>(() => new YoloxDecoder().Decode([output], Entry, 0.1f, []));
    }

    /// <summary>Stride-8 cells with objectness 1, a box of 32 x 32 px centred in the cell, and one class score.</summary>
    private static OutputTensor Cells(params (int X, int Y, int Class, float Score)[] cells)
    {
        const int width = 7;
        float[] values = new float[84 * width];
        foreach ((int x, int y, int c, float score) in cells)
        {
            int row = ((y * 8) + x) * width;
            values[row] = 0.5f;
            values[row + 1] = 0.5f;
            values[row + 2] = MathF.Log(4f);
            values[row + 3] = MathF.Log(4f);
            values[row + 4] = 1f;
            values[row + 5 + c] = score;
        }

        return new OutputTensor("output", DecoderFixture.Dims(1, 84, width), values);
    }
}
