using Bullseye.Control.Onvif;

namespace Bullseye.Tools.CameraProbe;

/// <summary>
/// What a camera said about its events: whether it has an events service and takes a PullPoint, the topics it says it can send
/// (names only), and the notifications that came in while the probe listened. All of it is the camera's text, to be cleaned before
/// it is printed.
/// </summary>
public sealed record EventsReading(
    bool HasEventsService,
    bool PullPointAccepted,
    IReadOnlyList<AdvertisedTopic> Advertised,
    IReadOnlyList<CameraNotification> Seen);

/// <summary>One camera, logged in to, for <c>cameraprobe events</c>.</summary>
public interface IEventsSession : IDisposable
{
    /// <summary>Reads the camera's clock, logs in and reads who the camera says it is.</summary>
    Task<DeviceInformation> LogInAsync(CancellationToken cancellation);

    /// <summary>Finds the events service, lists its topics, opens a PullPoint and listens on it for <paramref name="listenFor"/>.</summary>
    Task<EventsReading> ReadEventsAsync(TimeSpan listenFor, CancellationToken cancellation);
}
