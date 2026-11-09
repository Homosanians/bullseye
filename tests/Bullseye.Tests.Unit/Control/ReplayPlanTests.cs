using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;

namespace Bullseye.Tests.Unit.Control;

/// <summary>An analysis replay's request, worked out before the AI host is asked: the cap, the grant, the stream, the tried values, the events.</summary>
public sealed class ReplayPlanTests
{
    private static readonly DateTimeOffset From = new(2026, 11, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly EffectiveSettings Defaults = BuiltInDefaults.Settings;
    private static readonly TimeSpan Cap = Defaults.ReplayMax;
    private static readonly TimeSpan Preroll = Defaults.ReplayPreroll;

    [Fact]
    public void The_settings_start_at_two_minutes_and_five_seconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(120), Cap);
        Assert.Equal(TimeSpan.FromSeconds(5), Preroll);
        Assert.Equal(SettingLevels.Global, SettingCatalog.ReplayMaxSeconds.Levels);
        Assert.Equal(SettingLevels.Global, SettingCatalog.ReplayPrerollSeconds.Levels);
    }

    [Theory]
    [InlineData(SettingPaths.ReplayMaxSeconds, 9, true)]
    [InlineData(SettingPaths.ReplayMaxSeconds, 10, false)]
    [InlineData(SettingPaths.ReplayMaxSeconds, 600, false)]
    [InlineData(SettingPaths.ReplayMaxSeconds, 601, true)]
    [InlineData(SettingPaths.ReplayPrerollSeconds, -1, true)]
    [InlineData(SettingPaths.ReplayPrerollSeconds, 0, false)]
    [InlineData(SettingPaths.ReplayPrerollSeconds, 30, false)]
    [InlineData(SettingPaths.ReplayPrerollSeconds, 31, true)]
    public void The_cap_and_the_preroll_are_checked_against_their_ranges(string path, int seconds, bool refused)
    {
        TimeSpan value = TimeSpan.FromSeconds(seconds);
        SettingsLayer layer = path == SettingPaths.ReplayMaxSeconds ? new() { ReplayMax = value } : new() { ReplayPreroll = value };

        Assert.Equal(refused, SettingsValidator.Validate(layer, SettingLayer.Global).Any(problem => problem.Path == path));
        Assert.Contains(SettingsValidator.Validate(layer, SettingLayer.Camera), problem => problem.Path == path);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(100, false)]
    [InlineData(101, true)]
    public void The_live_impact_limit_is_a_global_percent_that_starts_at_ten(int percent, bool refused)
    {
        Assert.Equal(10, Defaults.ReplayLiveImpactPercent);
        Assert.Equal(SettingLevels.Global, SettingCatalog.ReplayLiveImpactPercent.Levels);
        SettingsLayer layer = new() { ReplayLiveImpactPercent = percent };

        Assert.Equal(refused, SettingsValidator.Validate(layer, SettingLayer.Global).Any(problem => problem.Path == SettingPaths.ReplayLiveImpactPercent));
        Assert.Contains(SettingsValidator.Validate(layer, SettingLayer.Camera), problem => problem.Path == SettingPaths.ReplayLiveImpactPercent);
    }

    [Fact]
    public void The_grant_lives_as_long_as_its_reading_takes_at_the_lowest_priority()
    {
        (DateTimeOffset grantFrom, DateTimeOffset grantTo) = ReplayPlan.GrantWindow(From, From + Cap, Preroll);
        TimeSpan lifetime = ReplayPlan.GrantLifetime(From, From + Cap, Preroll);

        Assert.Equal(((grantTo - grantFrom) * ReplayPlan.GrantLifetimeFactor) + ReplayPlan.GrantLifetimeMargin, lifetime);

        // The longest span with the longest pre-roll outlasts a fixed ten minutes, and is still far under a re-index's hours.
        TimeSpan longest = ReplayPlan.GrantLifetime(From, From + SettingLimits.MaxReplayMax, SettingLimits.MaxReplayPreroll);
        Assert.True(longest > TimeSpan.FromMinutes(40));
        Assert.True(longest < TimeSpan.FromHours(1));
    }

    [Fact]
    public void A_time_moves_by_the_offset_only_between_the_sub_clock_and_the_main_clock()
    {
        TimeSpan offset = TimeSpan.FromMilliseconds(300);

        Assert.Equal(From + offset, ReplayPlan.OnClockOf(From, ReplayPlan.Sub, ReplayPlan.MainScaled, offset));
        Assert.Equal(From + offset, ReplayPlan.OnClockOf(From, ReplayPlan.Sub, ReplayPlan.MainFull, offset));
        Assert.Equal(From - offset, ReplayPlan.OnClockOf(From, ReplayPlan.MainFull, ReplayPlan.Sub, offset));
        Assert.Equal(From, ReplayPlan.OnClockOf(From, ReplayPlan.Sub, ReplayPlan.Sub, offset));
        Assert.Equal(From, ReplayPlan.OnClockOf(From, ReplayPlan.MainScaled, ReplayPlan.MainFull, offset));

        // Not measured yet: nothing moves, and the panel says the streams are not aligned.
        Assert.Equal(From, ReplayPlan.OnClockOf(From, ReplayPlan.Sub, ReplayPlan.MainScaled, null));
    }

    [Fact]
    public void A_span_over_the_cap_is_refused()
    {
        Assert.Equal(ReplayPlan.TooLong, ReplayPlan.Check(From, From + Cap + TimeSpan.FromMilliseconds(1), Cap));
        Assert.Null(ReplayPlan.Check(From, From + Cap, Cap));
    }

    [Fact]
    public void The_preroll_is_not_counted_against_the_cap()
    {
        (DateTimeOffset grantFrom, DateTimeOffset grantTo) = ReplayPlan.GrantWindow(From, From + Cap, Preroll);

        Assert.True(grantTo - grantFrom > Cap);
        Assert.Null(ReplayPlan.Check(From, From + Cap, Cap));
        Assert.Equal(From - Preroll, ReplayPlan.PrerollFrom(From, Preroll));
    }

    [Fact]
    public void A_span_ending_before_it_starts_is_refused()
    {
        Assert.Equal(ReplayPlan.Invalid, ReplayPlan.Check(From, From.AddSeconds(-1), Cap));
        Assert.Equal(ReplayPlan.Invalid, ReplayPlan.Check(From, From, Cap));
    }

    [Fact]
    public void The_grant_covers_the_preroll_and_the_padding()
    {
        (DateTimeOffset grantFrom, DateTimeOffset grantTo) = ReplayPlan.GrantWindow(From, From.AddSeconds(60), Preroll);

        Assert.Equal(From - Preroll - StreamOffsets.GrantPadding, grantFrom);
        Assert.Equal(From.AddSeconds(60) + StreamOffsets.GrantPadding, grantTo);
        Assert.Equal(StreamOffsets.MaxLag + StreamOffsets.Unmeasured, StreamOffsets.GrantPadding);
    }

    [Fact]
    public void Sub_is_chosen_when_it_covers_the_span()
    {
        Assert.Equal(ReplayPlan.Sub, ReplayPlan.ChooseStream(ReplayPlan.Auto, subCovers: true, mainCovers: true));
        Assert.Equal(ReplayPlan.Sub, ReplayPlan.ChooseStream(ReplayPlan.Auto, subCovers: true, mainCovers: false));
    }

    [Fact]
    public void Main_scaled_when_sub_was_not_recorded()
    {
        Assert.Equal(ReplayPlan.MainScaled, ReplayPlan.ChooseStream(ReplayPlan.Auto, subCovers: false, mainCovers: true));
        Assert.Equal(ReplayPlan.None, ReplayPlan.ChooseStream(ReplayPlan.Auto, subCovers: false, mainCovers: false));
    }

    [Fact]
    public void Main_full_only_when_asked()
    {
        Assert.Equal(ReplayPlan.MainFull, ReplayPlan.ChooseStream(ReplayPlan.MainFull, subCovers: true, mainCovers: true));
        Assert.Equal(ReplayPlan.None, ReplayPlan.ChooseStream(ReplayPlan.MainFull, subCovers: true, mainCovers: false));
        Assert.NotEqual(ReplayPlan.MainFull, ReplayPlan.ChooseStream(ReplayPlan.Auto, subCovers: false, mainCovers: true));
        Assert.True(ReplayPlan.IsKnownAsk(ReplayPlan.Auto));
        Assert.True(ReplayPlan.IsKnownAsk(ReplayPlan.MainFull));
        Assert.False(ReplayPlan.IsKnownAsk(ReplayPlan.MainScaled));
        Assert.False(ReplayPlan.IsKnownAsk("Main_Full"));
    }

    [Theory]
    [InlineData(SettingPaths.DetectionMinScore)]
    [InlineData(SettingPaths.DetectionMinBoxHeight)]
    [InlineData(SettingPaths.MotionSensitivity)]
    [InlineData(SettingPaths.DetectionRateFps)]
    [InlineData(SettingPaths.DetectionLabels)]
    public void Tried_values_outside_their_ranges_are_refused_by_the_validator(string path)
    {
        ReplayValues bad = path switch
        {
            SettingPaths.DetectionMinScore => Tried with { MinScore = SettingLimits.MaxDetectionScore + 0.01 },
            SettingPaths.DetectionMinBoxHeight => Tried with { MinBoxHeight = SettingLimits.MaxBoxHeightPercent + 1 },
            SettingPaths.MotionSensitivity => Tried with { MotionSensitivity = SettingLimits.MinMotionSensitivity - 1 },
            SettingPaths.DetectionRateFps => Tried with { RateFps = SettingLimits.MaxDetectionRateFps + 1 },
            _ => Tried with { Labels = ["dragon"] },
        };

        Assert.Empty(ReplayPlan.Validate(Tried));
        Assert.Contains(ReplayPlan.Validate(bad), problem => problem.Path.StartsWith(path, StringComparison.Ordinal));
    }

    [Fact]
    public void Tried_values_are_laid_over_the_camera_and_keep_its_other_overrides()
    {
        var global = new SettingsLayer { DetectionKeepWeak = false, DetectionMinScore = 0.4 };
        var camera = new SettingsLayer { DetectionWake = [DetectorWake.CameraEvents], DetectionMinScore = 0.7, DetectionRateFps = 2 };

        (SettingsLayer triedGlobal, SettingsLayer triedCamera) = ReplayPlan.Apply(global, camera, Tried);
        EffectiveSettings settings = SettingsResolver.Resolve(Defaults, triedGlobal, triedCamera).Settings;

        Assert.Equal(Tried.MinScore, settings.DetectionMinScore);
        Assert.Equal(Tried.MinBoxHeight, settings.DetectionMinBoxHeight);
        Assert.Equal(Tried.MotionSensitivity, settings.MotionSensitivity);
        Assert.Equal(Tried.RateFps, settings.DetectionRateFps);
        Assert.Equal(Tried.Labels, settings.DetectionLabels);
        Assert.True(settings.DetectionKeepWeak);
        Assert.Equal([DetectorWake.CameraEvents], settings.DetectionWake);
        Assert.Empty(SettingsValidator.Validate(triedGlobal, SettingLayer.Global));
        Assert.Empty(SettingsValidator.Validate(triedCamera, SettingLayer.Camera));
    }

    [Fact]
    public void Values_not_tried_leave_the_settings_as_they_are()
    {
        var global = new SettingsLayer { DetectionKeepWeak = true };
        var camera = new SettingsLayer { DetectionMinScore = 0.7 };

        (SettingsLayer triedGlobal, SettingsLayer triedCamera) = ReplayPlan.Apply(global, camera, ReplayValues.None);

        Assert.Equal(global, triedGlobal);
        Assert.Equal(camera, triedCamera);
        Assert.False(ReplayValues.None.AnyTried);
        Assert.True(Tried.AnyTried);
        Assert.Equal(new SettingsLayer(), ReplayPlan.Apply(global, null, ReplayValues.None).Camera);
    }

    [Fact]
    public void Events_are_pulled_from_before_the_preroll_by_the_longest_event_and_one_window()
    {
        TimeSpan maxDuration = TimeSpan.FromMinutes(10);

        Assert.Equal(
            CameraWakeSchedule.EventsFrom(From - Preroll, maxDuration),
            ReplayPlan.EventsFrom(From, Preroll, maxDuration));
    }

    [Fact]
    public void An_event_renewing_inside_the_preroll_wakes_the_replay()
    {
        TimeSpan maxDuration = TimeSpan.FromMinutes(10);
        DateTimeOffset started = From - TimeSpan.FromMinutes(3);
        var open = new BoxEvent("e1", CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate", EventSeverity.Info, started, null,
            "Motion", new Dictionary<string, string>());

        Assert.True(started >= ReplayPlan.EventsFrom(From, Preroll, maxDuration));
        IReadOnlyList<(DateTimeOffset At, DateTimeOffset Until)> wakes =
            ReplayPlan.Wakes([open], [DetectorWake.CameraEvents], maxDuration, From, From.AddSeconds(10), Preroll);

        Assert.Equal(From - TimeSpan.FromSeconds(10), wakes[0].At);
        Assert.Contains(wakes, wake => wake.At >= From - Preroll && wake.At < From);
    }

    private static ReplayValues Tried { get; } = new(0.6, 5, 70, 3, [DetectorLabels.Person], true);
}
