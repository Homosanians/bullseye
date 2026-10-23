using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Control;

/// <summary>The settings of the retention strategy: the strategy, the share of space for the main stream, and the cap on age.</summary>
public class RetentionStrategySettingsTests
{
    [Fact]
    public void The_defaults_are_the_automatic_strategy_thirty_percent_for_the_main_stream_and_no_cap()
    {
        EffectiveSettings defaults = BuiltInDefaults.Settings;

        Assert.Equal(RetentionStrategy.Space, defaults.RetentionStrategy);
        Assert.Equal(30, defaults.RetentionHighQualityShare);
        Assert.Null(defaults.RetentionMaxDays);
    }

    [Fact]
    public void Equal_time_and_a_split_by_time_are_the_defaults()
    {
        Assert.Equal(RetentionCameraSharing.EqualTime, BuiltInDefaults.Settings.RetentionCameraSharing);
        Assert.Equal(RetentionQualitySplit.Time, BuiltInDefaults.Settings.RetentionQualitySplit);
    }

    [Fact]
    public void The_sharing_is_global_only_and_the_split_is_global_and_per_camera()
    {
        var sharing = new SettingsLayer { RetentionCameraSharing = RetentionCameraSharing.EqualSpace };
        var split = new SettingsLayer { RetentionQualitySplit = RetentionQualitySplit.Space };

        Assert.Empty(SettingsValidator.Validate(sharing, SettingLayer.Global));
        Assert.NotEmpty(SettingsValidator.Validate(sharing, SettingLayer.Camera));
        Assert.Empty(SettingsValidator.Validate(split, SettingLayer.Global));
        Assert.Empty(SettingsValidator.Validate(split, SettingLayer.Camera));
    }

    [Fact]
    public void An_unknown_sharing_or_split_is_refused()
    {
        Assert.Single(SettingsValidator.Validate(new SettingsLayer { RetentionCameraSharing = (RetentionCameraSharing)9 }, SettingLayer.Global));
        Assert.Single(SettingsValidator.Validate(new SettingsLayer { RetentionQualitySplit = (RetentionQualitySplit)9 }, SettingLayer.Global));
    }

    [Fact]
    public void The_sharing_and_the_split_are_written_by_name_and_read_back()
    {
        var layer = new SettingsLayer { RetentionCameraSharing = RetentionCameraSharing.EqualSpace, RetentionQualitySplit = RetentionQualitySplit.Space };

        string json = SettingsCodec.ToJson(layer);
        var problems = new List<SettingProblem>();
        SettingsLayer back = SettingsCodec.Parse(json, problems);

        Assert.Contains("\"retention.camera_sharing\":\"equal_space\"", json, StringComparison.Ordinal);
        Assert.Contains("\"retention.quality_split\":\"space\"", json, StringComparison.Ordinal);
        Assert.Equal((RetentionCameraSharing.EqualSpace, RetentionQualitySplit.Space), (back.RetentionCameraSharing, back.RetentionQualitySplit));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(30)]
    [InlineData(90)]
    public void A_share_from_ten_to_ninety_is_valid(int share)
    {
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { RetentionHighQualityShare = share }, SettingLayer.Global));
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { RetentionHighQualityShare = share }, SettingLayer.Camera));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(9)]
    [InlineData(91)]
    [InlineData(100)]
    public void A_share_outside_ten_to_ninety_is_refused_at_the_setting(int share)
    {
        SettingProblem problem = Assert.Single(SettingsValidator.Validate(new SettingsLayer { RetentionHighQualityShare = share }, SettingLayer.Global));

        Assert.Equal(SettingPaths.RetentionHighQualityShare, problem.Path);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(365)]
    [InlineData(3650)]
    public void A_cap_from_one_to_3650_days_is_valid_and_so_is_none(int days)
    {
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { RetentionMaxDays = days }, SettingLayer.Global));
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { RetentionMaxDays = OptionalValue.Unset<int>() }, SettingLayer.Camera));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(3651)]
    [InlineData(100_000)]
    public void A_cap_outside_one_to_3650_days_is_refused_at_the_setting(int days)
    {
        SettingProblem problem = Assert.Single(SettingsValidator.Validate(new SettingsLayer { RetentionMaxDays = days }, SettingLayer.Global));

        Assert.Equal(SettingPaths.RetentionMaxDays, problem.Path);
    }

    [Fact]
    public void The_strategy_is_global_only_because_one_disk_has_one_strategy()
    {
        SettingProblem problem = Assert.Single(SettingsValidator.Validate(new SettingsLayer { RetentionStrategy = RetentionStrategy.Days }, SettingLayer.Camera));

        Assert.Equal(SettingPaths.RetentionStrategy, problem.Path);
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { RetentionStrategy = RetentionStrategy.Days }, SettingLayer.Global));
    }

    [Fact]
    public void The_strategy_must_be_one_the_code_knows()
    {
        SettingProblem problem = Assert.Single(SettingsValidator.Validate(new SettingsLayer { RetentionStrategy = (RetentionStrategy)7 }, SettingLayer.Global));

        Assert.Equal(SettingPaths.RetentionStrategy, problem.Path);
    }

    [Fact]
    public void The_share_and_the_cap_may_differ_per_camera_and_the_strategy_is_the_globals()
    {
        var global = new SettingsLayer { RetentionStrategy = RetentionStrategy.Days, RetentionHighQualityShare = 50, RetentionMaxDays = 90 };
        var camera = new SettingsLayer { RetentionHighQualityShare = 80, RetentionMaxDays = OptionalValue.Unset<int>() };

        EffectiveSettings gate = SettingsResolver.Resolve(BuiltInDefaults.Settings, global, camera).Settings;
        EffectiveSettings other = SettingsResolver.Resolve(BuiltInDefaults.Settings, global).Settings;

        Assert.Equal((RetentionStrategy.Days, 80, (int?)null), (gate.RetentionStrategy, gate.RetentionHighQualityShare, gate.RetentionMaxDays));
        Assert.Equal((RetentionStrategy.Days, 50, (int?)90), (other.RetentionStrategy, other.RetentionHighQualityShare, other.RetentionMaxDays));
    }

    [Fact]
    public void The_days_settings_are_kept_whatever_the_strategy()
    {
        var global = new SettingsLayer { RetentionStrategy = RetentionStrategy.Space, RetentionTotalDays = 14, RetentionTiered = true, RetentionHighQualityDays = 7 };

        EffectiveSettings settings = SettingsResolver.Resolve(BuiltInDefaults.Settings, global).Settings;

        Assert.Equal((14, true, 7), (settings.RetentionTotalDays, settings.RetentionTiered, settings.RetentionHighQualityDays));
    }

    [Fact]
    public void The_strategy_and_the_share_and_the_cap_are_written_and_read_by_the_names_of_the_catalog()
    {
        var layer = new SettingsLayer { RetentionStrategy = RetentionStrategy.Days, RetentionHighQualityShare = 45, RetentionMaxDays = 120 };

        string json = SettingsCodec.ToJson(layer);
        var problems = new List<SettingProblem>();
        SettingsLayer back = SettingsCodec.Parse(json, problems);

        Assert.Empty(problems);
        Assert.Contains("\"retention.strategy\":\"days\"", json, StringComparison.Ordinal);
        Assert.Contains("\"retention.high_quality_share\":45", json, StringComparison.Ordinal);
        Assert.Contains("\"retention.max_days\":120", json, StringComparison.Ordinal);
        Assert.Equal((RetentionStrategy.Days, 45), (back.RetentionStrategy, back.RetentionHighQualityShare));
        Assert.Equal(120, back.RetentionMaxDays?.Value);
    }
}
