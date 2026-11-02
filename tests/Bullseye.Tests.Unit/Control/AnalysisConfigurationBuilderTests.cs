using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Control;

public sealed class AnalysisConfigurationBuilderTests
{
    private static readonly SettingsLayer Global = new()
    {
        DetectionEnabled = true,
        MotionSource = MotionSource.Server,
        MotionSensitivity = 40,
        MotionEventSensitivity = 60,
        DetectionRateFps = 4,
        DetectionLabels = [DetectorLabels.Person, DetectorLabels.Vehicle],
        DetectionMinScore = 0.5,
        DetectionMinBoxHeight = 3,
        PtzAwayAlerts = false,
        HardwareDecode = HardwareDecodeMode.Software,
        DetectionModel = "yolox-s",
    };

    private static EffectiveSettings Resolve(SettingsLayer? camera = null) => SettingsResolver.Resolve(BuiltInDefaults.Settings, Global, camera).Settings;

    private static readonly Zone Dune = new(
        "z-drive",
        "Dune",
        ZoneKind.Alert,
        [new ZonePoint(0.1, 0.2), new ZonePoint(0.9, 0.2), new ZonePoint(0.5, 0.8)],
        [DetectorLabels.Person],
        WeekSchedule.TryParse([.. Enumerable.Repeat(new string('1', 24), 7)], out WeekSchedule? always) ? always : null,
        12,
        "accent");

    [Fact]
    public void A_camera_override_beats_the_global_value_for_every_detection_setting()
    {
        var overrides = new SettingsLayer
        {
            MotionSource = MotionSource.Both,
            MotionSensitivity = 80,
            MotionEventSensitivity = 30,
            DetectionRateFps = 9,
            DetectionLabels = [DetectorLabels.Animal],
            DetectionMinScore = 0.7,
            DetectionMinBoxHeight = 20,
            PtzAwayAlerts = true,
        };

        AnalysisPlan plan = AnalysisConfigurationBuilder.Build(
            "site-1",
            Resolve(),
            [new AnalysisCameraInput("gate", Resolve(overrides), Ptz: true, []), new AnalysisCameraInput("yard", Resolve(), Ptz: false, [])]);

        CameraAnalysisPlan gate = plan.Cameras.Single(camera => camera.CameraId == "gate");
        Assert.True(gate.Detector);
        Assert.Equal("both", gate.MotionSource);
        Assert.Equal(80, gate.MotionSensitivity);
        Assert.Equal(30, gate.MotionEventSensitivity);
        Assert.Equal(9, gate.RateFps);
        Assert.Equal([DetectorLabels.Animal], gate.Labels);
        Assert.Equal(0.7, gate.MinScore);
        Assert.Equal(20, gate.MinBoxHeight);
        Assert.True(gate.Ptz);
        Assert.True(gate.PtzAwayAlerts);

        CameraAnalysisPlan yard = plan.Cameras.Single(camera => camera.CameraId == "yard");
        Assert.Equal("server", yard.MotionSource);
        Assert.Equal(40, yard.MotionSensitivity);
        Assert.Equal(60, yard.MotionEventSensitivity);
        Assert.Equal(4, yard.RateFps);
        Assert.Equal([DetectorLabels.Person, DetectorLabels.Vehicle], yard.Labels);
        Assert.Equal(0.5, yard.MinScore);
        Assert.Equal(3, yard.MinBoxHeight);
        Assert.False(yard.Ptz);
        Assert.False(yard.PtzAwayAlerts);

        // The decoder, the model and the site are the box's, once.
        Assert.Equal("site-1", plan.SiteId);
        Assert.Equal("yolox-s", plan.Model);
        Assert.Equal("software", plan.HardwareDecode);
        Assert.True(plan.AnyDetector);
    }

    [Fact]
    public void A_camera_with_detection_off_is_sent_with_detector_false_and_no_zones()
    {
        AnalysisPlan plan = AnalysisConfigurationBuilder.Build(
            "site-1",
            Resolve(),
            [new AnalysisCameraInput("gate", Resolve(new SettingsLayer { DetectionEnabled = false }), Ptz: false, [Dune])]);

        CameraAnalysisPlan gate = Assert.Single(plan.Cameras);
        Assert.False(gate.Detector);
        Assert.Empty(gate.Zones);
        Assert.False(plan.AnyDetector);
    }

    [Fact]
    public void Zones_are_sent_with_their_points_and_labels_and_no_schedule()
    {
        Zone mask = new("z-tree", "Tree", ZoneKind.MotionMask, [new ZonePoint(0, 0), new ZonePoint(0.2, 0), new ZonePoint(0.2, 0.2)], [], null, null, "muted");

        AnalysisPlan plan = AnalysisConfigurationBuilder.Build("site-1", Resolve(), [new AnalysisCameraInput("gate", Resolve(), Ptz: false, [Dune, mask])]);

        CameraAnalysisPlan gate = Assert.Single(plan.Cameras);
        Assert.Collection(
            gate.Zones,
            drive =>
            {
                Assert.Equal("z-drive", drive.Id);
                Assert.Equal("alert", drive.Kind);
                Assert.Equal(Dune.Points, drive.Points);
                Assert.Equal([DetectorLabels.Person], drive.Labels);
                Assert.Equal(12, drive.MinBoxHeight);
            },
            tree =>
            {
                Assert.Equal("motion_mask", tree.Kind);
                Assert.Empty(tree.Labels);

                // No minimum of its own: 0, the camera's value, as the AI host reads it.
                Assert.Equal(0, tree.MinBoxHeight);
            });

        // What goes to the AI host has no place for a schedule, a name or a colour: those stay on the box.
        string[] fields = [.. typeof(ZoneAnalysisPlan).GetProperties().Select(property => property.Name)];
        Assert.Equal(["Id", "Kind", "Points", "Labels", "MinBoxHeight"], fields);
    }

    [Fact]
    public void Switching_our_motion_and_a_label_off_tells_the_ai_host_nothing_so_motion_still_wakes_the_detector()
    {
        var off = new SettingsLayer
        {
            EventRecording = new Dictionary<string, bool>(StringComparer.Ordinal)
            {
                ["events.record.server_motion.motion"] = false,
                ["events.record.server_analytics.person"] = false,
            },
        };

        CameraAnalysisPlan Plan(SettingsLayer? camera) =>
            AnalysisConfigurationBuilder.Build("site-1", Resolve(), [new AnalysisCameraInput("gate", Resolve(camera), Ptz: false, [])]).Cameras.Single();
        CameraAnalysisPlan before = Plan(null), after = Plan(off);

        Assert.Equal(before with { Labels = [], Zones = [] }, after with { Labels = [], Zones = [] });
        Assert.Equal(before.Labels, after.Labels);
        Assert.True(after.Detector);
        Assert.Equal("server", after.MotionSource);
    }
}
