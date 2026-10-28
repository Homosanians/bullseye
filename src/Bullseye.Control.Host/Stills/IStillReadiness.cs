namespace Bullseye.Control.Host.Stills;

/// <summary>
/// Whether a still of a moment can be made now: its segment is closed (not still being written) and holds a keyframe at or
/// before it. A notice asks this before it carries a picture, so that a phone is never handed an address that answers 409.
/// </summary>
public interface IStillReadiness
{
    /// <summary>True when the sub stream's still at <paramref name="atMs"/> can be made now; false for anything else, never an exception.</summary>
    Task<bool> IsReadyAsync(string cameraId, long atMs, CancellationToken cancellation);
}
