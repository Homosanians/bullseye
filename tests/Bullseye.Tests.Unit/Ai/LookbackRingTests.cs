using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Frames;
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

        // A frame another ring lent is not this one's.
        Assert.False(ring.Return(Copy(scene.Frame(PipelineRig.At(0)))));
        Assert.True(ring.Return(lent[0]));
        Assert.True(ring.Return(lent[1]));
        Assert.False(ring.Return(lent[1]));
        Assert.False(ring.Capture(scene.Frame(PipelineRig.At(1.2))));
        Assert.True(ring.Return(lent[2]));
        Assert.Equal(0, ring.Lent);
        Assert.True(ring.Capture(scene.Frame(PipelineRig.At(1.4))));
        Assert.Equal(1, ring.Count);
        Assert.Equal(3, ring.Buffers);
    }

    [Fact]
    public void The_ring_holds_no_more_than_its_byte_cap_the_newest_frames()
    {
        // 1280 × 720 frames: 2.8 MB each, so 16 MB holds 6 of the 30 that 3 s at 10 a second ask for.
        var ring = new LookbackRing(capacity: 30);
        var bgr = new byte[1280 * 720 * 3];
        var grey = new byte[160 * 90];
        for (int i = 0; i < 40; i++)
        {
            ring.Capture(new DecodedFrame(PipelineRig.At(i / 10.0), 1280, 720, bgr, new GreyPlane(160, 90, grey)));
        }

        Assert.Equal(6, ring.Limit);
        Assert.Equal(6, ring.Count);
        Assert.True(ring.Bytes <= LookbackRing.MaxBytes);
        var lent = new List<DecodedFrame>();
        ring.Lend(DateTimeOffset.MinValue, PipelineRig.At(0), PipelineRig.At(9), lent);
        Assert.Equal([3.4, 3.5, 3.6, 3.7, 3.8, 3.9], lent.Select(f => Math.Round((f.At - PipelineRig.Start).TotalSeconds, 1)));
    }

    [Fact]
    public void Freed_the_ring_holds_no_buffers_and_makes_them_again_when_it_keeps_a_frame()
    {
        var ring = new LookbackRing(capacity: 5);
        var scene = new SceneRenderer();
        for (int i = 0; i < 5; i++)
        {
            ring.Capture(scene.Frame(PipelineRig.At(i / 5.0)));
        }

        ring.Free();
        Assert.Equal(0, ring.Bytes);
        Assert.Equal(0, ring.Count);
        ring.Capture(scene.Frame(PipelineRig.At(2)));
        Assert.Equal(1, ring.Count);
        Assert.True(ring.Bytes > 0);
    }

    private static DecodedFrame Copy(DecodedFrame frame) =>
        new(frame.At, frame.Width, frame.Height, frame.Bgr.ToArray(), frame.Grey with { Pixels = frame.Grey.Pixels.ToArray() });
}
