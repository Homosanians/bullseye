using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Domain.Ptz;

/// <summary>
/// Whether autotrack is on for a camera, by its capabilities. A camera with no way home (<see cref="PtzCapabilities.NoWayHome"/>) never follows: Bullseye
/// could not bring it back, nor see where a follow left it. A value of <c>autotrack.enabled</c> stored for it (by any layer) is ignored, never changed. Every
/// other camera keeps <c>autotrack.enabled</c> as resolved.
/// <para>
/// An automatic follow (a filter's, Everything's) passes the settings resolved with the active mode's layer (2026-11-23), which wins over the global and the
/// camera values ("Home: off" bites on a camera switched on); a person's click and every screen pass them resolved without it.
/// </para>
/// </summary>
public static class AutotrackDefault
{
    public static bool Enabled(ResolvedSettings resolved, PtzCapabilities? capabilities)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        return capabilities?.NoWayHome != true && resolved.Settings.AutotrackEnabled;
    }
}
