using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Domain.Ptz;

/// <summary>
/// Whether autotrack is on for a camera, by its capabilities. A camera whose autotrack is experimental
/// (<see cref="PtzCapabilities.AutotrackExperimental"/>: steps with no position read back and no working home) does not take autotrack from the global
/// switch: it follows only when the camera's own settings switch it on, which an admin may do. Every other camera keeps <c>autotrack.enabled</c> as resolved.
/// Nothing stored is changed: a camera switched on before stays on.
/// </summary>
public static class AutotrackDefault
{
    public static bool Enabled(ResolvedSettings resolved, PtzCapabilities? capabilities)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        if (capabilities?.AutotrackExperimental != true)
        {
            return resolved.Settings.AutotrackEnabled;
        }

        return resolved.Settings.AutotrackEnabled
            && resolved.Sources.TryGetValue(SettingPaths.AutotrackEnabled, out SettingSource source)
            && source.Layer is SettingLayer.Camera or SettingLayer.Mode;
    }
}
