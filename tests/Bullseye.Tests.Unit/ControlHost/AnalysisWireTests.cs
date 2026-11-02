using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Host.Analysis;
using Wire = Bullseye.Contracts.Ai;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class AnalysisWireTests
{
    [Fact]
    public void The_wake_and_the_event_sensitivity_reach_the_ai_host_each_in_its_own_field()
    {
        var camera = new CameraAnalysisPlan("gate", true, "server", 80, 30, 5, ["person"], 0.5, 3, false, false, []);

        Wire.CameraAnalysis wire = Assert.Single(AnalysisWire.ToWire(new AnalysisPlan("site-1", "yolo11n", "auto", [camera]), 1).Cameras);

        Assert.Equal((80, 30), (wire.MotionSensitivity, wire.MotionEventSensitivity));
    }
}
