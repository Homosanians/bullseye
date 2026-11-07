using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// The effective pre-roll and post-roll of each camera, in milliseconds, read once from one snapshot of the settings for a page of
/// results: the clip window the event player shows round a search result or a feed row. None for an event of no camera.
/// </summary>
internal sealed class CameraRolls(StoredSettings stored)
{
    private readonly Dictionary<string, (long Pre, long Post)> _rolls = new(StringComparer.Ordinal);

    public (long Pre, long Post)? Of(string? cameraId)
    {
        if (cameraId is null)
        {
            return null;
        }

        if (!_rolls.TryGetValue(cameraId, out (long Pre, long Post) rolls))
        {
            EffectiveSettings own = stored.Resolve(cameraId).Settings;
            rolls = ((long)own.PreRoll.TotalMilliseconds, (long)own.PostRoll.TotalMilliseconds);
            _rolls[cameraId] = rolls;
        }

        return rolls;
    }
}
