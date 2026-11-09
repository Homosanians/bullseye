using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Pipeline;

namespace Bullseye.Tests.Unit.Ai;

public class LookbackRingTests
{
    [Fact]
    public void The_ring_holds_at_most_its_capacity_and_makes_no_more_buffers()
    {
        var ring = new LookbackRing(capacity: 5);
        var scene = new SceneRenderer();
        for (int i = 0; i < 40; i++)
        {
            ring.Capture(scene.Frame(PipelineRig.At(i * 0.2), PipelineRig.Walker(0.1)));
        }

        Assert.Equal(5, ring.Count);
        Assert.Equal(5, ring.Buffers);
    }

    [Fact]
    public void Lent_frames_are_copies_oldest_first_in_the_window_and_after_the_last_detected()
    {
        var ring = new LookbackRing(capacity: 5);
        var scene = new SceneRenderer();
        for (int i = 0; i < 8; i++)
        {
            ring.Capture(scene.Frame(PipelineRig.At(i * 0.2), PipelineRig.Walker(0.1 + (i * 0.05))));
        }

        // The renderer's buffers are rewritten frame after frame; the ring's copies are not.
        scene.Frame(PipelineRig.At(9), PipelineRig.Walker(0.9));
        var lent = new List<DecodedFrame>();
        int count = ring.Lend(after: PipelineRig.At(0.7), from: PipelineRig.At(0.6), before: PipelineRig.At(1.4), lent);

        Assert.Equal(3, count);
        Assert.Equal([800, 1000, 1200], lent.Select(f => (int)Math.Round((f.At - PipelineRig.Start).TotalMilliseconds)));
        Assert.All(lent, f => Assert.Equal(PipelineRig.Width * PipelineRig.Height * 3, f.Bgr.Length));
        Assert.NotEqual(lent[0].Bgr.ToArray(), lent[2].Bgr.ToArray());
        Assert.Equal(0, ring.Count);
        Assert.Equal(3, ring.Lent);
    }

    [Fact]
    public void While_frames_are_lent_the_ring_keeps_nothing_and_takes_frames_again_once_they_are_back()
    {
        var ring = new LookbackRing(capacity: 3);
        var scene = new SceneRenderer();
        for (int i = 0; i < 3; i++)
        {
            ring.Capture(scene.Frame(PipelineRig.At(i * 0.2)));
        }

        var lent = new List<DecodedFrame>();
        ring.Lend(DateTimeOffset.MinValue, PipelineRig.At(0), PipelineRig.At(1), lent);
        Assert.False(ring.Capture(scene.Frame(PipelineRig.At(1))));

        ring.Return(2);
        Assert.False(ring.Capture(scene.Frame(PipelineRig.At(1.2))));
        ring.Return(1);
        Assert.Equal(0, ring.Lent);
        Assert.True(ring.Capture(scene.Frame(PipelineRig.At(1.4))));
        Assert.Equal(1, ring.Count);
        Assert.Equal(3, ring.Buffers);
    }
}
