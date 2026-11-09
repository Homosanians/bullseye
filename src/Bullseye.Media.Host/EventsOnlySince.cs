using Bullseye.Media.Retention;

namespace Bullseye.Media.Host;

/// <summary>
/// When each camera became Events only (as another recorder does): the hold window cuts only footage recorded from then on, and
/// what was recorded before keeps its retention. The media core records the time itself, when a configuration that turns a camera's hold
/// on takes effect, whether the camera's own mode or the global one it follows did; the control plane resolves the layers and sends the
/// hold alone. The time is kept with the configuration that runs, so it is saved with it and survives a restart.
/// </summary>
public static class EventsOnlySince
{
    /// <summary>
    /// <paramref name="next"/> with every camera's <see cref="CameraRetention.EventsOnlySince"/> set: none without a hold; the one that
    /// runs while its hold was already on (a changed hold keeps it); else its own, as saved; else <paramref name="now"/>, but never before
    /// the end of the newest footage the camera has (<paramref name="newestEnd"/>), so that with a clock behind, footage recorded before
    /// the switch never counts as recorded after it. A camera is matched by id, so Always, Events only, Always, Events only takes the
    /// latest switch, and so does a camera removed and added again. The global retention never holds (<see cref="EventFootageRules.Unconfigured"/>).
    /// </summary>
    public static CoreConfiguration Stamp(CoreConfiguration running, CoreConfiguration next, DateTimeOffset now, Func<string, DateTimeOffset?>? newestEnd = null)
    {
        ArgumentNullException.ThrowIfNull(running);
        ArgumentNullException.ThrowIfNull(next);
        Dictionary<string, CameraRetention> before = [];
        foreach (CoreCamera camera in running.Cameras)
        {
            before.TryAdd(camera.Id, camera.Retention);
        }

        CoreCamera[] cameras = new CoreCamera[next.Cameras.Count];
        bool changed = false;
        for (int i = 0; i < cameras.Length; i++)
        {
            CoreCamera camera = next.Cameras[i];
            CameraRetention stamped = Stamped(before.GetValueOrDefault(camera.Id), camera.Retention, () => Later(now, newestEnd?.Invoke(camera.Id)));
            changed |= !ReferenceEquals(stamped, camera.Retention);
            cameras[i] = ReferenceEquals(stamped, camera.Retention)
                ? camera
                : new CoreCamera(camera.Id, camera.UserName, camera.Password, camera.Streams, stamped) { Talk = camera.Talk };
        }

        // The global retention never holds: it is what the footage of a camera that is not configured ages by.
        CameraRetention global = EventFootageRules.Unconfigured(next.GlobalRetention);
        return !changed && ReferenceEquals(global, next.GlobalRetention) ? next : next with { GlobalRetention = global, Cameras = cameras };
    }

    private static DateTimeOffset Later(DateTimeOffset now, DateTimeOffset? newest) => newest is { } end && end > now ? end : now;

    private static CameraRetention Stamped(CameraRetention? running, CameraRetention next, Func<DateTimeOffset> now)
    {
        DateTimeOffset? since = next.EventsOnlyHold is null
            ? null
            : running is { EventsOnlyHold: not null, EventsOnlySince: { } kept } ? kept
            : next.EventsOnlySince ?? now();
        return since == next.EventsOnlySince ? next : next with { EventsOnlySince = since };
    }
}
