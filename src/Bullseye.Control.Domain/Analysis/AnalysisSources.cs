namespace Bullseye.Control.Domain.Analysis;

/// <summary>
/// The sources of the events our own analysis makes (1d D7). They sit beside <see cref="Events.CameraEventSources"/> and are never
/// merged with a camera's: our person and the camera's person at one moment are two events, two objects and one link. They are not in
/// <see cref="Events.CameraEventSources.All"/>: the camera's event loop ends the open events of those sources, never ours.
/// </summary>
public static class AnalysisSources
{
    /// <summary>Our motion detector: the <c>motion</c> event of a camera (D7).</summary>
    public const string ServerMotion = "server_motion";

    /// <summary>Our object detector: an event per track, whose kind is the track's label.</summary>
    public const string ServerAnalytics = "server_analytics";
}
