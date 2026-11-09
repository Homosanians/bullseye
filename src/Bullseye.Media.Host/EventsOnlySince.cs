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
    /// <paramref name="next"/> with every retention's <see cref="CameraRetention.EventsOnlySince"/> set: none without a hold; the one that
    /// runs while its hold was already on (a changed hold keeps it); else its own, as saved; else <paramref name="now"/>. A camera is matched
    /// by id, the global retention with the global one. So Always, Events only, Always, Events only takes the latest switch.
    /// </summary>
    public static CoreConfiguration Stamp(CoreConfiguration running, CoreConfiguration next, DateTimeOffset now)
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
            CameraRetention stamped = Stamped(before.GetValueOrDefault(camera.Id), camera.Retention, now);
            changed |= !ReferenceEquals(stamped, camera.Retention);
            cameras[i] = ReferenceEquals(stamped, camera.Retention)
                ? camera
                : new CoreCamera(camera.Id, camera.UserName, camera.Password, camera.Streams, stamped) { Talk = camera.Talk };
        }

        CameraRetention global = Stamped(running.GlobalRetention, next.GlobalRetention, now);
        return !changed && ReferenceEquals(global, next.GlobalRetention) ? next : next with { GlobalRetention = global, Cameras = cameras };
    }

    private static CameraRetention Stamped(CameraRetention? running, CameraRetention next, DateTimeOffset now)
    {
        DateTimeOffset? since = next.EventsOnlyHold is null
            ? null
            : running is { EventsOnlyHold: not null, EventsOnlySince: { } kept } ? kept
            : next.EventsOnlySince ?? now;
        return since == next.EventsOnlySince ? next : next with { EventsOnlySince = since };
    }
}
