using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Domain.Modules;

/// <summary>The effective settings a module's state is read from: the global layer's, and each camera's.</summary>
public interface ISettingsView
{
    /// <summary>The settings of the global layer over the defaults.</summary>
    EffectiveSettings GlobalSettings();

    /// <summary>One camera's settings: the defaults, the global layer and its own overrides.</summary>
    EffectiveSettings CameraSettings(string cameraId);
}

/// <summary>
/// Whether a module is on (D2). A module is on where its switch is on; "on" for the UI is on globally or for any camera.
/// Reads the switch by its path, so no module needs code here.
/// </summary>
public static class ModuleState
{
    /// <summary>True when the module's switch is on globally or, for a per-camera switch, on for at least one of the cameras.</summary>
    public static bool IsOn(ModuleManifest m, ISettingsView s, IEnumerable<string> cameraIds)
    {
        ArgumentNullException.ThrowIfNull(m);
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(cameraIds);
        return SwitchedOn(m, s.GlobalSettings()) || OnCameras(m, s, cameraIds).Count > 0;
    }

    /// <summary>The cameras the module is on for, in the order given; none for a switch that is global only.</summary>
    public static IReadOnlyList<string> OnCameras(ModuleManifest m, ISettingsView s, IEnumerable<string> cameraIds)
    {
        ArgumentNullException.ThrowIfNull(m);
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(cameraIds);
        return m.Switch.PerCamera ? [.. cameraIds.Where(id => SwitchedOn(m, s.CameraSettings(id)))] : [];
    }

    /// <summary>True when the module's switch is on in these effective settings (a camera's, which hold the global layer too).</summary>
    public static bool IsOnIn(ModuleManifest m, EffectiveSettings settings)
    {
        ArgumentNullException.ThrowIfNull(m);
        ArgumentNullException.ThrowIfNull(settings);
        return SwitchedOn(m, settings);
    }

    private static bool SwitchedOn(ModuleManifest m, EffectiveSettings settings) =>
        SettingsCodec.IsSetting(m.Switch.Setting) && SettingsCodec.ValueOf(settings, m.Switch.Setting) is true;
}
