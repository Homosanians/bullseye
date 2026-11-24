using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Domain.Ptz;

/// <summary>
/// Whether autotrack is on for a camera, by its capabilities. A camera whose autotrack is experimental
/// (<see cref="PtzCapabilities.AutotrackExperimental"/>: steps with no position read back and no working home) does not take autotrack from the global
/// switch: it follows only when the camera's own settings switch it on, which an admin may do. Every other camera keeps <c>autotrack.enabled</c> as resolved.
/// Nothing stored is changed: a camera switched on before stays on. Only the camera's own layer counts, as the page reads it (a setting's <c>source</c> is
/// <c>camera</c>).
/// <para>
/// The active mode's layer (modes spec 2026-11-23) is read by automatic follows alone (<see cref="Automatic"/>); a person's click and every screen read
/// <see cref="Enabled"/>, resolved without it.
/// </para>
/// </summary>
public static class AutotrackDefault
{
    /// <summary>
    /// Whether an automatic follow (a filter's, Everything's) may run: <paramref name="active"/> is resolved with the active mode's layer, which wins over
    /// the global and the camera values ("Home: off" bites on a camera switched on). On an experimental camera a mode only switches autotrack off: "Away: on"
    /// never stands in for the camera's own switch, so it follows only where <paramref name="own"/>, resolved without the mode, says so as well.
    /// </summary>
    public static bool Automatic(ResolvedSettings own, ResolvedSettings active, PtzCapabilities? capabilities)
    {
        ArgumentNullException.ThrowIfNull(own);
        ArgumentNullException.ThrowIfNull(active);
        return capabilities?.AutotrackExperimental == true
            ? active.Settings.AutotrackEnabled && Enabled(own, capabilities)
            : active.Settings.AutotrackEnabled;
    }

    public static bool Enabled(ResolvedSettings resolved, PtzCapabilities? capabilities)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        if (capabilities?.AutotrackExperimental != true)
        {
            return resolved.Settings.AutotrackEnabled;
        }

        return resolved.Settings.AutotrackEnabled
            && resolved.Sources.TryGetValue(SettingPaths.AutotrackEnabled, out SettingSource source)
            && source.Layer == SettingLayer.Camera;
    }
}
