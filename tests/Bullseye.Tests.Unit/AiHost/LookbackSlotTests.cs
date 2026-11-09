using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Host;
using Bullseye.Tests.Unit.Ai;

namespace Bullseye.Tests.Unit.AiHost;

public class LookbackSlotTests
{
    [Fact]
    public void Lookback_frames_go_first_oldest_first_are_never_shed_and_are_not_copied()
    {
        var slot = new LatestFrameSlot("cam");
        var scene = new SceneRenderer();
        DecodedFrame[] older = [Copy(scene.Frame(PipelineRig.At(1))), Copy(scene.Frame(PipelineRig.At(1.2)))];
        slot.OfferLookback(older[0], DetectionPriority.TierZero, order: 1);
        slot.OfferLookback(older[1], DetectionPriority.TierZero, order: 2);
        slot.Offer(scene.Frame(PipelineRig.At(1.4)), DetectionPriority.TierZero, order: 3);
        slot.Offer(scene.Frame(PipelineRig.At(1.6)), DetectionPriority.TierZero, order: 4);

        Assert.Equal((DetectionPriority.TierZero, 1L), slot.Waiting);
        SlotFrame first = slot.Take()!;
        SlotFrame second = slot.Take()!;
        SlotFrame live = slot.Take()!;
        Assert.Null(slot.Take());

        Assert.Same(older[0], first.Frame);
        Assert.Same(older[1], second.Frame);
        Assert.Equal(PipelineRig.At(1.6), live.Frame.At);

        // Only the live frame replaced in the slot is shed; the lookback frames are lent, never copied.
        Assert.Equal(1, slot.Shed);
        Assert.Equal(2, slot.Copies);
    }

    [Fact]
    public void A_frame_waiting_from_before_the_wake_goes_before_the_lookback_frames()
    {
        // The 1 fps floor's frame is still waiting when motion wakes the camera, and the wake frame is too soon for the rate.
        var slot = new LatestFrameSlot("cam");
        var scene = new SceneRenderer();
        slot.Offer(scene.Frame(PipelineRig.At(1)), DetectionPriority.ConfirmedTrack, order: 1);
        slot.OfferLookback(Copy(scene.Frame(PipelineRig.At(1.2))), DetectionPriority.ConfirmedTrack, order: 2);
        slot.OfferLookback(Copy(scene.Frame(PipelineRig.At(1.4))), DetectionPriority.ConfirmedTrack, order: 3);

        Assert.Equal((DetectionPriority.ConfirmedTrack, 1L), slot.Waiting);
        Assert.Equal([1L, 2L, 3L], [slot.Take()!.Order, slot.Take()!.Order, slot.Take()!.Order]);
        Assert.Null(slot.Take());
    }

    [Fact]
    public void Lent_frames_given_back_are_counted_once_for_the_ring_and_their_holders_reused()
    {
        var slot = new LatestFrameSlot("cam");
        var scene = new SceneRenderer();
        DecodedFrame older = Copy(scene.Frame(PipelineRig.At(1)));
        for (int round = 0; round < 3; round++)
        {
            slot.OfferLookback(older, DetectionPriority.TierZero, order: round);
            slot.Offer(scene.Frame(PipelineRig.At(2 + round)), DetectionPriority.TierZero, order: 10 + round);
            SlotFrame lent = slot.Take()!;
            SlotFrame live = slot.Take()!;
            slot.Return(lent);
            slot.Return(live);
            Assert.Equal(1, slot.TakeLentReturns());
            Assert.Equal(0, slot.TakeLentReturns());
        }

        // One picture buffer for the live frames; the lent frames' holders carry none.
        Assert.Equal(1, slot.Buffers);
    }

    private static DecodedFrame Copy(DecodedFrame frame) =>
        new(frame.At, frame.Width, frame.Height, frame.Bgr.ToArray(), frame.Grey with { Pixels = frame.Grey.Pixels.ToArray() });
}
