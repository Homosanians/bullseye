using System.Collections.Concurrent;
using Bullseye.Control.Domain.Ptz;

namespace Bullseye.Control.Host.Ptz;

/// <summary>
/// A camera with no way home (<see cref="PtzCapabilities.NoWayHome"/>): it can't say where it points and its own home did not pass the test. Bullseye has no
/// home for it: it never goes, sets or returns home, and nothing follows on it. The camera goes home by itself, as set up in its own app, which Bullseye can't
/// see. So once Bullseye moved it, where it points is unknown and its zones pause: until the idle time (<c>ptz.return_home_after</c>, or
/// <see cref="PtzIdleHome.CountedHomeFallback"/> when that is 0) runs out with no further move, when the camera's own return has brought it home.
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

    /// <summary>
    /// True when Bullseye can only count the camera home, never send it: it has no way home, or it was switched off away and its way home failed. After
    /// its idle time (<see cref="PtzIdleHome.ReturnHomeAfter"/>) it is counted home, so its zones are never paused for good.
    /// </summary>
    public bool OnlyCountedHome(string cameraId) => NoWayHome(cameraId) || parking?.Unknown(cameraId) == true;

    /// <summary>True when the camera has no way home, as its stored test found (<see cref="PtzCapabilities.NoWayHome"/>).</summary>
    public bool NoWayHome(string cameraId) =>
        cameras.Find(cameraId) is { } camera && store.Capabilities(cameraId) is { } stored && Effective(camera, stored).NoWayHome;

    /// <summary>
    /// How long until Bullseye counts a camera whose position is unknown home again by itself (no way home, or switched off away and its way home failed),
    /// and its zones resume: its idle time after it was left alone (the end of a
    /// lease still held counts as that moment), by <see cref="PtzIdleHome.ReturnHomeAfter"/>'s rule (five minutes with no idle time set). Null while its
    /// position is known, when nothing counts it home, or for a service built without settings (which then says nothing rather than guess).
    /// </summary>
    private TimeSpan? ZonesResumeIn(string cameraId, PtzCapabilities caps)
    {
        bool parked = parking?.Unknown(cameraId) == true;
        if (!(PositionUnknown(cameraId, caps) || parked) || settings?.Resolve(cameraId).Settings is not { } resolved)
        {
            return null;
        }

        if (PtzIdleHome.ReturnHomeAfter(resolved.PtzReturnHomeAfter, resolved.PtzEnabled, caps.NoWayHome || parked) is not { } after || leases.AloneFrom(cameraId) is not { } alone)
        {
            return null;
        }

        TimeSpan left = alone + after - time.GetUtcNow();
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>
    /// The idle time (<c>ptz.return_home_after</c>) ran out with no further move: the camera has gone home by itself, if its own return time matches the
    /// setting. Nothing is sent; the box counts it home and its zones apply again.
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
