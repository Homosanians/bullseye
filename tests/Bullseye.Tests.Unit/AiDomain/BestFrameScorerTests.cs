using Bullseye.Ai.Domain.BestFrame;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Frames;

namespace Bullseye.Tests.Unit.AiDomain;

public sealed class BestFrameScorerTests
{
    private static readonly Box Middle = new(0.3f, 0.3f, 0.6f, 0.9f);

    [Fact]
    public void A_sharper_frame_of_the_same_box_scores_higher()
    {
        float soft = BestFrameScorer.Score(0.8f, Middle, 50f, 100f);
        float crisp = BestFrameScorer.Score(0.8f, Middle, 150f, 100f);

        Assert.True(crisp > soft);
    }

    [Fact]
    public void A_box_touching_the_edge_scores_half()
    {
        // The area factor is saturated for both, so only the edge differs.
        var clear = new Box(0.2f, 0.2f, 0.7f, 0.8f);
        var touching = new Box(0.2f, 0.2f, 1.0f, 0.8f);

        float a = BestFrameScorer.Score(0.8f, clear, 100f, 100f);
        float b = BestFrameScorer.Score(0.8f, touching, 100f, 100f);

        Assert.Equal(a * 0.5f, b, 4);
    }

    [Fact]
    public void An_invalid_box_scores_zero()
    {
        Assert.Equal(0f, BestFrameScorer.Score(0.9f, new Box(float.NaN, 0.1f, 0.5f, 0.5f), 100f, 100f));
        Assert.Equal(0f, BestFrameScorer.Score(0.9f, new Box(0.1f, 0.1f, float.PositiveInfinity, 0.5f), 100f, 100f));
        Assert.Equal(0f, BestFrameScorer.Score(0.9f, Middle, float.NaN, 100f));
    }

    [Fact]
    public void A_tiny_box_scores_below_a_large_one_of_equal_score()
    {
        var tiny = new Box(0.5f, 0.5f, 0.52f, 0.54f);

        Assert.True(BestFrameScorer.Score(0.9f, tiny, 100f, 100f) < BestFrameScorer.Score(0.9f, Middle, 100f, 100f));
    }

    [Fact]
    public void The_sharpness_of_a_chequerboard_is_above_that_of_a_flat_patch()
    {
        const int size = 32;
        byte[] flat = new byte[size * size];
        Array.Fill(flat, (byte)128);
        byte[] chequer = new byte[size * size];
        for (int i = 0; i < chequer.Length; i++)
        {
            chequer[i] = (byte)((((i % size) + (i / size)) % 2) * 255);
        }

        var box = new Box(0.25f, 0.25f, 0.75f, 0.75f);

        Assert.Equal(0f, BestFrameScorer.Sharpness(new GreyPlane(size, size, flat), box));
        Assert.True(BestFrameScorer.Sharpness(new GreyPlane(size, size, chequer), box) > 1000f);
    }

    [Fact]
    public void A_box_smaller_than_the_kernel_has_no_sharpness()
    {
        var plane = new GreyPlane(2, 2, new byte[4]);

        Assert.Equal(0f, BestFrameScorer.Sharpness(plane, new Box(0f, 0f, 1f, 1f)));
    }
}
