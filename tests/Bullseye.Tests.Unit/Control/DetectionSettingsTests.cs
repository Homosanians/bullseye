using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Control;

/// <summary>The eleven settings of the Detection group (1d D20): where each may be set, and the ranges the validator holds them to.</summary>
public class DetectionSettingsTests
{
    private static readonly string[] GlobalOnly = [SettingPaths.HardwareDecode, SettingPaths.DetectionModel, SettingPaths.DetectionKeepWeak, SettingPaths.DetectionWeakFloor, SettingPaths.DetectionWeakDays];

    private static readonly string[] Detection =
    [
        SettingPaths.DetectionEnabled,
        SettingPaths.DetectionWake,
        SettingPaths.MotionSensitivity,
        SettingPaths.MotionEventSensitivity,
        SettingPaths.DetectionRateFps,
        SettingPaths.DetectionLabels,
        SettingPaths.DetectionMinScore,
        SettingPaths.DetectionMinBoxHeight,
        SettingPaths.MotionLookbackSeconds,
        SettingPaths.PtzAwayAlerts,
        SettingPaths.DetectionRecheckSkipped,
        SettingPaths.HardwareDecode,
        SettingPaths.DetectionModel,
        SettingPaths.DetectionKeepWeak,
        SettingPaths.DetectionWeakFloor,
        SettingPaths.DetectionWeakDays,
    ];

    [Fact]
    public void Weak_detections_are_kept_no_longer_than_the_event_log()
    {
        Assert.Empty(Global(new SettingsLayer { DetectionWeakDays = 90 }));
        Assert.Equal([SettingPaths.DetectionWeakDays], Global(new SettingsLayer { DetectionWeakDays = 91 }).Select(problem => problem.Path));
        Assert.Equal([SettingPaths.DetectionWeakDays], Global(new SettingsLayer { DetectionWeakDays = 31, LogsEventDays = 30 }).Select(problem => problem.Path));
        Assert.Empty(Global(new SettingsLayer { DetectionWeakDays = 30, LogsEventDays = 30 }));
        Assert.Equal([SettingPaths.DetectionWeakDays], Global(new SettingsLayer { DetectionWeakDays = 0 }).Select(problem => problem.Path));
    }

    private static IReadOnlyList<SettingProblem> Global(SettingsLayer layer) => SettingsValidator.Validate(layer, SettingLayer.Global);

    [Fact]
    public void Every_detection_setting_has_a_global_value_and_a_camera_override_except_the_two_global_ones()
    {
        string[] inCatalog = [.. SettingCatalog.All.Select(info => info.Path).Where(path => path.StartsWith("detection.", StringComparison.Ordinal) || path == SettingPaths.HardwareDecode)];
        Assert.Equal(Detection.Order(StringComparer.Ordinal), inCatalog.Order(StringComparer.Ordinal));

        foreach (string path in Detection)
        {
            SettingInfo info = SettingCatalog.All.Single(info => info.Path == path);
            Assert.True(info.AllowedAt(SettingLayer.Global), path);
            Assert.Equal(!GlobalOnly.Contains(path), info.AllowedAt(SettingLayer.Camera));

            // A mode changes recording and alerts only (owner ruling, 2026-10-13).
            Assert.False(info.AllowedAt(SettingLayer.Mode), path);
        }

        // The validator says the same at a camera: each override is taken, and the two global ones are refused by path.
        var camera = new SettingsLayer
        {
            DetectionEnabled = true,
            DetectionWake = [Bullseye.Control.Domain.Analysis.DetectorWake.CameraEvents],
            MotionSensitivity = 20,
            MotionEventSensitivity = 70,
            DetectionRateFps = 2,
            DetectionLabels = ["person"],
            DetectionMinScore = 0.6,
            DetectionMinBoxHeight = 1.5,
            PtzAwayAlerts = true,
            HardwareDecode = HardwareDecodeMode.Software,
            DetectionModel = "dfine-n",
            DetectionKeepWeak = true,
            DetectionWeakFloor = 0.2,
            DetectionWeakDays = 3,
        };
        Assert.Equal(GlobalOnly.Order(StringComparer.Ordinal), SettingsValidator.Validate(camera, SettingLayer.Camera).Select(problem => problem.Path).Order(StringComparer.Ordinal));

        // And a camera's override wins over the global value, with the camera as its source.
        ResolvedSettings resolved = SettingsResolver.Resolve(BuiltInDefaults.Settings, new SettingsLayer { DetectionRateFps = 8 }, new SettingsLayer { DetectionRateFps = 2 });
        Assert.Equal(2, resolved.Settings.DetectionRateFps);
        Assert.Equal(new SettingSource(SettingLayer.Camera, SettingPaths.DetectionRateFps), resolved.Sources[SettingPaths.DetectionRateFps]);
    }

    [Fact]
    public void A_min_score_above_eighty_five_hundredths_is_refused()
    {
        SettingProblem problem = Assert.Single(Global(new SettingsLayer { DetectionMinScore = 0.86 }));

        Assert.Equal(SettingPaths.DetectionMinScore, problem.Path);
        Assert.Equal("Must be a number from 0.3 to 0.85.", problem.Message);
        Assert.Empty(Global(new SettingsLayer { DetectionMinScore = 0.85 }));
        Assert.Empty(Global(new SettingsLayer { DetectionMinScore = 0.3 }));
        Assert.Single(Global(new SettingsLayer { DetectionMinScore = 0.29 }));
        Assert.Single(Global(new SettingsLayer { DetectionMinScore = double.NaN }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void A_motion_sensitivity_outside_one_to_a_hundred_is_refused(int sensitivity)
    {
        SettingProblem problem = Assert.Single(Global(new SettingsLayer { MotionSensitivity = sensitivity }));

        Assert.Equal(SettingPaths.MotionSensitivity, problem.Path);
        Assert.Equal("Must be a whole number from 1 to 100.", problem.Message);
    }

    [Theory]
    [InlineData("always")]
    [InlineData("motion")]
    [InlineData("camera_events")]
    [InlineData("sound")]
    [InlineData("motion,camera_events,sound")]
    public void Always_alone_or_any_set_of_motion_camera_events_and_sound_is_taken_at_either_level(string values)
    {
        string[] wake = values.Length == 0 ? [] : values.Split(',');
        Assert.Empty(Global(new SettingsLayer { DetectionWake = wake }));
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { DetectionWake = wake }, SettingLayer.Camera));
    }

    [Theory]
    [InlineData("", "detection.wake")]
    [InlineData("always,motion", "detection.wake")]
    [InlineData("motion,server", "detection.wake[1]")]
    [InlineData("sound,sound", "detection.wake[1]")]
    public void An_empty_wake_always_with_another_an_unknown_value_or_one_twice_is_refused(string values, string path)
    {
        string[] wake = values.Length == 0 ? [] : values.Split(',');
        SettingProblem problem = Assert.Single(Global(new SettingsLayer { DetectionWake = wake }));

        Assert.Equal(path, problem.Path);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void A_motion_event_sensitivity_outside_one_to_a_hundred_is_refused_at_either_level(int sensitivity)
    {
        SettingProblem problem = Assert.Single(Global(new SettingsLayer { MotionEventSensitivity = sensitivity }));

        Assert.Equal(SettingPaths.MotionEventSensitivity, problem.Path);
        Assert.Equal("Must be a whole number from 1 to 100.", problem.Message);
        Assert.Single(SettingsValidator.Validate(new SettingsLayer { MotionEventSensitivity = sensitivity }, SettingLayer.Camera));
        Assert.Empty(Global(new SettingsLayer { MotionEventSensitivity = 1 }));
        Assert.Empty(Global(new SettingsLayer { MotionEventSensitivity = 100 }));
    }

    [Fact]
    public void The_motion_event_sensitivity_starts_at_the_wake_value_and_a_camera_can_set_its_own()
    {
        ResolvedSettings resolved = SettingsResolver.Resolve(BuiltInDefaults.Settings, new SettingsLayer { MotionSensitivity = 70 }, new SettingsLayer { MotionEventSensitivity = 30 });

        Assert.Equal(BuiltInDefaults.Settings.MotionSensitivity, BuiltInDefaults.Settings.MotionEventSensitivity);
        Assert.Equal((70, 30), (resolved.Settings.MotionSensitivity, resolved.Settings.MotionEventSensitivity));
        Assert.Equal(new SettingSource(SettingLayer.Camera, SettingPaths.MotionEventSensitivity), resolved.Sources[SettingPaths.MotionEventSensitivity]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    public void A_detection_rate_outside_one_to_ten_frames_a_second_is_refused(int fps)
    {
        SettingProblem problem = Assert.Single(Global(new SettingsLayer { DetectionRateFps = fps }));

        Assert.Equal(SettingPaths.DetectionRateFps, problem.Path);
        Assert.Equal("Must be a whole number from 1 to 10 frames a second.", problem.Message);
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(30.5)]
    public void A_minimum_size_outside_zero_to_thirty_percent_is_refused(double percent)
    {
        SettingProblem problem = Assert.Single(Global(new SettingsLayer { DetectionMinBoxHeight = percent }));

        Assert.Equal(SettingPaths.DetectionMinBoxHeight, problem.Path);
        Assert.Equal("Must be a number from 0 to 30 percent of the picture's height.", problem.Message);
    }

    [Theory]
    [InlineData(-0.5)]
    [InlineData(3.5)]
    [InlineData(double.NaN)]
    public void A_motion_lookback_outside_zero_to_three_seconds_is_refused(double seconds)
    {
        SettingProblem problem = Assert.Single(Global(new SettingsLayer { MotionLookbackSeconds = seconds }));

        Assert.Equal(SettingPaths.MotionLookbackSeconds, problem.Path);
        Assert.Equal("Must be a number from 0 to 3 seconds.", problem.Message);
    }

    [Fact]
    public void The_motion_lookback_is_one_second_by_default_and_a_cameras_own_value_beats_the_global_one()
    {
        Assert.Empty(Global(new SettingsLayer { MotionLookbackSeconds = 0 }));
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { MotionLookbackSeconds = 3 }, SettingLayer.Camera));
        Assert.Equal(1, BuiltInDefaults.Settings.MotionLookbackSeconds);

        var global = new SettingsLayer { MotionLookbackSeconds = 2 };
        Assert.Equal(2, SettingsResolver.Resolve(BuiltInDefaults.Settings, global).Settings.MotionLookbackSeconds);
        Assert.Equal(0, SettingsResolver.Resolve(BuiltInDefaults.Settings, global, new SettingsLayer { MotionLookbackSeconds = 0 }).Settings.MotionLookbackSeconds);
    }

    [Fact]
    public void Labels_are_person_vehicle_and_animal_each_once_and_an_empty_list_reports_none()
    {
        IReadOnlyList<SettingProblem> problems = Global(new SettingsLayer { DetectionLabels = ["person", "cat", "person"] });

        Assert.Equal(
            [
                new SettingProblem("detection.labels[1]", "Must be person, vehicle or animal."),
                new SettingProblem("detection.labels[2]", "Each label may be listed once."),
            ],
            problems);
        Assert.Empty(Global(new SettingsLayer { DetectionLabels = [] }));
        Assert.Empty(Global(new SettingsLayer { DetectionLabels = ["vehicle", "animal", "person"] }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a model")]
    [InlineData("../models/x")]
    [InlineData("an-entry-name-that-is-longer-than-sixty-four-characters-of-letters")]
    public void A_model_name_that_no_registry_entry_could_have_is_refused(string name)
    {
        SettingProblem problem = Assert.Single(Global(new SettingsLayer { DetectionModel = name }));

        Assert.Equal(SettingPaths.DetectionModel, problem.Path);
    }

    [Theory]
    [InlineData("yolo11n")]
    [InlineData("yolo26s")]
    [InlineData("dfine-n")]
    [InlineData("colorblob")]
    [InlineData("my_model.v2")]
    public void A_model_is_any_registry_name_the_ai_host_may_have(string name)
    {
        Assert.Empty(Global(new SettingsLayer { DetectionModel = name }));
    }
}
