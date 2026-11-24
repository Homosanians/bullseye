using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Store;

namespace Bullseye.Tests.Unit.Settings;

/// <summary>
/// The mode layer of <c>autotrack.enabled</c> (modes plan, Task 4): read only by automatic follows, it wins over the global and the camera values. The
/// settings that are edited and shown resolve without it.
/// </summary>
public sealed class SettingsResolverModeTests
{
    private static readonly PtzCapabilities Tested = new() { CanMove = true, CanReportPosition = true, HomeWorks = true, TestedAt = DateTimeOffset.UnixEpoch };

    /// <summary>Steps, nothing read back, no working home: autotrack is experimental and follows only when the camera itself is switched on.</summary>
    private static readonly PtzCapabilities Experimental = new() { CanMove = true, TestedAt = DateTimeOffset.UnixEpoch };

    private static StoredSettings Stored(SettingsLayer global, SettingsLayer? camera = null) => new(
        global,
        camera is null ? new Dictionary<string, SettingsLayer>() : new Dictionary<string, SettingsLayer> { ["gate"] = camera },
        [],
        new Dictionary<string, long>());

    private static bool Automatic(StoredSettings stored, SettingsLayer? mode, PtzCapabilities capabilities) =>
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
    public void A_mode_never_switches_on_an_experimental_camera_its_own_layer_leaves_off()
    {
        var on = new SettingsLayer { AutotrackEnabled = true };
        var off = new SettingsLayer { AutotrackEnabled = false };

        // On globally only: an experimental camera does not follow, and Away's on does not change that.
        Assert.False(Automatic(Stored(on), on, Experimental));
        Assert.False(Automatic(Stored(on), null, Experimental));

        // Switched on on the camera itself: it follows, in Away as without a mode; Home's off still bites.
        StoredSettings own = Stored(SettingsLayer.Empty, on);
        Assert.True(Automatic(own, null, Experimental));
        Assert.True(Automatic(own, on, Experimental));
        Assert.False(Automatic(own, off, Experimental));
    }

    [Fact]
    public void Only_autotrack_enabled_and_the_recording_mode_take_the_mode_level()
    {
        Assert.True(SettingCatalog.AutotrackEnabled.AllowedAt(SettingLayer.Mode));
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { AutotrackEnabled = false }, SettingLayer.Mode));
        Assert.Contains("click on the picture follows in every mode", SettingCatalog.AutotrackEnabled.Description, StringComparison.Ordinal);
    }
}
