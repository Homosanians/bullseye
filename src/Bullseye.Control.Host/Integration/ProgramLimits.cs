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
    /// values are kept and read again after each save.
    /// </summary>
    public static Func<ProgramLimits> Follow(SettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ProgramLimits limits = Read(settings);
        settings.Changed += () => Volatile.Write(ref limits, Read(settings));
        return () => Volatile.Read(ref limits);
    }

    private static ProgramLimits Read(SettingsStore settings)
    {
        EffectiveSettings global = settings.ResolveGlobal().Settings;
        return new ProgramLimits(global.ApiRequestsPerMinute, global.ApiImagesAtOnce, global.ApiStreamsPerToken);
    }
}
