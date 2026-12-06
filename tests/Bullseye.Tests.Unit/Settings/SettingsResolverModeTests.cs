using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Store;

namespace Bullseye.Tests.Unit.Settings;

/// <summary>
/// The mode layer of <c>autotrack.enabled</c>: read only by automatic follows, it wins over the global and the camera values. The
/// settings that are edited and shown resolve without it.
/// </summary>
public sealed class SettingsResolverModeTests
{
    private static readonly PtzCapabilities Tested = new() { CanMove = true, CanReportPosition = true, HomeWorks = true, TestedAt = DateTimeOffset.UnixEpoch };

    /// <summary>Tested: nothing read back, no working home. Bullseye has no way to bring it home, so it never follows.</summary>
    private static readonly PtzCapabilities NoWayHome = new() { CanMove = true, TestedAt = DateTimeOffset.UnixEpoch };

    private static StoredSettings Stored(SettingsLayer global, SettingsLayer? camera = null) => new(
        global,
        camera is null ? new Dictionary<string, SettingsLayer>() : new Dictionary<string, SettingsLayer> { ["gate"] = camera },
        [],
        new Dictionary<string, long>());

    private static bool Automatic(StoredSettings stored, SettingsLayer? mode, PtzCapabilities? capabilities) =>
        AutotrackDefault.Automatic(stored.Resolve("gate"), stored.Resolve("gate", mode), capabilities);

    [Fact]
    public void ModeBeatsCamera()
    {
        StoredSettings stored = Stored(new SettingsLayer { AutotrackEnabled = true }, new SettingsLayer { AutotrackEnabled = true });
        var home = new SettingsLayer { AutotrackEnabled = false };

        ResolvedSettings active = stored.Resolve("gate", home);

        Assert.False(active.Settings.AutotrackEnabled);
        Assert.Equal(SettingLayer.Mode, active.Sources[SettingPaths.AutotrackEnabled].Layer);
        Assert.False(Automatic(stored, home, Tested));

        // On in a mode turns on a camera that is off globally: the mode's value is what an automatic follow reads.
        StoredSettings off = Stored(new SettingsLayer { AutotrackEnabled = false });
        Assert.True(Automatic(off, new SettingsLayer { AutotrackEnabled = true }, Tested));
    }

    [Fact]
    public void NoModeValueChangesNothing()
    {
        StoredSettings stored = Stored(new SettingsLayer { AutotrackEnabled = true }, new SettingsLayer { AutotrackEnabled = false });

        // The first run: no layer stored for the mode, or one with nothing in it.
        foreach (SettingsLayer? mode in new[] { null, SettingsLayer.Empty })
        {
            ResolvedSettings active = stored.Resolve("gate", mode);
            ResolvedSettings own = stored.Resolve("gate");

            // Every value from the same layer, and those that a mode may set the same.
            Assert.Equal(own.Sources.OrderBy(pair => pair.Key, StringComparer.Ordinal), active.Sources.OrderBy(pair => pair.Key, StringComparer.Ordinal));
            Assert.Equal(own.Settings.AutotrackEnabled, active.Settings.AutotrackEnabled);
            Assert.Equal(own.Settings.Mode, active.Settings.Mode);
            Assert.Equal(SettingLayer.Camera, active.Sources[SettingPaths.AutotrackEnabled].Layer);
            Assert.False(Automatic(stored, mode, Tested));
        }
    }

    [Fact]
    public void A_camera_with_no_way_home_never_follows_whatever_switches_it_on()
    {
        var on = new SettingsLayer { AutotrackEnabled = true };

        // On globally, on the camera's own layer (a value the old experimental autotrack left), and in Away: none of them makes it follow.
        foreach (StoredSettings stored in new[] { Stored(on), Stored(SettingsLayer.Empty, on), Stored(on, on) })
        {
            Assert.False(Automatic(stored, null, NoWayHome));
            Assert.False(Automatic(stored, on, NoWayHome));
            Assert.False(AutotrackDefault.Enabled(stored.Resolve("gate"), NoWayHome));
        }
    }

    [Fact]
    public void A_camera_that_reports_where_it_points_or_whose_home_works_follows_by_the_switches_as_before()
    {
        var on = new SettingsLayer { AutotrackEnabled = true };
        PtzCapabilities homeOnly = new() { CanMove = true, HomeWorks = true, TestedAt = DateTimeOffset.UnixEpoch };
        PtzCapabilities positionOnly = new() { CanMove = true, CanReportPosition = true, TestedAt = DateTimeOffset.UnixEpoch };

        foreach (PtzCapabilities? capabilities in new[] { Tested, homeOnly, positionOnly, PtzCapabilities.Untested, null })
        {
            Assert.True(AutotrackDefault.Enabled(Stored(on).Resolve("gate"), capabilities));
            Assert.True(Automatic(Stored(on), null, capabilities));
            Assert.False(Automatic(Stored(on), new SettingsLayer { AutotrackEnabled = false }, capabilities));
        }
    }

    [Fact]
    public void Only_autotrack_enabled_and_the_recording_mode_take_the_mode_level()
    {
        Assert.True(SettingCatalog.AutotrackEnabled.AllowedAt(SettingLayer.Mode));
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { AutotrackEnabled = false }, SettingLayer.Mode));
        Assert.Contains("click on the picture follows in every mode", SettingCatalog.AutotrackEnabled.Description, StringComparison.Ordinal);
    }
}
