using System.Text.Json;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Autotrack;

/// <summary>Autotrack's settings (1k Task 7): their defaults, their levels and their ranges.</summary>
public class AutotrackSettingsTests
{
    private static EffectiveSettings Defaults => BuiltInDefaults.Settings;

    private static string[] Refused(SettingsLayer layer, SettingLayer level = SettingLayer.Camera) =>
        [.. SettingsValidator.Validate(layer, level).Select(problem => problem.Path)];

    [Fact]
    public void The_defaults_are_the_owners()
    {
        Assert.False(Defaults.AutotrackEnabled);
        Assert.Equal(AutotrackMoveMode.Auto, Defaults.AutotrackMoveMode);
        Assert.Equal(AutotrackFigures.DeadZone, Defaults.AutotrackDeadZone);
        Assert.Equal(TimeSpan.FromSeconds(10), Defaults.AutotrackLostAfter);
        Assert.Equal(TimeSpan.FromSeconds(30), Defaults.AutotrackCooldown);
        Assert.Equal(TimeSpan.FromSeconds(300), Defaults.AutotrackMaxDuration);
        Assert.Null(Defaults.AutotrackReturnPreset);
        Assert.False(Defaults.AutotrackZoom);
    }

    [Fact]
    public void Each_new_key_validates_its_range()
    {
        // Every limit is taken.
        Assert.Empty(Refused(new SettingsLayer
        {
            AutotrackEnabled = true,
            AutotrackMoveMode = AutotrackMoveMode.Continuous,
            AutotrackDeadZone = 0.05,
            AutotrackLostAfter = TimeSpan.FromSeconds(1),
            AutotrackCooldown = TimeSpan.Zero,
            AutotrackMaxDuration = TimeSpan.Zero,
            AutotrackReturnPreset = "pos:porch",
            AutotrackZoom = true,
        }));
        Assert.Empty(Refused(new SettingsLayer
        {
            AutotrackDeadZone = 0.4,
            AutotrackLostAfter = TimeSpan.FromSeconds(60),
            AutotrackCooldown = TimeSpan.FromSeconds(600),
            AutotrackMaxDuration = TimeSpan.FromSeconds(3600),
            AutotrackReturnPreset = "slot:7",
        }));

        // Just past each limit, each is refused on its own path.
        Assert.Equal(
            [
                SettingPaths.AutotrackMoveMode, SettingPaths.AutotrackDeadZone, SettingPaths.AutotrackLostAfter, SettingPaths.AutotrackCooldown,
                SettingPaths.AutotrackMaxDuration, SettingPaths.AutotrackReturnPreset,
            ],
            Refused(new SettingsLayer
            {
                AutotrackMoveMode = (AutotrackMoveMode)9,
                AutotrackDeadZone = 0.049,
                AutotrackLostAfter = TimeSpan.FromSeconds(0.5),
                AutotrackCooldown = TimeSpan.FromSeconds(-1),
                AutotrackMaxDuration = TimeSpan.FromSeconds(3601),
                AutotrackReturnPreset = "porch",
            }));
        Assert.Equal(
            [SettingPaths.AutotrackDeadZone, SettingPaths.AutotrackLostAfter, SettingPaths.AutotrackCooldown, SettingPaths.AutotrackMaxDuration],
            Refused(new SettingsLayer
            {
                AutotrackDeadZone = double.NaN,
                AutotrackLostAfter = TimeSpan.FromSeconds(61),
                AutotrackCooldown = TimeSpan.FromSeconds(601),
                AutotrackMaxDuration = TimeSpan.FromSeconds(-1),
            }));
    }

    [Fact]
    public void The_move_mode_and_the_return_preset_are_set_per_camera_only()
    {
        Assert.Equal(
            [SettingPaths.AutotrackMoveMode, SettingPaths.AutotrackReturnPreset],
            Refused(new SettingsLayer { AutotrackMoveMode = AutotrackMoveMode.Steps, AutotrackReturnPreset = "slot:1" }, SettingLayer.Global));
        Assert.Empty(Refused(new SettingsLayer { AutotrackEnabled = true, AutotrackDeadZone = 0.2, AutotrackZoom = true }, SettingLayer.Global));
    }

    [Fact]
    public void The_move_mode_is_written_by_its_name()
    {
        SettingsLayer layer = SettingsCodec.FromJson("""{"autotrack.move_mode":"continuous","autotrack.return_preset":"slot:3"}""");

        Assert.Equal(AutotrackMoveMode.Continuous, layer.AutotrackMoveMode);
        Assert.Equal("slot:3", layer.AutotrackReturnPreset);
        using JsonDocument written = JsonDocument.Parse(SettingsCodec.ToJson(new SettingsLayer { AutotrackMoveMode = AutotrackMoveMode.Steps }));
        Assert.Equal("steps", written.RootElement.GetProperty("autotrack.move_mode").GetString());
    }

    [Fact]
    public void The_aim_is_head_and_body_by_default_global_with_a_camera_override_and_written_by_its_name()
    {
        Assert.Equal(AutotrackAim.HeadBody, Defaults.AutotrackAim);
        Assert.Equal(AutotrackAim.HeadBody, new AutotrackTuning().Aim);
        Assert.Empty(Refused(new SettingsLayer { AutotrackAim = AutotrackAim.Edges }, SettingLayer.Global));
        Assert.Empty(Refused(new SettingsLayer { AutotrackAim = AutotrackAim.Centre }));
        Assert.Equal([SettingPaths.AutotrackAim], Refused(new SettingsLayer { AutotrackAim = (AutotrackAim)9 }));

        foreach ((string name, AutotrackAim aim) in new[] { ("head_body", AutotrackAim.HeadBody), ("centre", AutotrackAim.Centre), ("edges", AutotrackAim.Edges) })
        {
            SettingsLayer layer = SettingsCodec.FromJson($$"""{"autotrack.aim":"{{name}}"}""");
            Assert.Equal(aim, layer.AutotrackAim);
            using JsonDocument written = JsonDocument.Parse(SettingsCodec.ToJson(layer));
            Assert.Equal(name, written.RootElement.GetProperty("autotrack.aim").GetString());
        }

        EffectiveSettings resolved = SettingsResolver.Resolve(BuiltInDefaults.Settings, new SettingsLayer { AutotrackAim = AutotrackAim.Centre }, new SettingsLayer { AutotrackAim = AutotrackAim.Edges }).Settings;
        Assert.Equal(AutotrackAim.Edges, resolved.AutotrackAim);
    }
}
