using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;

namespace Bullseye.Tests.Unit.Control;

public class CameraEventGateTests
{
    private const string T = CameraEventSources.ProfileT, M = CameraEventSources.ProfileM;

    [Fact]
    public void On_a_camera_with_our_detector_on_the_camera_person_event_alerts_nobody()
    {
        foreach (string kind in new[] { CameraEventKinds.Person, CameraEventKinds.Vehicle, CameraEventKinds.Face, CameraEventKinds.Plate })
        {
            Assert.False(CameraEventGate.MayAlert(M, kind, detectorOn: true), kind);
        }
    }

    [Fact]
    public void On_a_camera_with_our_detector_on_profile_t_motion_alerts_nobody() =>
        Assert.False(CameraEventGate.MayAlert(T, CameraEventKinds.Motion, detectorOn: true));

    [Fact]
    public void On_a_camera_with_our_detector_on_tamper_still_alerts_as_the_matrix_says()
    {
        // Our detector cannot confirm these, and it draws no lines yet: they keep the camera's own rows.
        foreach ((string source, string kind) in new[]
        {
            (T, CameraEventKinds.Tamper), (T, CameraEventKinds.AudioAlarm), (T, CameraEventKinds.IoInput),
            (M, CameraEventKinds.LineCross), (M, CameraEventKinds.Intrusion),
        })
        {
            Assert.True(CameraEventGate.MayAlert(source, kind, detectorOn: true), $"{source}.{kind}");
        }
    }

    [Fact]
    public void On_a_camera_with_our_detector_on_the_cameras_line_crossing_and_intrusion_rules_still_alert()
    {
        // Rules set on the camera, not plain object detections.
        Assert.True(CameraEventGate.MayAlert(M, CameraEventKinds.LineCross, detectorOn: true));
        Assert.True(CameraEventGate.MayAlert(M, CameraEventKinds.Intrusion, detectorOn: true));
        Assert.False(CameraEventGate.IsCoveredByTheDetector(M, CameraEventKinds.LineCross));
        Assert.False(CameraEventGate.IsCoveredByTheDetector(M, CameraEventKinds.Intrusion));
    }

    [Fact]
    public void On_a_camera_with_our_detector_off_the_1b_rule_stands()
    {
        foreach ((string source, string kind) in new[] { (T, CameraEventKinds.Motion), (M, CameraEventKinds.Person), (T, CameraEventKinds.Tamper), (M, CameraEventKinds.Plate) })
        {
            Assert.True(CameraEventGate.MayAlert(source, kind, detectorOn: false), $"{source}.{kind}");
        }
    }

    [Fact]
    public void A_server_analytics_event_never_alerts_through_the_gate()
    {
        Assert.False(CameraEventGate.MayAlert(AnalysisSources.ServerAnalytics, DetectorLabels.Person, detectorOn: true));
        Assert.False(CameraEventGate.MayAlert(AnalysisSources.ServerAnalytics, DetectorLabels.Person, detectorOn: false));
    }
}
