using Bullseye.Control.Domain.Events;

namespace Bullseye.Tests.Unit.Control;

public class EventClassesTests
{
    [Theory]
    // The status reports seen on the owner's cameras after PullPoint (2026-10-26), as the topic map keeps them.
    [InlineData("vendor.Device/HardwareFailure/StorageFailure")]
    [InlineData("vendor.Monitoring/OperatingTime/LastClockSynchronization")]
    [InlineData("vendor.Monitoring/OperatingTime/LastReboot")]
    [InlineData("vendor.Monitoring/OperatingTime/LastReset")]
    [InlineData("vendor.Monitoring/ProcessorUsage")]
    [InlineData("vendor.RecordingConfig/JobState")]
    [InlineData("vendor.Monitoring/AnalyticsService")]
    [InlineData("vendor.Monitoring/ImagingService")]
    // Other ONVIF telemetry, and a topic this version has never seen.
    [InlineData("vendor.Monitoring/Backup/Last")]
    [InlineData("vendor.Device/HardwareFailure/FanFailure")]
    [InlineData("vendor.Media/ConfigurationChanged")]
    [InlineData("vendor.Something/Unheard/Of")]
    [InlineData("vendor.Device/Triggered")]
    public void A_camera_status_report_is_status(string kind)
    {
        Assert.Equal(EventClasses.Status, EventClasses.Of(CameraEventSources.ProfileT, kind));
    }

    [Theory]
    [InlineData(CameraEventSources.ProfileT, "motion")]
    [InlineData(CameraEventSources.ProfileT, "tamper")]
    [InlineData(CameraEventSources.ProfileT, "audio_alarm")]
    [InlineData(CameraEventSources.ProfileT, "io_input")]
    [InlineData(CameraEventSources.ProfileM, "person")]
    [InlineData(CameraEventSources.ProfileM, "vehicle")]
    [InlineData(CameraEventSources.ProfileM, "line_cross")]
    [InlineData(CameraEventSources.ProfileM, "intrusion")]
    [InlineData(CameraEventSources.ProfileT, "vendor.RuleEngine/CellMotion")]
    [InlineData(CameraEventSources.ProfileT, "vendor.RuleEngine/MyRuleDetector/Something")]
    [InlineData(CameraEventSources.ProfileT, "vendor.VideoSource/MotionAlarm")]
    [InlineData(CameraEventSources.ProfileT, "vendor.VideoSource/ImageTooBlurry/AnalyticsService")]
    [InlineData(CameraEventSources.ProfileT, "vendor.VideoSource/ImageTooDark/ImagingService")]
    [InlineData(CameraEventSources.ProfileT, "vendor.VideoSource/ImageTooBright/RecordingService")]
    [InlineData(CameraEventSources.ProfileT, "vendor.VideoSource/GlobalSceneChange/AnalyticsService")]
    [InlineData(CameraEventSources.ProfileT, "vendor.videosource/signalloss")]
    [InlineData(CameraEventSources.ProfileT, "vendor.AudioAnalytics/Audio/Scream")]
    [InlineData(CameraEventSources.ProfileT, "vendor.Device/Trigger/DigitalInput")]
    [InlineData(CameraEventSources.ProfileT, "vendor.Device/IO/Port")]
    public void A_scene_or_integrity_event_is_an_alarm(string source, string kind)
    {
        Assert.Equal(EventClasses.Alarm, EventClasses.Of(source, kind));
    }

    [Theory]
    [InlineData(SystemEventKinds.CameraOffline)]
    [InlineData(SystemEventKinds.RecorderUnreachable)]
    [InlineData(SystemEventKinds.StorageProblem)]
    public void The_servers_own_events_are_status(string kind)
    {
        Assert.Equal(EventClasses.Status, EventClasses.Of(EventSources.System, kind));
    }

    [Fact]
    public void A_branch_matches_whole_segments_only()
    {
        Assert.Equal(EventClasses.Status, EventClasses.Of(CameraEventSources.ProfileT, "vendor.RuleEngineState/Ready"));
    }

    [Theory]
    [InlineData(EventSources.System, SystemEventKinds.CameraOffline, false)]
    [InlineData(EventSources.System, SystemEventKinds.RecorderUnreachable, false)]
    [InlineData(EventSources.System, SystemEventKinds.StorageProblem, false)]
    [InlineData(CameraEventSources.ProfileT, "vendor.Monitoring/ProcessorUsage", false)]
    [InlineData(CameraEventSources.ProfileT, "vendor.Monitoring/OperatingTime/LastReboot", false)]
    [InlineData(CameraEventSources.ProfileM, "vendor.RecordingConfig/JobState", false)]
    [InlineData(CameraEventSources.ProfileT, "vendor.RuleEngine/CellMotion", true)]
    [InlineData(CameraEventSources.ProfileT, "vendor.Device/Trigger/DigitalInput", true)]
    [InlineData(CameraEventSources.ProfileT, CameraEventKinds.Motion, true)]
    [InlineData(CameraEventSources.ProfileM, "person", true)]
    [InlineData("server_motion", "motion", true)]
    [InlineData("server_analytics", "person", true)]
    public void Search_finds_detections_only_never_the_servers_own_events_nor_a_camera_status_report(string source, string kind, bool searched)
    {
        Assert.Equal(searched, EventClasses.IsSearched(source, kind));
    }
}
