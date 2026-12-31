using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Integration;

/// <summary>
/// How much programs may ask for: the settings <c>api.requests_per_minute</c> and <c>api.streams_per_token</c>, for each token, and
/// <c>api.images_at_once</c>, for all of them together.
/// </summary>
public sealed record ProgramLimits(int RequestsPerMinute, int ImagesAtOnce, int StreamsPerToken)
{
    /// <summary>
    /// A cheap reader of the limits: every request of a program is held to them, and resolving the settings reads the whole layer, so the
    /// values are kept with the generation of the settings they are of, and read again once that has moved on.
    /// </summary>
    public static Func<ProgramLimits> Follow(SettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Kept kept = Read(settings);
        return () =>
        {
            Kept known = Volatile.Read(ref kept);
            if (known.Generation != settings.Generation)
            {
                known = Read(settings);
                Volatile.Write(ref kept, known);
            }

            return known.Limits;
        };
    }

    private static Kept Read(SettingsStore settings)
    {
        // Taken before the values: a save in between leaves them with an older number, and they are read once more.
        long generation = settings.Generation;
        EffectiveSettings global = settings.ResolveGlobal().Settings;
        return new Kept(generation, new ProgramLimits(global.ApiRequestsPerMinute, global.ApiImagesAtOnce, global.ApiStreamsPerToken));
    }

    private sealed record Kept(long Generation, ProgramLimits Limits);
}
