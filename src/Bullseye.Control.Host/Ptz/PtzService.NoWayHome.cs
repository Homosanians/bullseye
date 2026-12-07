using System.Collections.Concurrent;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Host.Ptz;

/// <summary>
/// A camera with no way home (<see cref="PtzCapabilities.NoWayHome"/>): it can't say where it points and its own home did not pass the test. Bullseye has no
/// home for it: it never goes, sets or returns home, and nothing follows on it. The camera goes home by itself, as set up in its own app, which Bullseye can't
/// see. So once Bullseye moved it, where it points is unknown and its zones pause: until the idle time (<c>ptz.return_home_after</c>) runs out with no
/// further move, when the camera's own return has brought it home, or until a person says it is home sooner ("Resume zones" on Live).
/// </summary>
public sealed partial class PtzService
{
    /// <summary>
    /// The cameras the box moved since they were last home, as the moves went out (<see cref="Report"/>). Only read for a camera with no way home. In memory,
    /// as the home tracker's state is: a restart of the box counts every camera home again.
    /// </summary>
    private readonly ConcurrentDictionary<string, bool> _movedSinceHome = new(StringComparer.Ordinal);

    /// <summary>True when the camera has no way home and the box moved it since it was last home: where it points is unknown.</summary>
    private bool PositionUnknown(string cameraId, PtzCapabilities caps) => caps.NoWayHome && _movedSinceHome.ContainsKey(cameraId);

    /// <summary>True when the camera's position is unknown (<see cref="PtzCapabilitiesView.PositionUnknown"/>).</summary>
    public bool PositionUnknown(string cameraId) =>
        cameras.Find(cameraId) is { } camera && store.Capabilities(cameraId) is { } stored && PositionUnknown(cameraId, Effective(camera, stored));

    /// <summary>True when the camera has no way home, as its stored test found (<see cref="PtzCapabilities.NoWayHome"/>).</summary>
    public bool NoWayHome(string cameraId) =>
        cameras.Find(cameraId) is { } camera && store.Capabilities(cameraId) is { } stored && Effective(camera, stored).NoWayHome;

    /// <summary>
    /// The idle time after which the camera is sent home, or counted home with no way home (<c>ptz.return_home_after</c>); null when nothing happens after
    /// idle: the setting is 0, or its PTZ controls are off and it has a way home. <see cref="PtzIdleHome"/> and the capabilities' countdown both read it.
    /// </summary>
    public TimeSpan? ReturnHomeAfter(string cameraId)
    {
        if (settings is null)
        {
            return null;
        }

        EffectiveSettings resolved = settings.Resolve(cameraId).Settings;
        TimeSpan after = resolved.PtzReturnHomeAfter;
        return after <= TimeSpan.Zero || (!resolved.PtzEnabled && !NoWayHome(cameraId)) ? null : after;
    }

    /// <summary>
    /// How long until Bullseye counts a camera with no way home home again by itself, and its zones resume: its idle time after it was left alone (the end of a
    /// lease still held counts as that moment). Null while its position is known, with no idle time, or when nothing counts it home.
    /// </summary>
    private TimeSpan? ZonesResumeIn(string cameraId, PtzCapabilities caps)
    {
        if (!PositionUnknown(cameraId, caps) || ReturnHomeAfter(cameraId) is not { } after || leases.AloneFrom(cameraId) is not { } alone)
        {
            return null;
        }

        TimeSpan left = alone + after - time.GetUtcNow();
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>
    /// A person with the PTZ permission says the camera is home (Live's "Resume zones"): the box counts it home again and its zones apply. Nothing is sent
    /// to the camera.
    /// </summary>
    public PtzActionResult ConfirmHome(string cameraId)
    {
        _ = Camera(cameraId);
        Report(cameraId, PtzCommandKind.HomeReached, PtzOperation.SetHome, true);
        parking?.Forget(cameraId);
        return new PtzActionResult(true, true, "Bullseye counts the camera as home again. Its zones apply.");
    }

    /// <summary>
    /// The idle time (<c>ptz.return_home_after</c>) ran out with no further move: the camera has gone home by itself, if its own return time matches the
    /// setting. Nothing is sent; the box counts it home and its zones apply again, as after "Resume zones", which stays the way to say so sooner.
    /// </summary>
    private void CountedHomeAfterIdle(string cameraId)
    {
        Report(cameraId, PtzCommandKind.HomeReached, PtzOperation.GoHome, true);
        parking?.Forget(cameraId);
    }

    /// <summary>The refusal of every way home Bullseye has, for a camera with no way home.</summary>
    private static PtzProblemException NoWayHomeProblem() => PtzProblemException.Unsupported(
        "Bullseye has no home for this camera",
        "The camera can't say where it points and its own home did not pass the test. Set its return home in the camera's own app.");
}
