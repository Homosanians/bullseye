using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Autotrack;

/// <summary>
/// Autotrack's return point as a use of a preset (spec rule 6, 1k): the preset a camera's <c>autotrack.return_preset</c> names is not deleted or overwritten
/// unawares. An unset return point is the camera's home, which is listed as a use already.
/// </summary>
public sealed class AutotrackPresetUsers(SettingsStore settings) : IPtzPresetUsers
{
    public IReadOnlyList<PtzPresetUse> UsesOf(string cameraId, string presetKey)
    {
        string? returnPreset = settings.Resolve(cameraId).Settings.AutotrackReturnPreset;
        return string.Equals(returnPreset, presetKey, StringComparison.Ordinal)
            ? [new PtzPresetUse("autotrack-return", "Autotrack brings the camera back here when a followed target is lost or a follow ends.")]
            : [];
    }
}
