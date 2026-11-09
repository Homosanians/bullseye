using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Host.Analysis;
using Wire = Bullseye.Contracts.Ai;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class AnalysisWireTests
{
    private static Wire.CameraAnalysis Send(IReadOnlyList<string> wake, bool measureMotion = true) =>
        Assert.Single(AnalysisWire.ToWire(new AnalysisPlan("site-1", "yolo11n", "auto", [new CameraAnalysisPlan("gate", true, wake, measureMotion, 80, 30, 5, ["person"], 0.5, 3, false, false, [])]), 1).Cameras);

    [Fact]
    public void The_wake_and_the_event_sensitivity_reach_the_ai_host_each_in_its_own_field()
    {
        Wire.CameraAnalysis wire = Send([DetectorWake.Motion]);

        Assert.Equal((80, 30), (wire.MotionSensitivity, wire.MotionEventSensitivity));
    }

    [Fact]
    public void The_motion_lookback_reaches_the_ai_host_in_seconds()
    {
        CameraAnalysisPlan camera = new("gate", true, [DetectorWake.Motion], true, 80, 30, 5, ["person"], 0.5, 3, false, false, [], MotionLookbackSeconds: 1.5);

        Wire.CameraAnalysis wire = Assert.Single(AnalysisWire.ToWire(new AnalysisPlan("site-1", "yolo11n", "auto", [camera]), 1).Cameras);

        Assert.Equal(1.5, wire.MotionLookbackSeconds);
    }

    [Fact]
    public void The_wake_setting_goes_in_its_own_fields_and_still_in_the_motion_source_for_an_older_ai_host()
    {
        Wire.CameraAnalysis sound = Send([DetectorWake.Motion, DetectorWake.Sound]);
        Assert.Equal((false, true, false, true, true, "both"), (sound.WakeAlways, sound.WakeMotion, sound.WakeCameraEvents, sound.WakeSound, sound.MeasureMotion, sound.MotionSource));

        Wire.CameraAnalysis always = Send([DetectorWake.Always], measureMotion: false);
        Assert.Equal((true, false, false, false, false, "server"), (always.WakeAlways, always.WakeMotion, always.WakeCameraEvents, always.WakeSound, always.MeasureMotion, always.MotionSource));
    }
}
