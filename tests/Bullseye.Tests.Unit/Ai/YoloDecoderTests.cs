using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Detection.Decoders;

namespace Bullseye.Tests.Unit.Ai;

public class YoloDecoderTests
{
    private static readonly ModelEntry Entry = new(
        "synthetic", "1", YoloDecoder.FamilyName, null, null, 640, 640, ModelEntry.LetterboxResize, ModelEntry.Rgb, 1f / 255f, null, null,
        ["output0"], [], "test", null, "test", ["onnx"]);

    [Fact]
    public void The_captured_output_gives_the_recorded_boxes()
    {
        DecoderFixture fixture = DecoderFixture.Load("yolo11n");

        fixture.AssertRecorded(fixture.Decode(new YoloDecoder(), DecoderFixture.SpikeFloor));
    }

    [Fact]
    public void Scores_below_the_floor_are_dropped()
    {
        DecoderFixture fixture = DecoderFixture.Load("yolo11n");

        IReadOnlyList<DecoderFixture.ExpectedBox> decoded = fixture.Decode(new YoloDecoder(), 0.7f);

        DecoderFixture.ExpectedBox person = Assert.Single(decoded);
        Assert.Equal(0, person.Class);
        Assert.True(person.Score >= 0.7f);
    }

    [Fact]
    public void Two_overlapping_boxes_of_one_class_keep_the_higher()
    {
        // Two anchors of class 0, 8 px apart on 32 px boxes: an IoU of 0.6.
        OutputTensor output = Rows(classes: 2, (100, 100, 32, 32, 0, 0.6f), (108, 100, 32, 32, 0, 0.9f));

        var found = new List<RawDetection>();
        new YoloDecoder().Decode([output], Entry, 0.1f, found);

        RawDetection kept = Assert.Single(found);
        Assert.Equal(0.9f, kept.Score);
        Assert.Equal(92f, kept.X1);
    }

    [Fact]
    public void Two_overlapping_boxes_of_two_classes_keep_both()
    {
        OutputTensor output = Rows(classes: 2, (100, 100, 32, 32, 0, 0.6f), (108, 100, 32, 32, 1, 0.9f));

        var found = new List<RawDetection>();
        new YoloDecoder().Decode([output], Entry, 0.1f, found);

        Assert.Equal(2, found.Count);
        Assert.Equal([1, 0], found.Select(d => d.ClassIndex));
    }

    [Fact]
    public void The_transposed_layout_gives_the_same_boxes()
    {
        OutputTensor rows = Rows(classes: 2, (100, 100, 32, 32, 0, 0.6f), (300, 300, 20, 40, 1, 0.9f));
        int features = rows.Dimension(1);
        int anchors = rows.Dimension(2);
        float[] transposed = new float[rows.Values.Length];
        for (int f = 0; f < features; f++)
        {
            for (int a = 0; a < anchors; a++)
            {
                transposed[(a * features) + f] = rows.Values.Span[(f * anchors) + a];
            }
        }

        var straight = new List<RawDetection>();
        var turned = new List<RawDetection>();
        new YoloDecoder().Decode([rows], Entry, 0.1f, straight);
        new YoloDecoder().Decode([new OutputTensor("output0", DecoderFixture.Dims(1, anchors, features), transposed)], Entry, 0.1f, turned);

        Assert.Equal(straight, turned);
    }

    /// <summary>A <c>[1, 4 + classes, N]</c> output with the given anchors, padded with empty anchors so the anchors outnumber the rows.</summary>
    private static OutputTensor Rows(int classes, params (float Cx, float Cy, float W, float H, int Class, float Score)[] anchors)
    {
        int features = 4 + classes;
        int count = 64;
        float[] values = new float[features * count];
        for (int i = 0; i < anchors.Length; i++)
        {
            (float cx, float cy, float w, float h, int c, float score) = anchors[i];
            values[(0 * count) + i] = cx;
            values[(1 * count) + i] = cy;
            values[(2 * count) + i] = w;
            values[(3 * count) + i] = h;
            values[((4 + c) * count) + i] = score;
        }

        return new OutputTensor("output0", DecoderFixture.Dims(1, features, count), values);
    }
}
