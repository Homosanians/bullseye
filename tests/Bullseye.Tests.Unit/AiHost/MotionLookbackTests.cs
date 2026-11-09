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
        Assert.Equal(0, runner.Slot.TakeLentReturns());
    }
}
