using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Control;

public class SettingsValidatorTests
{
    [Fact]
    public void An_empty_layer_is_valid_at_every_level()
    {
        Assert.Empty(SettingsValidator.Validate(SettingsLayer.Empty, SettingLayer.Global));
        Assert.Empty(SettingsValidator.Validate(SettingsLayer.Empty, SettingLayer.Camera));
        Assert.Empty(SettingsValidator.Validate(SettingsLayer.Empty, SettingLayer.Mode));
    }

    [Fact]
    public void The_built_in_defaults_are_valid_as_a_global_layer()
    {
        Assert.Empty(SettingsValidator.Validate(BuiltInDefaults.Settings.AsLayer(), SettingLayer.Global));
    }

    [Fact]
    public void A_layer_with_every_setting_at_a_limit_is_valid()
    {
        var layer = new SettingsLayer
        {
            Mode = RecordingMode.Never,
            Schedule = WeeklySchedule.Filled(RecordingMode.EventsOnly),
            Streams = RecordedStreams.Sub,
            Audio = true,
            SegmentLength = SettingLimits.MinSegmentLength,
            PreRoll = TimeSpan.Zero,
            PostRoll = SettingLimits.MaxRoll,
            CountedEvents = ["person", "vendor.acme/LoiteringDetector"],
            HoldWindow = SettingLimits.MaxHoldWindow,
            PerEventType = new Dictionary<string, EventTypeSettings>
            {
                ["person"] = new(TimeSpan.Zero, SettingLimits.MaxRoll, SettingLimits.MaxRetentionDays),
                ["vendor.x"] = new(),
            },
            RetentionMainDays = SettingLimits.MinRetentionDays,
            RetentionSubDays = SettingLimits.MaxRetentionDays,
            CameraSharePercent = 0,
            EventCapPercent = 100,
            MainSilenceTimeout = SettingLimits.MinSilenceTimeout,
            SubSilenceTimeout = SettingLimits.MaxSilenceTimeout,
            LogRules =
            [
                new LogRuleSetting(LogSeverity.Debug, CategoryPrefix: "Bullseye.Media.Ingest"),
                new LogRuleSetting(LogSeverity.Trace, AttributeName: "Camera", AttributeValue: "gate"),
                new LogRuleSetting(LogSeverity.None),
            ],
        };

        Assert.Empty(SettingsValidator.Validate(layer, SettingLayer.Global));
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
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(3651)]
    public void Retention_days_must_be_in_range(int days)
    {
        var layer = new SettingsLayer { RetentionMainDays = days, RetentionSubDays = days };

        AssertProblems(layer, SettingLayer.Global, SettingPaths.RetentionMain, SettingPaths.RetentionSub);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void Camera_share_and_event_cap_are_percentages(int percent)
    {
        var layer = new SettingsLayer { CameraSharePercent = percent, EventCapPercent = percent };

        AssertProblems(layer, SettingLayer.Camera, SettingPaths.CameraShare, SettingPaths.EventCap);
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
    [InlineData(301)]
    public void Silence_timeouts_must_be_in_range(int seconds)
    {
        var layer = new SettingsLayer { MainSilenceTimeout = Seconds(seconds), SubSilenceTimeout = Seconds(seconds) };

        AssertProblems(layer, SettingLayer.Camera, SettingPaths.MainSilenceTimeout, SettingPaths.SubSilenceTimeout);
    }

    [Fact]
    public void Values_outside_the_enums_are_problems()
    {
        var layer = new SettingsLayer { Mode = (RecordingMode)9, Streams = (RecordedStreams)9 };

        AssertProblems(layer, SettingLayer.Global, SettingPaths.Mode, SettingPaths.Streams);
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
        };

        AssertProblems(layer, level, SettingPaths.SegmentLength, SettingPaths.LogRules);
    }

    [Fact]
    public void A_mode_may_override_the_recording_mode_and_nothing_else()
    {
        var layer = new SettingsLayer
        {
            Mode = RecordingMode.Always,
            Schedule = WeeklySchedule.Filled(RecordingMode.Never),
            Streams = RecordedStreams.Both,
            Audio = true,
            PreRoll = Seconds(5),
            PostRoll = Seconds(5),
            CountedEvents = ["person"],
            HoldWindow = Seconds(60),
            PerEventType = new Dictionary<string, EventTypeSettings> { ["person"] = new(Seconds(1), Seconds(2), 3) },
            RetentionMainDays = 7,
            RetentionSubDays = 7,
            CameraSharePercent = 10,
            EventCapPercent = 10,
            MainSilenceTimeout = Seconds(10),
            SubSilenceTimeout = Seconds(10),
        };

        AssertProblems(
            layer,
            SettingLayer.Mode,
            SettingPaths.Schedule,
            SettingPaths.Streams,
            SettingPaths.Audio,
            SettingPaths.PreRoll,
            SettingPaths.PostRoll,
            SettingPaths.CountedEvents,
            SettingPaths.HoldWindow,
            SettingPaths.PreRollFor("person"),
            SettingPaths.PostRollFor("person"),
            SettingPaths.RetentionFor("person"),
            SettingPaths.RetentionMain,
            SettingPaths.RetentionSub,
            SettingPaths.CameraShare,
            SettingPaths.EventCap,
            SettingPaths.MainSilenceTimeout,
            SettingPaths.SubSilenceTimeout);
    }

    [Theory]
    [InlineData("dog")]
    [InlineData("Person")]
    [InlineData("vendor.")]
    [InlineData("")]
    [InlineData(null)]
    public void An_unknown_counted_event_type_is_a_problem(string? eventType)
    {
        var layer = new SettingsLayer { CountedEvents = ["person", eventType!] };

        AssertProblems(layer, SettingLayer.Camera, $"{SettingPaths.CountedEvents}[1]");
    }

    [Fact]
    public void An_unknown_event_type_with_its_own_values_is_a_problem()
    {
        var layer = new SettingsLayer
        {
            PerEventType = new Dictionary<string, EventTypeSettings> { ["dog"] = new(PreRoll: Seconds(5)) },
        };

        AssertProblems(layer, SettingLayer.Camera, $"{SettingPaths.PerEventType}.dog");
    }

    [Fact]
    public void Per_type_values_have_the_same_ranges_as_the_general_ones()
    {
        var layer = new SettingsLayer
        {
            PerEventType = new Dictionary<string, EventTypeSettings>
            {
                ["person"] = new(Seconds(-1), Seconds(601), 0),
                ["vehicle"] = null!,
            },
        };

        AssertProblems(
            layer,
            SettingLayer.Global,
            SettingPaths.PreRollFor("person"),
            SettingPaths.PostRollFor("person"),
            SettingPaths.RetentionFor("person"),
            $"{SettingPaths.PerEventType}.vehicle");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(24)]
    [InlineData(167)]
    [InlineData(169)]
    public void A_schedule_that_is_not_a_full_week_is_a_problem(int cells)
    {
        var layer = new SettingsLayer { Schedule = new WeeklySchedule(new RecordingMode?[cells]) };

        AssertProblems(layer, SettingLayer.Camera, SettingPaths.Schedule);
    }

    [Fact]
    public void A_schedule_without_cells_or_with_an_unknown_mode_is_a_problem()
    {
        RecordingMode?[] hours = new RecordingMode?[WeeklySchedule.HoursPerWeek];
        hours[30] = (RecordingMode)7;

        AssertProblems(new SettingsLayer { Schedule = new WeeklySchedule(null!) }, SettingLayer.Camera, SettingPaths.Schedule);
        AssertProblems(new SettingsLayer { Schedule = new WeeklySchedule(hours) }, SettingLayer.Camera, $"{SettingPaths.Schedule}[30]");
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
            RetentionMainDays = 0,
            SegmentLength = Seconds(30),
            CountedEvents = ["dog"],
            Schedule = new WeeklySchedule([RecordingMode.Always]),
        };

        AssertProblems(
            layer,
            SettingLayer.Camera,
            SettingPaths.Mode,
            SettingPaths.PreRoll,
            SettingPaths.RetentionMain,
            SettingPaths.SegmentLength,
            $"{SettingPaths.CountedEvents}[0]",
            SettingPaths.Schedule);
    }

    [Fact]
    public void A_missing_layer_or_a_level_nothing_is_saved_to_is_a_problem_not_an_exception()
    {
        Assert.Single(SettingsValidator.Validate(null, SettingLayer.Global));
        Assert.Single(SettingsValidator.Validate(SettingsLayer.Empty, SettingLayer.Default));
        Assert.Single(SettingsValidator.Validate(SettingsLayer.Empty, (SettingLayer)99));
    }

    private static TimeSpan Seconds(int seconds) => TimeSpan.FromSeconds(seconds);

    /// <summary>Asserts the layer has exactly these problem paths, each with a message.</summary>
    private static void AssertProblems(SettingsLayer layer, SettingLayer level, params string[] paths)
    {
        IReadOnlyList<SettingProblem> problems = SettingsValidator.Validate(layer, level);

        Assert.Equal(paths.Order(StringComparer.Ordinal), problems.Select(problem => problem.Path).Order(StringComparer.Ordinal));
        Assert.All(problems, problem => Assert.False(string.IsNullOrWhiteSpace(problem.Message)));
    }
}
