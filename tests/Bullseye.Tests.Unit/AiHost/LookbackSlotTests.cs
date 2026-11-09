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
            Assert.True(slot.TryTakeLentReturn(out DecodedFrame? back));
            Assert.Same(older, back);
            Assert.False(slot.TryTakeLentReturn(out _));

            // The holder lets go of the ring's picture.
            Assert.Null(lent.Frame);
            Assert.False(lent.Lent);
        }

        // One picture buffer for the live frames; the lent frames' holders carry none.
        Assert.Equal(1, slot.Buffers);
    }

    [Fact]
    public void A_ring_dropped_by_new_settings_is_collected_once_its_frames_are_back()
    {
        var slot = new LatestFrameSlot("cam");
        long numbers = 0;
        var driver = new CameraPipelineDriver(PipelineRig.Settings() with { MotionLookbackSeconds = 1 }, () => ++numbers, new PipelineRig());
        WeakReference old = LendThenTurnOff(driver, slot);

        // The worker is done: the holders go back to the slot, and the camera's thread hands each frame to the old ring.
        while (slot.Take() is { } taken)
        {
            slot.Return(taken);
        }

        while (slot.TryTakeLentReturn(out DecodedFrame? back))
        {
            driver.ReturnLookback(back);
        }

        Assert.Equal(0, driver.Pipeline.RetiredRings);
        driver.OnFrame(new SceneRenderer().Frame(PipelineRig.At(9)));
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(old.IsAlive);
    }

    // A motion wake lends frames into the slot, then the lookback is turned off while they are out.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference LendThenTurnOff(CameraPipelineDriver driver, LatestFrameSlot slot)
    {
        var renderer = new SceneRenderer();
        long order = 0;
        for (int i = 0; i < 15 && slot.Lookbacks == 0; i++)
        {
            double s = i / 5.0;
            FrameVerdict verdict = driver.OnFrame(renderer.Frame(PipelineRig.At(s), s >= 2 ? [PipelineRig.Walker(0.1 + (s * 0.1))] : []));
            foreach (DecodedFrame frame in driver.Lookback)
            {
                slot.OfferLookback(frame, verdict.Priority, ++order);
            }
        }

        Assert.True(slot.Lookbacks > 0);
        var old = new WeakReference(driver.Pipeline.Ring);
        driver.Apply(new DriverCommand.Reconfigure(PipelineRig.Settings() with { MotionLookbackSeconds = 0 }));
        Assert.Null(driver.Pipeline.Ring);
        Assert.Equal(1, driver.Pipeline.RetiredRings);
        return old;
    }

    private static DecodedFrame Copy(DecodedFrame frame) =>
        new(frame.At, frame.Width, frame.Height, frame.Bgr.ToArray(), frame.Grey with { Pixels = frame.Grey.Pixels.ToArray() });
}
