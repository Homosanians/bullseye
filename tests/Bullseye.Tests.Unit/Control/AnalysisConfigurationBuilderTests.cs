using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Control;

public sealed class AnalysisConfigurationBuilderTests
{
    private static readonly SettingsLayer Global = new()
    {
        DetectionEnabled = true,
        DetectionWake = [DetectorWake.Motion],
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
        ZoneKind.Zone,
        [new ZonePoint(0.1, 0.2), new ZonePoint(0.9, 0.2), new ZonePoint(0.5, 0.8)],
        [DetectorLabels.Person],
        WeekSchedule.TryParse([.. Enumerable.Repeat(new string('1', 24), 7)], out WeekSchedule? always) ? always : null,
        12,
        "accent");

    [Fact]
    public void Weaker_detections_are_off_by_default_and_the_floor_goes_to_every_camera_only_when_on()
    {
        static double Floor(SettingsLayer global) => AnalysisConfigurationBuilder.Build(
            "site-1",
            SettingsResolver.Resolve(BuiltInDefaults.Settings, global, null).Settings,
            [new AnalysisCameraInput("gate", SettingsResolver.Resolve(BuiltInDefaults.Settings, global, null).Settings, Ptz: false, [])]).Cameras.Single().WeakFloor;

        // keep_weak off: the AI host is told nothing new (0 keeps nothing weak), even with a floor stored.
        Assert.False(BuiltInDefaults.Settings.DetectionKeepWeak);
        Assert.Equal(0, Floor(Global));
        Assert.Equal(0, Floor(Global with { DetectionWeakFloor = 0.15 }));
        Assert.Equal(0.2, Floor(Global with { DetectionKeepWeak = true }));
        Assert.Equal(0.15, Floor(Global with { DetectionKeepWeak = true, DetectionWeakFloor = 0.15 }));
        Assert.False(SettingCatalog.DetectionKeepWeak.AllowedAt(SettingLayer.Camera));
        Assert.False(SettingCatalog.DetectionWeakFloor.AllowedAt(SettingLayer.Camera));
    }

    [Fact]
    public void A_camera_override_beats_the_global_value_for_every_detection_setting()
    {
        var overrides = new SettingsLayer
        {
            DetectionWake = [DetectorWake.Motion, DetectorWake.CameraEvents],
            MotionSensitivity = 80,
            MotionEventSensitivity = 30,
            DetectionRateFps = 9,
            DetectionLabels = [DetectorLabels.Animal],
            DetectionMinScore = 0.7,
            DetectionMinBoxHeight = 20,
            MotionLookbackSeconds = 2.5,
            PtzAwayAlerts = true,
        };

        AnalysisPlan plan = AnalysisConfigurationBuilder.Build(
            "site-1",
            Resolve(),
            [new AnalysisCameraInput("gate", Resolve(overrides), Ptz: true, []), new AnalysisCameraInput("yard", Resolve(), Ptz: false, [])]);

        CameraAnalysisPlan gate = plan.Cameras.Single(camera => camera.CameraId == "gate");
        Assert.True(gate.Detector);
        Assert.Equal([DetectorWake.Motion, DetectorWake.CameraEvents], gate.Wake);
        Assert.Equal("both", gate.MotionSource);
        Assert.Equal(80, gate.MotionSensitivity);
        Assert.Equal(30, gate.MotionEventSensitivity);
        Assert.Equal(9, gate.RateFps);
        Assert.Equal([DetectorLabels.Animal], gate.Labels);
        Assert.Equal(0.7, gate.MinScore);
        Assert.Equal(20, gate.MinBoxHeight);
        Assert.Equal(2.5, gate.MotionLookbackSeconds);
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
        Assert.Equal(1, yard.MotionLookbackSeconds);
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
                // The names from before a project decision on the wire, for an AI host not upgraded yet.
                Assert.Equal("alert", drive.Kind);
                Assert.Equal(Dune.Points, drive.Points);
                // A zone's labels from before a project decision are day one's: the AI host is sent only an object mask's.
                Assert.Empty(drive.Labels);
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

        Assert.Equal(before with { Labels = [], Zones = [], Modules = null }, after with { Labels = [], Zones = [], Modules = null });
        Assert.Equal(before.Labels, after.Labels);
        Assert.True(after.Detector);
        Assert.Equal("server", after.MotionSource);
    }

    [Theory]
    [InlineData(new[] { "motion" }, "server")]
    [InlineData(new[] { "camera_events" }, "camera")]
    [InlineData(new[] { "sound" }, "camera")]
    [InlineData(new[] { "camera_events", "sound" }, "camera")]
    [InlineData(new[] { "motion", "camera_events" }, "both")]
    [InlineData(new[] { "motion", "sound" }, "both")]
    [InlineData(new[] { "always" }, "server")]
    public void An_older_ai_host_is_told_the_nearest_motion_source_of_each_wake_setting(string[] wake, string source)
    {
        CameraAnalysisPlan plan = AnalysisConfigurationBuilder.Build("site-1", Resolve(), [new AnalysisCameraInput("gate", Resolve(new SettingsLayer { DetectionWake = wake }), Ptz: false, [])]).Cameras.Single();

        Assert.Equal(wake, plan.Wake);
        Assert.Equal(source, plan.MotionSource);
    }

    [Fact]
    public void The_box_measures_its_motion_when_motion_wakes_the_detector_or_under_always_while_its_motion_events_are_recorded()
    {
        bool Measures(string[] wake, bool? recordMotion = null) =>
            AnalysisConfigurationBuilder.Build("site-1", Resolve(), [new AnalysisCameraInput("gate", Resolve(new SettingsLayer
            {
                DetectionWake = wake,
                EventRecording = recordMotion is { } on ? new Dictionary<string, bool>(StringComparer.Ordinal) { [EventRecordPaths.ServerMotion] = on } : null,
            }), Ptz: false, [])]).Cameras.Single().MeasureMotion;

        Assert.True(Measures([DetectorWake.Motion]));
        Assert.True(Measures([DetectorWake.Motion], recordMotion: false));
        // With the detector on, the box's motion events are off unless switched on: under always nothing then uses the measure.
        Assert.False(Measures([DetectorWake.Always]));
        Assert.True(Measures([DetectorWake.Always], recordMotion: true));
        Assert.False(Measures([DetectorWake.CameraEvents, DetectorWake.Sound]));
    }

    [Fact]
    public void Each_camera_lists_the_modules_switched_on_for_it_by_their_manifests()
    {
        IReadOnlyList<Bullseye.Control.Domain.Modules.ModuleManifest> modules = Bullseye.Control.Host.Modules.ModuleRegistry.Builtin().All;

        AnalysisPlan plan = AnalysisConfigurationBuilder.Build(
            "site-1",
            Resolve(),
            [
                new AnalysisCameraInput("gate", Resolve(new SettingsLayer { Plates = true }), Ptz: false, []),
                new AnalysisCameraInput("yard", Resolve(new SettingsLayer { Plates = false }), Ptz: false, []),
            ],
            modules);

        Assert.Contains("plates", plan.Cameras[0].ModulesOn);
        Assert.DoesNotContain("plates", plan.Cameras[1].ModulesOn);
        Assert.Contains("plates", Bullseye.Control.Host.Analysis.AnalysisWire.ToWire(plan, 1).Cameras[0].Modules);
        Assert.Empty(AnalysisConfigurationBuilder.Build("site-1", Resolve(), [new AnalysisCameraInput("gate", Resolve(new SettingsLayer { Plates = true }), Ptz: false, [])]).Cameras[0].ModulesOn);
    }

    [Fact]
    public void The_kinds_go_to_the_ai_host_under_the_names_an_older_ai_host_reads()
    {
        // The AI host may be a separate box upgraded later: one from before a project decision refuses any other name.
        Assert.Equal(["alert", "exclude", "motion_mask"], new[] { ZoneKind.Zone, ZoneKind.ObjectMask, ZoneKind.MotionMask }.Select(AnalysisConfigurationBuilder.WireKind));
        Zone cars = new("z-cars", "Cars", ZoneKind.ObjectMask, Dune.Points, [DetectorLabels.Vehicle], null, null, "muted");

        AnalysisPlan plan = AnalysisConfigurationBuilder.Build("site-1", Resolve(), [new AnalysisCameraInput("gate", Resolve(), Ptz: false, [cars])]);

        ZoneAnalysisPlan sent = Assert.Single(Assert.Single(plan.Cameras).Zones);
        Assert.Equal("exclude", sent.Kind);
        Assert.Equal([DetectorLabels.Vehicle], sent.Labels);
    }

    [Fact]
    public void A_privacy_mask_never_goes_to_the_ai_host_which_detects_on_the_whole_picture()
    {
        // The spec masks at display: detection sees what is under a privacy mask, and an older AI host would refuse the kind.
        Zone window = new("z-window", "Window", ZoneKind.PrivacyMask, Dune.Points, [], null, null, "muted");

        AnalysisPlan plan = AnalysisConfigurationBuilder.Build("site-1", Resolve(), [new AnalysisCameraInput("gate", Resolve(), Ptz: false, [Dune, window])]);

        Assert.Equal([Dune.Id], Assert.Single(plan.Cameras).Zones.Select(zone => zone.Id));
    }
}
