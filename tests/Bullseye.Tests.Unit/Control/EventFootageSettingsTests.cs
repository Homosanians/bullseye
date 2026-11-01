using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Control;

/// <summary>The event footage settings of automatic retention: the high-quality minimum and the share of a stream's space.</summary>
public class EventFootageSettingsTests
{
    [Fact]
    public void Event_footage_keeps_its_high_quality_for_a_week_and_holds_at_most_half_by_default()
    {
        Assert.Equal(7, BuiltInDefaults.Settings.RetentionEventHqMinDays);
        Assert.Equal(50, BuiltInDefaults.Settings.RetentionEventShare);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(3650)]
    public void A_minimum_from_zero_to_3650_days_is_valid_globally_and_on_a_camera(int days)
    {
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { RetentionEventHqMinDays = days }, SettingLayer.Global));
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { RetentionEventHqMinDays = days }, SettingLayer.Camera));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3651)]
    public void A_minimum_outside_zero_to_3650_days_is_refused_at_the_setting(int days)
    {
        SettingProblem problem = Assert.Single(SettingsValidator.Validate(new SettingsLayer { RetentionEventHqMinDays = days }, SettingLayer.Global));

        Assert.Equal(SettingPaths.RetentionEventHqMinDays, problem.Path);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(50)]
    [InlineData(90)]
    public void A_share_from_ten_to_ninety_is_valid_globally_and_on_a_camera(int share)
    {
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { RetentionEventShare = share }, SettingLayer.Global));
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { RetentionEventShare = share }, SettingLayer.Camera));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    [InlineData(91)]
    public void A_share_outside_ten_to_ninety_is_refused_at_the_setting(int share)
    {
        SettingProblem problem = Assert.Single(SettingsValidator.Validate(new SettingsLayer { RetentionEventShare = share }, SettingLayer.Global));

        Assert.Equal(SettingPaths.RetentionEventShare, problem.Path);
    }

    [Fact]
    public void A_cameras_own_minimum_and_share_beat_the_global_ones()
    {
        var global = new SettingsLayer { RetentionEventHqMinDays = 14, RetentionEventShare = 30 };
        var camera = new SettingsLayer { RetentionEventHqMinDays = 3 };

        EffectiveSettings resolved = SettingsResolver.Resolve(BuiltInDefaults.Settings, global, camera).Settings;

        Assert.Equal((3, 30), (resolved.RetentionEventHqMinDays, resolved.RetentionEventShare));
    }

    [Fact]
    public void The_minimum_and_the_share_are_written_and_read_by_the_names_of_the_catalog()
    {
        var layer = new SettingsLayer { RetentionEventHqMinDays = 10, RetentionEventShare = 60 };

        string json = SettingsCodec.ToJson(layer);
        SettingsLayer back = SettingsCodec.Parse(json, new List<SettingProblem>());

        Assert.Contains("\"retention.event_hq_min_days\":10", json, StringComparison.Ordinal);
        Assert.Contains("\"retention.event_share\":60", json, StringComparison.Ordinal);
        Assert.Equal((10, 60), (back.RetentionEventHqMinDays, back.RetentionEventShare));
    }
}
