using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Control;

/// <summary><c>recording.audio_retention_days</c> (D18): optional, global with a per-camera override, and never longer than the video.</summary>
public class AudioRetentionSettingsTests
{
    private static readonly EffectiveSettings Defaults = BuiltInDefaults.Settings;

    [Fact]
    public void Unset_by_default_which_is_the_videos_retention()
    {
        Assert.Null(Defaults.AudioRetentionDays);
        Assert.True(SettingsCodec.HasNoValueState(SettingPaths.AudioRetentionDays));
        Assert.Contains(SettingCatalog.All, info => info.Path == SettingPaths.AudioRetentionDays);
    }

    [Fact]
    public void A_camera_may_set_its_own_or_say_it_follows_the_video()
    {
        var global = new SettingsLayer { AudioRetentionDays = 7 };

        Assert.Equal(2, SettingsResolver.Resolve(Defaults, global, new SettingsLayer { AudioRetentionDays = 2 }).Settings.AudioRetentionDays);
        Assert.Null(SettingsResolver.Resolve(Defaults, global, new SettingsLayer { AudioRetentionDays = OptionalValue.Unset<int>() }).Settings.AudioRetentionDays);
        Assert.Equal(7, SettingsResolver.Resolve(Defaults, global, SettingsLayer.Empty).Settings.AudioRetentionDays);
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { AudioRetentionDays = 2 }, SettingLayer.Camera));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Fewer_than_one_day_is_refused_at_the_setting(int days)
    {
        SettingProblem problem = Assert.Single(SettingsValidator.Validate(new SettingsLayer { AudioRetentionDays = days }, SettingLayer.Global));

        Assert.Equal(SettingPaths.AudioRetentionDays, problem.Path);
    }

    [Fact]
    public void Longer_than_the_total_days_is_a_problem_with_tiering_off_that_names_both_sources()
    {
        var global = new SettingsLayer { RetentionStrategy = RetentionStrategy.Days, RetentionTotalDays = 30, RetentionTiered = false };
        var camera = new SettingsLayer { AudioRetentionDays = 31 };

        SettingProblem problem = Assert.Single(SettingsValidator.ValidateResolved(SettingsResolver.Resolve(Defaults, global, camera)));

        Assert.Equal(SettingPaths.AudioRetentionDays, problem.Path);
        Assert.Equal(
            [
                new SettingSource(SettingLayer.Camera, SettingPaths.AudioRetentionDays),
                new SettingSource(SettingLayer.Global, SettingPaths.RetentionTotalDays),
            ],
            problem.Sources);
        Assert.DoesNotContain("31", problem.Message, StringComparison.Ordinal);
        Assert.Empty(SettingsValidator.ValidateResolved(SettingsResolver.Resolve(Defaults, global, new SettingsLayer { AudioRetentionDays = 30 })));
    }

    [Fact]
    public void Under_the_space_strategy_only_a_set_age_limit_bounds_it()
    {
        var global = new SettingsLayer { RetentionStrategy = RetentionStrategy.Space, RetentionTotalDays = 30 };

        Assert.Empty(SettingsValidator.ValidateResolved(SettingsResolver.Resolve(Defaults, global, new SettingsLayer { AudioRetentionDays = 60 })));

        SettingProblem problem = Assert.Single(SettingsValidator.ValidateResolved(SettingsResolver.Resolve(Defaults, global with { RetentionMaxDays = 20 }, new SettingsLayer { AudioRetentionDays = 21 })));
        Assert.Equal(SettingPaths.AudioRetentionDays, problem.Path);
    }

    [Fact]
    public void A_change_applies_live_at_the_next_retention_pass()
    {
        SettingChange change = Assert.Single(SettingsComparison.Compare(Defaults, Defaults with { AudioRetentionDays = 3 }));

        Assert.Equal(SettingPaths.AudioRetentionDays, change.Path);
    }
}
