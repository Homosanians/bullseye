using System.Collections.Concurrent;
using Bullseye.Control.Domain.Ptz;

namespace Bullseye.Control.Host.Ptz;

/// <summary>
/// A camera with no way home (<see cref="PtzCapabilities.NoWayHome"/>): it can't say where it points and its own home did not pass the test. Bullseye has no
/// home for it: it never goes, sets or returns home, and nothing follows on it. The camera goes home by itself, as set up in its own app, which Bullseye can't
/// see. So once Bullseye moved it, where it points is unknown and its zones stay paused until a person says it is home ("Camera is home" on Live).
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
    /// A person with the PTZ permission says the camera is home (Live's "Camera is home"): the box counts it home again and its zones apply. Nothing is sent
    /// to the camera.
    /// </summary>
    public PtzActionResult ConfirmHome(string cameraId)
    {
        _ = Camera(cameraId);
        Report(cameraId, PtzCommandKind.HomeReached, PtzOperation.SetHome, true);
        parking?.Forget(cameraId);
        return new PtzActionResult(true, true, "Bullseye counts the camera as home again. Its zones apply.");
    }

    /// <summary>The refusal of every way home Bullseye has, for a camera with no way home.</summary>
    private static PtzProblemException NoWayHomeProblem() => PtzProblemException.Unsupported(
        "Bullseye has no home for this camera",
        "The camera can't say where it points and its own home did not pass the test. Set its return home in the camera's own app.");
}
