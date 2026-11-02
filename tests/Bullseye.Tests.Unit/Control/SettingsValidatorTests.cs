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
        // The move mode is per camera only, so the defaults are checked at the global level without it, and at a camera's with it.
        Assert.Empty(SettingsValidator.Validate(Defaults.AsLayer() with { PtzMoveMode = null }, SettingLayer.Global));
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { PtzMoveMode = Defaults.PtzMoveMode }, SettingLayer.Camera));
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
            CountedEvents =
            [
                new CountedEvent(EventSource.OnvifProfileT, "tamper"),
                new CountedEvent(EventSource.ServerAnalytics),
                new CountedEvent(EventSource.ServerAnalytics, "licence plate"),
            ],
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
    [InlineData((24 * 3600) + 1)]
    public void The_hold_window_must_be_in_range(int seconds)
    {
        AssertProblems(new SettingsLayer { HoldWindow = Seconds(seconds) }, SettingLayer.Camera, SettingPaths.HoldWindow);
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
    public void A_mode_may_set_the_recording_mode_and_the_active_alert_rules()
    {
        var layer = new SettingsLayer { Mode = RecordingMode.EventsOnly, DisabledAlertRules = ["gate-person", "yard-vehicle"] };

        Assert.Empty(SettingsValidator.Validate(layer, SettingLayer.Mode));
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { DisabledAlertRules = [] }, SettingLayer.Mode));
    }

    [Fact]
    public void A_mode_may_set_nothing_else()
    {
        var layer = new SettingsLayer
        {
            Mode = RecordingMode.Always,
            DisabledAlertRules = ["gate-person"],
            Streams = RecordedStreams.Both,
            Audio = true,
            PreRoll = Seconds(5),
            PostRoll = Seconds(5),
            CountedEvents = [new CountedEvent(EventSource.ServerAnalytics)],
            HoldWindow = Seconds(60),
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
            SettingPaths.CountedEvents,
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

    [Theory]
    [InlineData(SettingLayer.Global)]
    [InlineData(SettingLayer.Camera)]
    public void The_active_alert_rules_belong_to_modes_only(SettingLayer level)
    {
        AssertProblems(new SettingsLayer { DisabledAlertRules = ["gate-person"] }, level, SettingPaths.DisabledAlertRules);
    }

    [Fact]
    public void A_disabled_rule_that_does_not_exist_is_a_problem_with_its_path()
    {
        var layer = new SettingsLayer { DisabledAlertRules = ["gate-person", "gate-persn", "Yard-Vehicle", "yard-vehicle"] };
        string[] known = ["gate-person", "yard-vehicle"];

        IReadOnlyList<SettingProblem> problems = SettingsValidator.Validate(layer, SettingLayer.Mode, known);

        Assert.Equal(
            [$"{SettingPaths.DisabledAlertRules}[1]", $"{SettingPaths.DisabledAlertRules}[2]"],
            problems.Select(problem => problem.Path));
        Assert.Contains("gate-persn", problems[0].Message, StringComparison.Ordinal);

        // Without the list of rules the ids are checked for shape only.
        Assert.Empty(SettingsValidator.Validate(layer, SettingLayer.Mode));
        Assert.Empty(SettingsValidator.Validate(layer with { DisabledAlertRules = ["gate-person"] }, SettingLayer.Mode, known));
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

    [Theory]
    [InlineData("Person")]
    [InlineData("PLATE")]
    [InlineData("licence Plate")]
    public void An_event_kind_must_be_lower_case(string kind)
    {
        var layer = new SettingsLayer { CountedEvents = [new CountedEvent(EventSource.ServerAnalytics), new CountedEvent(EventSource.ServerAnalytics, kind)] };

        AssertProblems(layer, SettingLayer.Camera, $"{SettingPaths.CountedEvents}[1]");
    }

    [Fact]
    public void A_cameras_own_topic_keeps_its_case_in_the_counted_list()
    {
        var layer = new SettingsLayer { CountedEvents = [new CountedEvent(EventSource.OnvifProfileT, "vendor.RuleEngine/CellMotionDetector/Motion")] };

        Assert.Empty(SettingsValidator.Validate(layer, SettingLayer.Camera));
    }

    [Fact]
    public void Any_kind_next_to_a_specific_kind_of_the_same_source_is_a_union_and_counts_every_kind()
    {
        var layer = new SettingsLayer { CountedEvents = [new CountedEvent(EventSource.ServerAnalytics), new CountedEvent(EventSource.ServerAnalytics, "face")] };

        Assert.Empty(SettingsValidator.Validate(layer, SettingLayer.Camera));
        EffectiveSettings settings = SettingsResolver.Resolve(Defaults, layer).Settings;
        Assert.True(settings.Counts(EventSource.ServerAnalytics, "face"));
        Assert.True(settings.Counts(EventSource.ServerAnalytics, "plate"));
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

    [Fact]
    public void Broken_alert_rule_ids_are_problems()
    {
        var layer = new SettingsLayer { DisabledAlertRules = ["gate-person", "", " padded", null!, "trailing "] };

        AssertProblems(
            layer,
            SettingLayer.Mode,
            $"{SettingPaths.DisabledAlertRules}[1]",
            $"{SettingPaths.DisabledAlertRules}[2]",
            $"{SettingPaths.DisabledAlertRules}[3]",
            $"{SettingPaths.DisabledAlertRules}[4]");
    }

    [Fact]
    public void Broken_counted_events_are_problems()
    {
        var layer = new SettingsLayer
        {
            CountedEvents =
            [
                new CountedEvent(EventSource.OnvifProfileM),
                new CountedEvent((EventSource)9, "person"),
                new CountedEvent(EventSource.ServerAnalytics, string.Empty),
                new CountedEvent(EventSource.ServerAnalytics, " person"),
                null!,
                new CountedEvent(EventSource.ServerAnalytics, "person\n"),
            ],
        };

        AssertProblems(
            layer,
            SettingLayer.Camera,
            $"{SettingPaths.CountedEvents}[1]",
            $"{SettingPaths.CountedEvents}[2]",
            $"{SettingPaths.CountedEvents}[3]",
            $"{SettingPaths.CountedEvents}[4]",
            $"{SettingPaths.CountedEvents}[5]");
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
            CountedEvents = [new CountedEvent((EventSource)9)],
            DisabledAlertRules = ["gate-person"],
        };

        AssertProblems(
            layer,
            SettingLayer.Camera,
            SettingPaths.Mode,
            SettingPaths.PreRoll,
            SettingPaths.RetentionTotalDays,
            SettingPaths.SegmentLength,
            $"{SettingPaths.CountedEvents}[0]",
            SettingPaths.DisabledAlertRules);
    }

    [Fact]
    public void A_missing_layer_or_a_level_nothing_is_saved_to_is_a_problem_not_an_exception()
    {
        Assert.Single(SettingsValidator.Validate((SettingsLayer?)null, SettingLayer.Global));
        Assert.Single(SettingsValidator.Validate(SettingsLayer.Empty, SettingLayer.Default));
        Assert.Single(SettingsValidator.Validate(SettingsLayer.Empty, (SettingLayer)99));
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
        var camera = new SettingsLayer { CountedEvents = [new CountedEvent(EventSource.OnvifProfileM, "Pasted-MARKER-Text")] };

        IReadOnlyList<InstallationProblem> problems = SettingsValidator.ValidateInstallation(Defaults, global, new Dictionary<string, SettingsLayer> { ["gate"] = camera });

        Assert.Contains(problems, problem => problem.Problem.Path == SettingPaths.RetentionHighQualityDays);
        Assert.Contains(problems, problem => problem.Problem.Path == "events.counted[0]");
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
