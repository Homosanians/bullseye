using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Control;

public class SettingsValidatorTests
{
    private static readonly EffectiveSettings Defaults = BuiltInDefaults.Settings;

    [Fact]
    public void An_empty_layer_is_valid_at_every_level()
    {
        Assert.Empty(SettingsValidator.Validate(SettingsLayer.Empty, SettingLayer.Global));
        Assert.Empty(SettingsValidator.Validate(SettingsLayer.Empty, SettingLayer.Camera));
        Assert.Empty(SettingsValidator.Validate(SettingsLayer.Empty, SettingLayer.Mode));
    }

    [Fact]
    public void The_built_in_defaults_are_valid()
    {
        // The move modes, Everything and the PTZ controls switch are per camera only, so the defaults are checked at the global level without them, and at a camera's with them.
        Assert.Empty(SettingsValidator.Validate(Defaults.AsLayer() with { PtzEnabled = null, PtzMoveMode = null, AutotrackMoveMode = null, AutotrackFollowEverything = null }, SettingLayer.Global));
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { PtzEnabled = Defaults.PtzEnabled, PtzMoveMode = Defaults.PtzMoveMode, AutotrackMoveMode = Defaults.AutotrackMoveMode, AutotrackFollowEverything = Defaults.AutotrackFollowEverything }, SettingLayer.Camera));
        Assert.Empty(SettingsValidator.ValidateResolved(SettingsResolver.Resolve(Defaults, SettingsLayer.Empty)));
    }

    [Fact]
    public void The_ptz_view_shares_are_taken_from_one_hundredth_to_one_on_a_camera_only()
    {
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { PtzViewPanShare = 0.01, PtzViewTiltShare = 1 }, SettingLayer.Camera));

        Assert.Equal(
            [SettingPaths.PtzViewPanShare, SettingPaths.PtzViewTiltShare],
            SettingsValidator.Validate(new SettingsLayer { PtzViewPanShare = 0.009, PtzViewTiltShare = double.NaN }, SettingLayer.Camera).Select(problem => problem.Path));
        Assert.Equal(SettingPaths.PtzViewPanShare, Assert.Single(SettingsValidator.Validate(new SettingsLayer { PtzViewPanShare = 1.01 }, SettingLayer.Camera)).Path);
        Assert.Equal(SettingPaths.PtzViewTiltShare, Assert.Single(SettingsValidator.Validate(new SettingsLayer { PtzViewTiltShare = 0.2 }, SettingLayer.Global)).Path);
    }

    [Fact]
    public void A_global_layer_with_every_setting_at_a_limit_is_valid()
    {
        var layer = new SettingsLayer
        {
            Mode = RecordingMode.Never,
            Streams = RecordedStreams.Sub,
            Audio = true,
            SegmentLength = SettingLimits.MinSegmentLength,
            PreRoll = TimeSpan.Zero,
            PostRoll = SettingLimits.MaxRoll,
            HoldWindow = SettingLimits.MaxHoldWindow,
            MaxEventDuration = SettingLimits.MaxEventDuration,
            RetentionTotalDays = 1,
            RetentionTiered = true,
            RetentionHighQualityDays = 1,
            RetentionEventMode = RetentionEventMode.Share,
            RetentionEventHqDays = 3650,
            RetentionEventLqDays = 1,
            RetentionEventSpacePercent = 90,
            RetentionEventQuality = RetentionEventQuality.Low,
            RetentionEventQualityOwn = true,
            RetentionEventHqShare = 10,
            SpaceLimitPercent = 1,
            SpaceLimitBytes = 1,
            WriteQueueBudgetBytes = SettingLimits.MinWriteQueueBudgetBytes,
            SlowDiskPriority = SlowDiskPriority.Equal,
            LockedShareWarningPercent = 100,
            MainSilenceTimeout = SettingLimits.MinSilenceTimeout,
            SubSilenceTimeout = SettingLimits.MaxSilenceTimeout,
            LogRules =
            [
                new LogRuleSetting(LogSeverity.Debug, CategoryPrefix: "Bullseye.Media.Ingest"),
                new LogRuleSetting(LogSeverity.Trace, AttributeName: "Camera", AttributeValue: "gate"),
                new LogRuleSetting(LogSeverity.None),
            ],
            Jurisdiction = "eu-gdpr",
            UnknownFaceRetention = UnknownFaceRetention.OfDays(0),
            MotionSensitivity = SettingLimits.MaxMotionSensitivity,
            MotionEventSensitivity = SettingLimits.MinMotionSensitivity,
            DetectionRateFps = SettingLimits.MinDetectionRateFps,
            DetectionLabels = [],
            DetectionMinScore = SettingLimits.MaxDetectionScore,
            DetectionMinBoxHeight = SettingLimits.MinBoxHeightPercent,
            DetectionModel = new string('m', SettingLimits.MaxModelNameLength),
        };

        Assert.Empty(SettingsValidator.Validate(layer, SettingLayer.Global));
        Assert.Empty(SettingsValidator.Validate(layer with { UnknownFaceRetention = UnknownFaceRetention.Indefinite }, SettingLayer.Global));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(601)]
    public void Pre_roll_and_post_roll_must_be_in_range(int seconds)
    {
        var layer = new SettingsLayer { PreRoll = Seconds(seconds), PostRoll = Seconds(seconds) };

        AssertProblems(layer, SettingLayer.Camera, SettingPaths.PreRoll, SettingPaths.PostRoll);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(119)]
    [InlineData((24 * 3600) + 1)]
    public void The_hold_window_must_be_in_range(int seconds)
    {
        AssertProblems(new SettingsLayer { HoldWindow = Seconds(seconds) }, SettingLayer.Camera, SettingPaths.HoldWindow);
    }

    [Fact]
    public void A_hold_window_of_two_minutes_is_the_shortest_taken()
    {
        Assert.Equal(TimeSpan.FromMinutes(2), SettingLimits.MinHoldWindow);
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { HoldWindow = SettingLimits.MinHoldWindow }, SettingLayer.Camera));
    }

    [Theory]
    [InlineData(4)]
    [InlineData((2 * 3600) + 1)]
    public void The_longest_event_must_be_between_five_seconds_and_two_hours(int seconds)
    {
        AssertProblems(new SettingsLayer { MaxEventDuration = Seconds(seconds) }, SettingLayer.Camera, SettingPaths.MaxEventDuration);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(59)]
    [InlineData(2 * 3600)]
    public void The_longest_event_may_be_five_seconds_to_two_hours(int seconds)
    {
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { MaxEventDuration = Seconds(seconds) }, SettingLayer.Camera));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(int.MinValue)]
    public void Retention_days_are_at_least_one(int days)
    {
        var layer = new SettingsLayer { RetentionTotalDays = days, RetentionHighQualityDays = days, RetentionEventHqDays = days, RetentionEventLqDays = days };

        AssertProblems(
            layer,
            SettingLayer.Camera,
            SettingPaths.RetentionTotalDays,
            SettingPaths.RetentionHighQualityDays,
            SettingPaths.RetentionEventHqDays,
            SettingPaths.RetentionEventLqDays);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.99)]
    [InlineData(-10.0)]
    [InlineData(100.01)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Percents_are_numbers_from_1_to_100(double percent)
    {
        var layer = new SettingsLayer { SpaceLimitPercent = percent, LockedShareWarningPercent = percent };

        AssertProblems(layer, SettingLayer.Global, SettingPaths.SpaceLimitPercent, SettingPaths.LockedShareWarningPercent);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_space_limit_in_bytes_is_positive(long bytes)
    {
        AssertProblems(new SettingsLayer { SpaceLimitBytes = bytes }, SettingLayer.Global, SettingPaths.SpaceLimitBytes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData((64L * 1024 * 1024) - 1)]
    public void A_write_queue_budget_is_at_least_64_MiB(long bytes)
    {
        AssertProblems(new SettingsLayer { WriteQueueBudgetBytes = bytes }, SettingLayer.Global, SettingPaths.WriteQueueBudgetBytes);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(601)]
    public void The_segment_length_must_be_in_range(int seconds)
    {
        AssertProblems(new SettingsLayer { SegmentLength = Seconds(seconds) }, SettingLayer.Global, SettingPaths.SegmentLength);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3601)]
    public void Silence_timeouts_must_be_in_the_media_hosts_range(int seconds)
    {
        var layer = new SettingsLayer { MainSilenceTimeout = Seconds(seconds), SubSilenceTimeout = Seconds(seconds) };

        AssertProblems(layer, SettingLayer.Camera, SettingPaths.MainSilenceTimeout, SettingPaths.SubSilenceTimeout);
    }

    [Fact]
    public void Values_outside_the_enums_are_problems()
    {
        var layer = new SettingsLayer
        {
            Mode = (RecordingMode)9,
            Streams = (RecordedStreams)9,
            SlowDiskPriority = (SlowDiskPriority)9,
            Timestamps = (CameraTimestamps)9,
        };

        AssertProblems(layer, SettingLayer.Global, SettingPaths.Mode, SettingPaths.Streams, SettingPaths.SlowDiskPriority, SettingPaths.Timestamps);
    }

    [Theory]
    [InlineData(SettingLayer.Camera)]
    [InlineData(SettingLayer.Mode)]
    public void A_global_only_setting_cannot_be_set_on_a_camera_or_a_mode(SettingLayer level)
    {
        var layer = new SettingsLayer
        {
            SegmentLength = Seconds(30),
            LogRules = [new LogRuleSetting(LogSeverity.Debug, CategoryPrefix: "Bullseye")],
            SpaceLimitPercent = 80,
            SpaceLimitBytes = 1_000_000,
            WriteQueueBudgetBytes = SettingLimits.MinWriteQueueBudgetBytes,
            SlowDiskPriority = SlowDiskPriority.Equal,
            LockedShareWarningPercent = 10,
            Jurisdiction = "none",
        };

        AssertProblems(
            layer,
            level,
            SettingPaths.SegmentLength,
            SettingPaths.LogRules,
            SettingPaths.SpaceLimitPercent,
            SettingPaths.SpaceLimitBytes,
            SettingPaths.WriteQueueBudgetBytes,
            SettingPaths.SlowDiskPriority,
            SettingPaths.LockedShareWarningPercent,
            SettingPaths.Jurisdiction);
    }

    [Fact]
    public void A_mode_may_set_the_recording_mode()
    {
        var layer = new SettingsLayer { Mode = RecordingMode.EventsOnly };

        Assert.Empty(SettingsValidator.Validate(layer, SettingLayer.Mode));
    }

    [Fact]
    public void A_mode_may_set_nothing_else()
    {
        var layer = new SettingsLayer
        {
            Mode = RecordingMode.Always,
            Streams = RecordedStreams.Both,
            Audio = true,
            PreRoll = Seconds(5),
            PostRoll = Seconds(5),
            HoldWindow = Seconds(600),
            MaxEventDuration = Seconds(60),
            RetentionTotalDays = 7,
            RetentionTiered = true,
            RetentionHighQualityDays = 7,
            RetentionEventHqDays = 7,
            MainSilenceTimeout = Seconds(10),
            SubSilenceTimeout = Seconds(10),
            UnknownFaceRetention = UnknownFaceRetention.OfDays(1),
        };

        AssertProblems(
            layer,
            SettingLayer.Mode,
            SettingPaths.Streams,
            SettingPaths.Audio,
            SettingPaths.PreRoll,
            SettingPaths.PostRoll,
            SettingPaths.HoldWindow,
            SettingPaths.MaxEventDuration,
            SettingPaths.RetentionTotalDays,
            SettingPaths.RetentionTiered,
            SettingPaths.RetentionHighQualityDays,
            SettingPaths.RetentionEventHqDays,
            SettingPaths.MainSilenceTimeout,
            SettingPaths.SubSilenceTimeout,
            SettingPaths.UnknownFaceDays);
    }

    [Fact]
    public void Face_recognition_is_set_globally_or_per_camera_but_not_by_a_mode()
    {
        var layer = new SettingsLayer { FaceRecognition = true };

        Assert.Empty(SettingsValidator.Validate(layer, SettingLayer.Global));
        Assert.Empty(SettingsValidator.Validate(layer, SettingLayer.Camera));
        AssertProblems(layer, SettingLayer.Mode, SettingPaths.FaceRecognition);
    }

    [Fact]
    public void An_optional_setting_may_be_unset_where_it_may_be_set_and_nowhere_else()
    {
        var layer = new SettingsLayer
        {
            RetentionMaxDays = OptionalValue.Unset<int>(),
            SpaceLimitBytes = OptionalValue.Unset<long>(),
            WriteQueueBudgetBytes = OptionalValue.Unset<long>(),
        };

        Assert.Empty(SettingsValidator.Validate(layer, SettingLayer.Global));
        AssertProblems(layer, SettingLayer.Camera, SettingPaths.SpaceLimitBytes, SettingPaths.WriteQueueBudgetBytes);
        AssertProblems(
            layer,
            SettingLayer.Mode,
            SettingPaths.RetentionMaxDays,
            SettingPaths.SpaceLimitBytes,
            SettingPaths.WriteQueueBudgetBytes);
    }

    [Fact]
    public void An_installation_with_nothing_wrong_has_no_problems()
    {
        var cameras = new Dictionary<string, SettingsLayer>
        {
            ["gate"] = new() { RetentionTotalDays = 7 },
            ["yard"] = SettingsLayer.Empty,
        };

        Assert.Empty(SettingsValidator.ValidateInstallation(Defaults, new SettingsLayer { RetentionEventHqDays = 90 }, cameras));
        Assert.Empty(SettingsValidator.ValidateInstallation(Defaults, SettingsLayer.Empty, null));
    }

    [Fact]
    public void Global_tiering_with_one_camera_recording_only_main_is_reported_for_that_camera()
    {
        var global = new SettingsLayer { RetentionTiered = true };
        var cameras = new Dictionary<string, SettingsLayer>
        {
            ["gate"] = new() { Streams = RecordedStreams.Main },
            ["yard"] = SettingsLayer.Empty,
        };

        InstallationProblem found = Assert.Single(SettingsValidator.ValidateInstallation(Defaults, global, cameras));

        Assert.Equal("gate", found.CameraId);
        Assert.Equal(SettingPaths.RetentionTiered, found.Problem.Path);
        Assert.Equal(
            [
                new SettingSource(SettingLayer.Global, SettingPaths.RetentionTiered),
                new SettingSource(SettingLayer.Camera, SettingPaths.Streams),
            ],
            found.Problem.Sources);
    }

    [Fact]
    public void An_installation_check_covers_each_layer_on_its_own_and_the_rules_between_settings()
    {
        var global = new SettingsLayer { PreRoll = Seconds(-1), RetentionTiered = true, RetentionTotalDays = 5 };
        var cameras = new Dictionary<string, SettingsLayer>
        {
            ["gate"] = new() { SegmentLength = Seconds(30), RetentionHighQualityDays = 3 },
            ["yard"] = new() { RetentionTotalDays = 0 },
        };

        IReadOnlyList<InstallationProblem> problems = SettingsValidator.ValidateInstallation(Defaults, global, cameras);

        Assert.Equal(
            new (string?, string)[]
            {
                (null, SettingPaths.PreRoll),
                (null, SettingPaths.RetentionHighQualityDays), // the default 14 is above the global total of 5
                ("gate", SettingPaths.SegmentLength), // global only
                ("yard", SettingPaths.RetentionHighQualityDays), // 14 above the camera's 0
                ("yard", SettingPaths.RetentionTotalDays), // out of range
            },
            problems.Select(found => (found.CameraId, found.Problem.Path)).OrderBy(pair => pair.CameraId, StringComparer.Ordinal).ThenBy(pair => pair.Path, StringComparer.Ordinal));
    }

    [Fact]
    public void An_installation_check_never_throws_on_missing_parts()
    {
        var cameras = new Dictionary<string, SettingsLayer> { ["gate"] = null! };

        Assert.Single(SettingsValidator.ValidateInstallation(null, SettingsLayer.Empty, null));
        Assert.Equal([null, "gate"], SettingsValidator.ValidateInstallation(Defaults, null, cameras).Select(found => found.CameraId));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(" eu")]
    [InlineData("eu ")]
    [InlineData("xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx")]
    public void A_jurisdiction_is_a_trimmed_name_of_reasonable_length(string jurisdiction)
    {
        AssertProblems(new SettingsLayer { Jurisdiction = jurisdiction }, SettingLayer.Global, SettingPaths.Jurisdiction);
    }

    [Fact]
    public void A_jurisdiction_is_none_or_the_id_of_a_preset()
    {
        // An unknown id is refused, not taken silently for no preset.
        AssertProblems(new SettingsLayer { Jurisdiction = "eu" }, SettingLayer.Global, SettingPaths.Jurisdiction);
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { Jurisdiction = "none" }, SettingLayer.Global));
        Assert.All(
            Bullseye.Control.Domain.Privacy.JurisdictionPresets.All,
            preset => Assert.Empty(SettingsValidator.Validate(new SettingsLayer { Jurisdiction = preset.Id }, SettingLayer.Global)));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Unknown_faces_are_kept_for_zero_or_more_days_or_indefinitely(int days)
    {
        var layer = new SettingsLayer { UnknownFaceRetention = UnknownFaceRetention.OfDays(days) };

        AssertProblems(layer, SettingLayer.Camera, SettingPaths.UnknownFaceDays);
    }

    [Fact]
    public void Broken_log_rules_are_problems()
    {
        var layer = new SettingsLayer
        {
            LogRules =
            [
                new LogRuleSetting(LogSeverity.Debug, CategoryPrefix: "Bullseye.Media"),
                new LogRuleSetting((LogSeverity)42),
                new LogRuleSetting(LogSeverity.Debug, AttributeName: "Camera"),
                new LogRuleSetting(LogSeverity.Debug, AttributeValue: "gate"),
                new LogRuleSetting(LogSeverity.Debug, CategoryPrefix: ""),
                null!,
            ],
        };

        AssertProblems(
            layer,
            SettingLayer.Global,
            $"{SettingPaths.LogRules}[1]",
            $"{SettingPaths.LogRules}[2]",
            $"{SettingPaths.LogRules}[3]",
            $"{SettingPaths.LogRules}[4]",
            $"{SettingPaths.LogRules}[5]");
    }

    [Fact]
    public void All_problems_come_back_at_once()
    {
        var layer = new SettingsLayer
        {
            Mode = (RecordingMode)9,
            PreRoll = Seconds(-1),
            RetentionTotalDays = 0,
            SegmentLength = Seconds(30),
        };

        AssertProblems(
            layer,
            SettingLayer.Camera,
            SettingPaths.Mode,
            SettingPaths.PreRoll,
            SettingPaths.RetentionTotalDays,
            SettingPaths.SegmentLength);
    }

    [Fact]
    public void A_missing_layer_or_a_level_nothing_is_saved_to_is_a_problem_not_an_exception()
    {
        Assert.Single(SettingsValidator.Validate((SettingsLayer?)null, SettingLayer.Global));
        Assert.Single(SettingsValidator.Validate(SettingsLayer.Empty, SettingLayer.Default));
        Assert.Single(SettingsValidator.Validate(SettingsLayer.Empty, (SettingLayer)99));
    }

    [Theory]
    [InlineData(SettingPaths.ApiRequestsPerMinute, 10, 6000)]
    [InlineData(SettingPaths.ApiImagesAtOnce, 1, 8)]
    [InlineData(SettingPaths.ApiStreamsPerToken, 1, 32)]
    public void The_limits_of_the_api_for_programs_have_a_least_and_a_most_and_are_the_servers_alone(string path, int least, int most)
    {
        foreach (int allowed in new[] { least, most })
        {
            Assert.Empty(SettingsValidator.Validate(With(allowed), SettingLayer.Global));
        }

        foreach (int refused in new[] { least - 1, most + 1 })
        {
            SettingProblem problem = Assert.Single(SettingsValidator.Validate(With(refused), SettingLayer.Global));
            Assert.Equal((path, $"Must be a whole number from {least} to {most}."), (problem.Path, problem.Message));
        }

        Assert.Equal(path, Assert.Single(SettingsValidator.Validate(With(least), SettingLayer.Camera)).Path);

        SettingsLayer With(int value) => path switch
        {
            SettingPaths.ApiRequestsPerMinute => new SettingsLayer { ApiRequestsPerMinute = value },
            SettingPaths.ApiImagesAtOnce => new SettingsLayer { ApiImagesAtOnce = value },
            _ => new SettingsLayer { ApiStreamsPerToken = value },
        };
    }

    [Theory]
    [InlineData(30, 30)]
    [InlineData(30, 14)]
    [InlineData(1, 1)]
    public void High_quality_days_up_to_the_total_days_are_valid(int total, int high)
    {
        var global = new SettingsLayer { RetentionTotalDays = total, RetentionHighQualityDays = high, RetentionTiered = true };

        Assert.Empty(SettingsValidator.ValidateResolved(SettingsResolver.Resolve(Defaults, global)));
    }

    [Fact]
    public void High_quality_days_above_the_total_days_are_a_problem_that_names_both_sources()
    {
        var global = new SettingsLayer { RetentionTotalDays = 30, RetentionHighQualityDays = 20, RetentionTiered = true };
        var camera = new SettingsLayer { RetentionTotalDays = 10 };

        SettingProblem problem = Assert.Single(SettingsValidator.ValidateResolved(SettingsResolver.Resolve(Defaults, global, camera)));

        Assert.Equal(SettingPaths.RetentionHighQualityDays, problem.Path);
        Assert.Equal(
            [
                new SettingSource(SettingLayer.Global, SettingPaths.RetentionHighQualityDays),
                new SettingSource(SettingLayer.Camera, SettingPaths.RetentionTotalDays),
            ],
            problem.Sources);
        Assert.Contains(SettingPaths.RetentionHighQualityDays, problem.Message, StringComparison.Ordinal);
        Assert.Contains(SettingPaths.RetentionTotalDays, problem.Message, StringComparison.Ordinal);

        // Where the values came from, not what they are: the API shows the message, and no problem repeats a submitted value.
        Assert.DoesNotContain("20", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("10", problem.Message, StringComparison.Ordinal);
        Assert.Contains("global", problem.Message, StringComparison.Ordinal);
        Assert.Contains("camera", problem.Message, StringComparison.Ordinal);
    }

    private static readonly string[] CapPaths =
        [SettingPaths.RetentionCapRegularHq, SettingPaths.RetentionCapRegularLq, SettingPaths.RetentionCapEventHq, SettingPaths.RetentionCapEventLq];

    private static SettingsLayer WithCap(string path, OptionalValue<int> hours) => path switch
    {
        SettingPaths.RetentionCapRegularHq => new SettingsLayer { RetentionCapRegularHq = hours },
        SettingPaths.RetentionCapRegularLq => new SettingsLayer { RetentionCapRegularLq = hours },
        SettingPaths.RetentionCapEventHq => new SettingsLayer { RetentionCapEventHq = hours },
        SettingPaths.RetentionCapEventLq => new SettingsLayer { RetentionCapEventLq = hours },
        _ => throw new ArgumentOutOfRangeException(nameof(path)),
    };

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(87_601)]
    public void A_cap_outside_1_to_87600_hours_is_refused(int hours)
    {
        foreach (string path in CapPaths)
        {
            foreach (SettingLayer level in new[] { SettingLayer.Global, SettingLayer.Camera })
            {
                SettingProblem problem = Assert.Single(SettingsValidator.Validate(WithCap(path, hours), level));
                Assert.Equal((path, "Must be between 1 and 87600 hours."), (problem.Path, problem.Message));
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(12)]
    [InlineData(87_600)]
    public void A_cap_from_1_to_87600_hours_is_taken_on_the_global_layer_and_on_a_camera_but_not_by_a_mode(int hours)
    {
        foreach (string path in CapPaths)
        {
            Assert.Empty(SettingsValidator.Validate(WithCap(path, hours), SettingLayer.Global));
            Assert.Empty(SettingsValidator.Validate(WithCap(path, hours), SettingLayer.Camera));
            Assert.Empty(SettingsValidator.Validate(WithCap(path, OptionalValue.Unset<int>()), SettingLayer.Camera));
            AssertProblems(WithCap(path, hours), SettingLayer.Mode, path);
        }
    }

    [Fact]
    public void Every_cap_unset_raises_no_problem_and_an_old_layer_loads()
    {
        // A layer stored before the caps existed has none of their paths: all four resolve to no cap, and nothing is wrong.
        SettingsLayer old = SettingsCodec.FromJson("""{"retention.total_days":14,"retention.max_days":30}""");
        ResolvedSettings resolved = SettingsResolver.Resolve(Defaults, old, SettingsCodec.FromJson("{}"));
        EffectiveSettings settings = resolved.Settings;

        Assert.Equal<int?[]>([null, null, null, null], [settings.RetentionCapRegularHq, settings.RetentionCapRegularLq, settings.RetentionCapEventHq, settings.RetentionCapEventLq]);
        Assert.Empty(SettingsValidator.Validate(old, SettingLayer.Global));
        Assert.Empty(SettingsValidator.ValidateResolved(resolved));

        var unset = new SettingsLayer
        {
            RetentionStrategy = RetentionStrategy.Days,
            RetentionCapRegularHq = OptionalValue.Unset<int>(),
            RetentionCapRegularLq = OptionalValue.Unset<int>(),
            RetentionCapEventHq = OptionalValue.Unset<int>(),
            RetentionCapEventLq = OptionalValue.Unset<int>(),
        };
        Assert.Empty(SettingsValidator.Validate(unset, SettingLayer.Global));
        Assert.Empty(SettingsValidator.ValidateResolved(SettingsResolver.Resolve(Defaults, unset)));
    }

    [Fact]
    public void Under_fixed_days_a_regular_hq_kept_longer_than_regular_lq_is_refused()
    {
        // The main stream keeps its total day (24 h) while the sub stream is capped at 12 h: high quality above low quality.
        var global = new SettingsLayer { RetentionStrategy = RetentionStrategy.Days, RetentionTotalDays = 1 };
        var camera = new SettingsLayer { RetentionCapRegularLq = 12 };

        SettingProblem problem = Assert.Single(SettingsValidator.ValidateResolved(SettingsResolver.Resolve(Defaults, global, camera)));

        Assert.Equal(SettingPaths.RetentionCapRegularHq, problem.Path);
        Assert.Equal(
            [
                new SettingSource(SettingLayer.Global, SettingPaths.RetentionTotalDays),
                new SettingSource(SettingLayer.Camera, SettingPaths.RetentionCapRegularLq),
            ],
            problem.Sources);
        Assert.Contains(SettingPaths.RetentionTotalDays, problem.Message, StringComparison.Ordinal);
        Assert.Contains(SettingPaths.RetentionCapRegularLq, problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("12", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Under_fixed_days_a_regular_hq_cap_that_brings_high_quality_down_to_low_quality_or_below_is_valid()
    {
        var days = new SettingsLayer { RetentionStrategy = RetentionStrategy.Days, RetentionTotalDays = 1 };

        Assert.Empty(SettingsValidator.ValidateResolved(SettingsResolver.Resolve(Defaults, days, new SettingsLayer { RetentionCapRegularHq = 12, RetentionCapRegularLq = 12 })));
        Assert.Empty(SettingsValidator.ValidateResolved(SettingsResolver.Resolve(Defaults, days, new SettingsLayer { RetentionCapRegularHq = 6, RetentionCapRegularLq = 12 })));
        Assert.Empty(SettingsValidator.ValidateResolved(SettingsResolver.Resolve(Defaults, days, new SettingsLayer { RetentionCapRegularLq = 24 })));
    }

    [Fact]
    public void Under_fixed_days_the_regular_hq_cap_is_named_when_it_keeps_high_quality_above_low_quality()
    {
        // Tiered: the main stream keeps 3 days but its cap of 30 h does not bring it under the sub stream's cap of 24 h.
        var global = new SettingsLayer { RetentionStrategy = RetentionStrategy.Days, RetentionTotalDays = 7, RetentionTiered = true, RetentionHighQualityDays = 3 };
        var camera = new SettingsLayer { RetentionCapRegularHq = 30, RetentionCapRegularLq = 24 };

        SettingProblem problem = Assert.Single(SettingsValidator.ValidateResolved(SettingsResolver.Resolve(Defaults, global, camera)));

        Assert.Equal(SettingPaths.RetentionCapRegularHq, problem.Path);
        Assert.Equal(
            [
                new SettingSource(SettingLayer.Camera, SettingPaths.RetentionCapRegularHq),
                new SettingSource(SettingLayer.Camera, SettingPaths.RetentionCapRegularLq),
            ],
            problem.Sources);
    }

    [Fact]
    public void Under_fixed_days_a_cap_that_bounds_neither_stream_adds_no_second_problem_to_the_high_quality_days_one()
    {
        // Tiered with high_quality_days above total_days: the existing rule names it; the LQ cap of 87600 h bounds nothing.
        var global = new SettingsLayer { RetentionStrategy = RetentionStrategy.Days, RetentionTiered = true, RetentionHighQualityDays = 10, RetentionTotalDays = 7 };
        var camera = new SettingsLayer { RetentionCapRegularLq = 87_600 };

        SettingProblem problem = Assert.Single(SettingsValidator.ValidateResolved(SettingsResolver.Resolve(Defaults, global, camera)));

        Assert.Equal(SettingPaths.RetentionHighQualityDays, problem.Path);
    }

    [Fact]
    public void Under_fixed_days_a_camera_that_records_one_stream_has_its_regular_caps_not_compared()
    {
        // Main only: there is no sub footage, so a low LQ cap cannot leave high quality kept longer than low quality.
        var global = new SettingsLayer { RetentionStrategy = RetentionStrategy.Days, RetentionTotalDays = 1 };

        Assert.Empty(SettingsValidator.ValidateResolved(SettingsResolver.Resolve(Defaults, global, new SettingsLayer { Streams = RecordedStreams.Main, RetentionCapRegularLq = 12 })));
        Assert.Empty(SettingsValidator.ValidateResolved(SettingsResolver.Resolve(Defaults, global, new SettingsLayer { Streams = RecordedStreams.Sub, RetentionCapRegularLq = 12 })));
    }

    [Fact]
    public void Under_automatic_retention_the_regular_caps_are_not_compared()
    {
        // Automatic: the space decides how long each stream lives, so a regular HQ cap above the LQ one blocks nothing.
        var camera = new SettingsLayer { RetentionCapRegularHq = 48, RetentionCapRegularLq = 12 };

        Assert.Empty(SettingsValidator.ValidateResolved(SettingsResolver.Resolve(Defaults, SettingsLayer.Empty, camera)));
    }

    [Fact]
    public void With_tiering_off_the_high_quality_days_are_unused_and_do_not_block_a_lower_total()
    {
        // Only the total is set; the high-quality days are still the default 14.
        var camera = new SettingsLayer { RetentionTotalDays = 7 };
        var explicitlyOff = new SettingsLayer { RetentionTotalDays = 7, RetentionHighQualityDays = 20, RetentionTiered = false };

        Assert.Empty(SettingsValidator.ValidateResolved(SettingsResolver.Resolve(Defaults, SettingsLayer.Empty, camera)));
        Assert.Empty(SettingsValidator.ValidateResolved(SettingsResolver.Resolve(Defaults, SettingsLayer.Empty, explicitlyOff)));
    }

    [Fact]
    public void Turning_tiering_on_brings_the_rule_back_and_names_the_default_as_a_source()
    {
        var global = new SettingsLayer { RetentionTiered = true };
        var camera = new SettingsLayer { RetentionTotalDays = 7 };

        SettingProblem problem = Assert.Single(SettingsValidator.ValidateResolved(SettingsResolver.Resolve(Defaults, global, camera)));

        Assert.Equal(SettingPaths.RetentionHighQualityDays, problem.Path);
        Assert.Equal(
            [
                new SettingSource(SettingLayer.Default, SettingPaths.RetentionHighQualityDays),
                new SettingSource(SettingLayer.Camera, SettingPaths.RetentionTotalDays),
            ],
            problem.Sources);
        Assert.Contains("default", problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(RecordedStreams.Main)]
    [InlineData(RecordedStreams.Sub)]
    public void Tiering_needs_both_streams_recorded_and_the_problem_names_both_sources(RecordedStreams streams)
    {
        var global = new SettingsLayer { RetentionTiered = true };
        var camera = new SettingsLayer { Streams = streams };

        SettingProblem problem = Assert.Single(SettingsValidator.ValidateResolved(SettingsResolver.Resolve(Defaults, global, camera)));

        Assert.Equal(SettingPaths.RetentionTiered, problem.Path);
        Assert.Equal(
            [
                new SettingSource(SettingLayer.Global, SettingPaths.RetentionTiered),
                new SettingSource(SettingLayer.Camera, SettingPaths.Streams),
            ],
            problem.Sources);
        Assert.Contains(SettingPaths.RetentionTiered, problem.Message, StringComparison.Ordinal);
        Assert.Contains(SettingPaths.Streams, problem.Message, StringComparison.Ordinal);
        Assert.Contains("global", problem.Message, StringComparison.Ordinal);
        Assert.Contains("camera", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Tiering_with_both_streams_or_one_stream_without_tiering_is_valid()
    {
        var tieredBoth = new SettingsLayer { RetentionTiered = true, Streams = RecordedStreams.Both };
        var mainOnly = new SettingsLayer { RetentionTiered = false, Streams = RecordedStreams.Main };

        Assert.Empty(SettingsValidator.ValidateResolved(SettingsResolver.Resolve(Defaults, tieredBoth)));
        Assert.Empty(SettingsValidator.ValidateResolved(SettingsResolver.Resolve(Defaults, mainOnly)));
    }

    [Fact]
    public void Both_rules_between_settings_are_reported_at_once()
    {
        var camera = new SettingsLayer { RetentionTiered = true, Streams = RecordedStreams.Sub, RetentionTotalDays = 7 };

        IReadOnlyList<SettingProblem> problems = SettingsValidator.ValidateResolved(SettingsResolver.Resolve(Defaults, SettingsLayer.Empty, camera));

        Assert.Equal(
            [SettingPaths.RetentionHighQualityDays, SettingPaths.RetentionTiered],
            problems.Select(problem => problem.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Checking_resolved_settings_never_throws()
    {
        Assert.Single(SettingsValidator.ValidateResolved(null));
        Assert.Single(SettingsValidator.ValidateResolved(new ResolvedSettings(null!, null!)));

        var withoutSources = new ResolvedSettings(
            Defaults with { RetentionTotalDays = 3, RetentionTiered = true, Streams = RecordedStreams.Main },
            new Dictionary<string, SettingSource>());
        Assert.Equal(2, SettingsValidator.ValidateResolved(withoutSources).Count);
    }

    [Fact]
    public void No_setting_is_per_event_type()
    {
        Assert.DoesNotContain(SettingCatalog.All, info => info.Path.Contains("per_type", StringComparison.Ordinal));
        Assert.DoesNotContain(SettingCatalog.All, info => info.Path.Contains('<', StringComparison.Ordinal));
        Assert.DoesNotContain(typeof(SettingsLayer).GetProperties(), property => property.Name.Contains("PerEventType", StringComparison.Ordinal));
        Assert.DoesNotContain(typeof(EffectiveSettings).GetProperties(), property => property.Name.Contains("PerEventType", StringComparison.Ordinal));
    }

    private static TimeSpan Seconds(int seconds) => TimeSpan.FromSeconds(seconds);

    /// <summary>Asserts the layer has exactly these problem paths, each with a message.</summary>
    private static void AssertProblems(SettingsLayer layer, SettingLayer level, params string[] paths)
    {
        IReadOnlyList<SettingProblem> problems = SettingsValidator.Validate(layer, level);

        Assert.Equal(paths.Order(StringComparer.Ordinal), problems.Select(problem => problem.Path).Order(StringComparer.Ordinal));
        Assert.All(problems, problem => Assert.False(string.IsNullOrWhiteSpace(problem.Message)));
    }

    [Fact]
    public void No_problem_repeats_a_value_it_was_given()
    {
        var global = new SettingsLayer { RetentionTiered = true, RetentionTotalDays = 7_123, RetentionHighQualityDays = 9_456 };
        var camera = new SettingsLayer { Jurisdiction = " Pasted-MARKER-Text" };

        IReadOnlyList<InstallationProblem> problems = SettingsValidator.ValidateInstallation(Defaults, global, new Dictionary<string, SettingsLayer> { ["gate"] = camera });

        Assert.Contains(problems, problem => problem.Problem.Path == SettingPaths.RetentionHighQualityDays);
        Assert.Contains(problems, problem => problem.Problem.Path == SettingPaths.Jurisdiction);
        Assert.All(problems, problem =>
        {
            Assert.DoesNotContain("7123", problem.Problem.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("9456", problem.Problem.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("marker", problem.Problem.Message, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Theory]
    [InlineData(SettingPaths.RetentionTotalDays)]
    [InlineData(SettingPaths.RetentionHighQualityDays)]
    public void Retention_days_reach_up_to_the_most_the_planner_takes_and_no_further(string path)
    {
        static SettingsLayer With(string path, int days) => path switch
        {
            SettingPaths.RetentionTotalDays => new SettingsLayer { RetentionTotalDays = days },
            SettingPaths.RetentionHighQualityDays => new SettingsLayer { RetentionHighQualityDays = days },
            _ => throw new ArgumentOutOfRangeException(nameof(path)),
        };

        Assert.Empty(SettingsValidator.Validate(With(path, 100_000), SettingLayer.Global));
        SettingProblem problem = Assert.Single(SettingsValidator.Validate(With(path, 100_001), SettingLayer.Global));
        Assert.Equal(path, problem.Path);
        Assert.DoesNotContain("100001", problem.Message, StringComparison.Ordinal);
        Assert.Single(SettingsValidator.Validate(With(path, 0), SettingLayer.Global));
        Assert.Equal(Bullseye.Media.Retention.RetentionPlanner.MaxDays, SettingLimits.MaxRetentionDays);
    }
}
