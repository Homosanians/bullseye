using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// The event footage settings of the mode (off, days, share), each stream's days, the share of the space, and the
/// quality with its own split.
/// </summary>
public class EventFootageSettingsTests
{
    [Fact]
    public void Event_footage_keeps_its_share_by_default_a_fifth_of_the_space_with_thirty_days_and_both_streams_as_the_camera_splits_them()
    {
        EffectiveSettings defaults = BuiltInDefaults.Settings;

        Assert.Equal(RetentionEventMode.Share, defaults.RetentionEventMode);
        Assert.Equal((30, 30, 20), (defaults.RetentionEventHqDays, defaults.RetentionEventLqDays, defaults.RetentionEventSpacePercent));
        Assert.Equal((RetentionEventQuality.Split, false, 30), (defaults.RetentionEventQuality, defaults.RetentionEventQualityOwn, defaults.RetentionEventHqShare));
    }

    public static TheoryData<SettingsLayer> ValidLayers() => new()
    {
        new SettingsLayer { RetentionEventMode = RetentionEventMode.Off },
        new SettingsLayer { RetentionEventMode = RetentionEventMode.Days, RetentionEventHqDays = 1, RetentionEventLqDays = 3650 },
        new SettingsLayer { RetentionEventMode = RetentionEventMode.Share, RetentionEventSpacePercent = 1 },
        new SettingsLayer { RetentionEventSpacePercent = 90 },
        new SettingsLayer { RetentionEventQuality = RetentionEventQuality.High, RetentionEventQualityOwn = true, RetentionEventHqShare = 10 },
        new SettingsLayer { RetentionEventQuality = RetentionEventQuality.Low, RetentionEventHqShare = 90 },
    };

    [Theory]
    [MemberData(nameof(ValidLayers))]
    public void Values_in_range_are_valid_globally_and_on_a_camera(SettingsLayer layer)
    {
        Assert.Empty(SettingsValidator.Validate(layer, SettingLayer.Global));
        Assert.Empty(SettingsValidator.Validate(layer, SettingLayer.Camera));
    }

    public static TheoryData<SettingsLayer, string> InvalidLayers() => new()
    {
        { new SettingsLayer { RetentionEventMode = (RetentionEventMode)7 }, SettingPaths.RetentionEventMode },
        { new SettingsLayer { RetentionEventHqDays = 0 }, SettingPaths.RetentionEventHqDays },
        { new SettingsLayer { RetentionEventHqDays = 3651 }, SettingPaths.RetentionEventHqDays },
        { new SettingsLayer { RetentionEventLqDays = 0 }, SettingPaths.RetentionEventLqDays },
        { new SettingsLayer { RetentionEventLqDays = 3651 }, SettingPaths.RetentionEventLqDays },
        { new SettingsLayer { RetentionEventSpacePercent = 0 }, SettingPaths.RetentionEventSpacePercent },
        { new SettingsLayer { RetentionEventSpacePercent = 91 }, SettingPaths.RetentionEventSpacePercent },
        { new SettingsLayer { RetentionEventQuality = (RetentionEventQuality)7 }, SettingPaths.RetentionEventQuality },
        { new SettingsLayer { RetentionEventHqShare = 9 }, SettingPaths.RetentionEventHqShare },
        { new SettingsLayer { RetentionEventHqShare = 91 }, SettingPaths.RetentionEventHqShare },
    };

    [Theory]
    [MemberData(nameof(InvalidLayers))]
    public void A_value_out_of_range_is_refused_at_its_setting(SettingsLayer layer, string path)
    {
        SettingProblem problem = Assert.Single(SettingsValidator.Validate(layer, SettingLayer.Global));

        Assert.Equal(path, problem.Path);
    }

    [Fact]
    public void A_mode_never_sets_event_footage_retention()
    {
        var layer = new SettingsLayer { RetentionEventMode = RetentionEventMode.Days, RetentionEventHqDays = 7 };

        Assert.Equal(
            [SettingPaths.RetentionEventHqDays, SettingPaths.RetentionEventMode],
            SettingsValidator.Validate(layer, SettingLayer.Mode).Select(problem => problem.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_cameras_own_values_beat_the_global_ones_one_by_one()
    {
        var global = new SettingsLayer { RetentionEventMode = RetentionEventMode.Share, RetentionEventSpacePercent = 30, RetentionEventQuality = RetentionEventQuality.High };
        var camera = new SettingsLayer { RetentionEventSpacePercent = 10 };

        EffectiveSettings resolved = SettingsResolver.Resolve(BuiltInDefaults.Settings, global, camera).Settings;

        Assert.Equal((RetentionEventMode.Share, 10, RetentionEventQuality.High), (resolved.RetentionEventMode, resolved.RetentionEventSpacePercent, resolved.RetentionEventQuality));
    }

    [Fact]
    public void The_values_are_written_and_read_by_the_names_of_the_catalog()
    {
        var layer = new SettingsLayer
        {
            RetentionEventMode = RetentionEventMode.Days,
            RetentionEventHqDays = 60,
            RetentionEventLqDays = 14,
            RetentionEventSpacePercent = 25,
            RetentionEventQuality = RetentionEventQuality.Low,
            RetentionEventQualityOwn = true,
            RetentionEventHqShare = 70,
        };

        string json = SettingsCodec.ToJson(layer);
        SettingsLayer back = SettingsCodec.Parse(json, new List<SettingProblem>());

        Assert.Equal(
            """{"retention.event_mode":"days","retention.event_hq_days":60,"retention.event_lq_days":14,"retention.event_space_percent":25,"retention.event_quality":"lq","retention.event_quality_own":true,"retention.event_hq_share":70}""",
            json);
        Assert.Equal(layer, back);
    }

    [Theory]
    [InlineData("share", RetentionEventMode.Share)]
    [InlineData("off", RetentionEventMode.Off)]
    public void The_mode_and_the_quality_are_words_on_the_wire(string word, RetentionEventMode mode)
    {
        SettingsLayer read = SettingsCodec.Parse($$"""{"retention.event_mode":"{{word}}","retention.event_quality":"hq"}""", new List<SettingProblem>());

        Assert.Equal((mode, RetentionEventQuality.High), (read.RetentionEventMode, read.RetentionEventQuality));
    }
}
