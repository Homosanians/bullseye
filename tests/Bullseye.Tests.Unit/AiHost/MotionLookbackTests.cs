using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Host;
using Bullseye.Contracts.Ai;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary><c>detection.motion_lookback_seconds</c> in the live runner: the frames before a server-motion wake go to the worker first.</summary>
public class MotionLookbackTests
{
    /// <summary>Quiet, then a car 0.25 wide crossing fast, in view for 0.7 s: server motion wakes the detector too late for it alone.</summary>
    public static Box[] FastCar(double s) => s is >= 2 and < 2.7 ? [new Box((float)(0.1 + ((s - 2) * 0.4)), 0.4f, (float)(0.35 + ((s - 2) * 0.4)), 0.8f)] : [];

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public async Task A_fast_car_is_reported_only_with_the_lookback(double seconds, bool reported)
    {
        var time = new ManualTimeProvider(RuntimeRig.Start);
        await using var rig = new RuntimeRig(time);
        CameraAnalysis camera = RuntimeRig.Camera("gate", rateFps: 5, motionSource: "server");
        camera.MotionLookbackSeconds = seconds;
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", camera));
        rig.Scenes["gate"] = FastCar;

        rig.PumpSettled("gate", 0, 6, time);
        rig.SettleResults();

        CameraRunner runner = rig.Runtime.Runner("gate")!;
        Assert.Equal(reported, rig.Tracks("gate").Any(t => t.Phase == "confirmed"));
        Assert.Equal(seconds > 0, runner.Slot.Lookbacks > 0);
        Assert.Equal(0, runner.Slot.Shed);
        Assert.False(runner.Slot.TryTakeLentReturn(out _));
        Assert.Equal(0, runner.Pipeline.Ring?.Lent ?? 0);
        Assert.Equal(runner.Slot.Lookbacks, runner.Status().LookbackFramesTotal);

        // The wakes the lookback frames are divided by: motion wakes of a camera that keeps a lookback.
        Assert.Equal(seconds > 0, runner.Status().MotionWakesTotal > 0);
    }

    [Fact]
    public async Task New_settings_while_the_worker_holds_lookback_frames_leave_them_to_the_ring_that_lent_them()
    {
        using var held = new ManualResetEventSlim(false);
        await using var rig = new RuntimeRig(factory: new FakeDetectorFactory { DetectGate = held });
        CameraAnalysis camera = RuntimeRig.Camera("gate", rateFps: 5, motionSource: "server");
        camera.MotionLookbackSeconds = 1;
        await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(1, "blob-a", camera));
        rig.Scenes["gate"] = FastCar;
        CameraRunner runner = rig.Runtime.Runner("gate")!;
        try
        {
            // The wake lends its frames; the worker holds the first of them.
            rig.PumpUnits("gate", 0, 2.4, waitForWorker: false);
            RuntimeRig.Until(() => runner.Slot.Lookbacks > 0 && rig.Factory.Built.Count == 1, "the worker to take a lookback frame");

            // New settings (another ring, of 10 frames) reach the camera's thread while the frames are out.
            CameraAnalysis faster = RuntimeRig.Camera("gate", rateFps: 10, motionSource: "server");
            faster.MotionLookbackSeconds = 1;
            await rig.Runtime.ApplyAsync(RuntimeRig.Configuration(2, "blob-a", faster));
            rig.PumpUnits("gate", 2.4, 2.6, waitForWorker: false);
            RuntimeRig.Until(() => runner.Settings.RateFps == 10, "the new settings");
            Assert.Equal(1, runner.Pipeline.RetiredRings);
        }
        finally
        {
            held.Set();
        }

        // The worker hands them back; the camera's thread gives each to the old ring, which then goes.
        RuntimeRig.Until(() => runner.Slot.Waiting is null && runner.Delivered >= runner.Slot.Copies + runner.Slot.Lookbacks - runner.Slot.Shed, "the worker to hand back every frame");
        rig.PumpUnits("gate", 2.6, 3, waitForWorker: false);
        RuntimeRig.Until(() => runner.Pipeline.RetiredRings == 0, "the old ring to get its frames back and go");
        Assert.Equal(0, runner.Pipeline.Ring!.Lent);
    }
}
