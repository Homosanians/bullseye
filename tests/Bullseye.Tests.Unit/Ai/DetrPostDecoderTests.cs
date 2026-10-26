using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Detection.Decoders;

namespace Bullseye.Tests.Unit.Ai;

public class DetrPostDecoderTests
{
    [Theory]
    [InlineData("rtdetr-r18")]
    [InlineData("dfine-n")]
    public void The_captured_output_gives_the_recorded_boxes(string model)
    {
        DecoderFixture fixture = DecoderFixture.Load(model);

        fixture.AssertRecorded(fixture.Decode(new DetrPostDecoder(), DecoderFixture.SpikeFloor));
    }

    [Theory]
    [InlineData("rtdetr-r18")]
    [InlineData("dfine-n")]
    public void Scores_below_the_floor_are_dropped(string model)
    {
        DecoderFixture fixture = DecoderFixture.Load(model);

        IReadOnlyList<DecoderFixture.ExpectedBox> decoded = fixture.Decode(new DetrPostDecoder(), 0.5f);

        Assert.Equal(fixture.Expected.Count(e => e.Score >= 0.5f), decoded.Count);
        Assert.All(decoded, box => Assert.True(box.Score >= 0.5f));
    }

    [Fact]
    public void A_non_square_model_is_fed_its_size_as_width_then_height_and_its_boxes_map_back()
    {
        // A 640 x 384 export: the size input must say (640, 384), so the boxes come back in those input pixels.
        ModelEntry entry = DecoderFixture.Load("dfine-n").Entry with { InputWidth = 640, InputHeight = 384, SizeInput = "orig_target_sizes" };

        Assert.Equal([640L, 384L], Bullseye.Ai.Inference.OnnxDetector.SizeInputValues(entry));

        var found = new List<RawDetection>();
        new DetrPostDecoder().Decode(
            [new OutputTensor("labels", DecoderFixture.Dims(1, 1), Person), new OutputTensor("boxes", DecoderFixture.Dims(1, 1, 4), NonSquareBox), new OutputTensor("scores", DecoderFixture.Dims(1, 1), High)],
            entry, 0.1f, found);
        Box box = Letterbox.For(640, 360, entry.InputWidth, entry.InputHeight, entry.Resize).ToFrame(found[0].X1, found[0].Y1, found[0].X2, found[0].Y2);

        Assert.Equal(0.1f, box.X1, 4);
        Assert.Equal(0.1f, box.Y1, 4);
        Assert.Equal(0.5f, box.X2, 4);
        Assert.Equal(0.5f, box.Y2, 4);
    }

    private static readonly float[] Person = [0f];
    private static readonly float[] NonSquareBox = [64f, 38.4f, 320f, 192f];
    private static readonly float[] High = [0.9f];

    [Fact]
    public void No_nms_is_applied()
    {
        // Two queries of one class on one box: both stay.
        float[] labels = [3f, 3f];
        float[] boxes = [10f, 10f, 50f, 50f, 10f, 10f, 50f, 50f];
        float[] scores = [0.9f, 0.8f];
        ModelEntry entry = DecoderFixture.Load("dfine-n").Entry;

        var found = new List<RawDetection>();
        new DetrPostDecoder().Decode(
            [new OutputTensor("labels", DecoderFixture.Dims(1, 2), labels), new OutputTensor("boxes", DecoderFixture.Dims(1, 2, 4), boxes), new OutputTensor("scores", DecoderFixture.Dims(1, 2), scores)],
            entry, 0.1f, found);

        Assert.Equal(2, found.Count);
        Assert.All(found, d => Assert.Equal(3, d.ClassIndex));
    }
}
