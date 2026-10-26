using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Detection.Decoders;

namespace Bullseye.Tests.Unit.Ai;

public class DetrDecoderTests
{
    private static readonly ModelEntry Entry = new(
        "synthetic", "1", DetrDecoder.FamilyName, null, null, 384, 384, ModelEntry.StretchResize, ModelEntry.Rgb, 1f / 255f, null, null,
        ["dets", "labels"], [], "test", null, "test", ["onnx"]);

    [Fact]
    public void The_captured_output_gives_the_recorded_boxes()
    {
        DecoderFixture fixture = DecoderFixture.Load("rfdetr-n");

        fixture.AssertRecorded(fixture.Decode(new DetrDecoder(), DecoderFixture.SpikeFloor));
    }

    [Fact]
    public void Scores_below_the_floor_are_dropped()
    {
        DecoderFixture fixture = DecoderFixture.Load("rfdetr-n");

        IReadOnlyList<DecoderFixture.ExpectedBox> low = fixture.Decode(new DetrDecoder(), 0.05f);
        IReadOnlyList<DecoderFixture.ExpectedBox> high = fixture.Decode(new DetrDecoder(), 0.95f);

        Assert.True(low.Count > fixture.Expected.Count);
        Assert.All(low, box => Assert.True(box.Score >= 0.05f));
        Assert.Empty(high);
    }

    [Fact]
    public void The_score_is_the_sigmoid_of_the_best_logit()
    {
        (OutputTensor boxes, OutputTensor logits) = Queries(1, (_, c) => c == 2 ? 0f : -10f);

        var found = new List<RawDetection>();
        new DetrDecoder().Decode([boxes, logits], Entry, 0.1f, found);

        RawDetection only = Assert.Single(found);
        Assert.Equal(2, only.ClassIndex);
        Assert.Equal(0.5f, only.Score, 5);
        Assert.Equal(96f, only.X1, 3);
        Assert.Equal(288f, only.X2, 3);
    }

    [Fact]
    public void No_nms_is_applied_and_the_top_hundred_are_kept()
    {
        // 150 queries on one box and one class, scores rising with the query: NMS would keep one.
        (OutputTensor boxes, OutputTensor logits) = Queries(150, (q, c) => c == 0 ? q / 10f : -10f);

        var found = new List<RawDetection>();
        new DetrDecoder().Decode([boxes, logits], Entry, 0.1f, found);

        Assert.Equal(DetrDecoder.TopK, found.Count);
        float lowestKept = 1f / (1f + MathF.Exp(-(50 / 10f)));
        Assert.All(found, d => Assert.True(d.Score >= lowestKept - 1e-6f));
    }

    /// <summary>Every query on one box (centre, half the input), with the logits <paramref name="logit"/> gives per query and class.</summary>
    private static (OutputTensor Boxes, OutputTensor Logits) Queries(int count, Func<int, int, float> logit)
    {
        const int classes = 4;
        float[] boxes = new float[count * 4];
        float[] logits = new float[count * classes];
        for (int q = 0; q < count; q++)
        {
            boxes[q * 4] = 0.5f;
            boxes[(q * 4) + 1] = 0.5f;
            boxes[(q * 4) + 2] = 0.5f;
            boxes[(q * 4) + 3] = 0.5f;
            for (int c = 0; c < classes; c++)
            {
                logits[(q * classes) + c] = logit(q, c);
            }
        }

        return (new OutputTensor("dets", DecoderFixture.Dims(1, count, 4), boxes), new OutputTensor("labels", DecoderFixture.Dims(1, count, classes), logits));
    }
}
