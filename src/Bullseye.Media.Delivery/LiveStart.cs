namespace Bullseye.Media.Delivery;

/// <summary>Whether a live viewer waited for a keyframe the camera was asked for, and how that went.</summary>
public enum KeyframeWait
{
    /// <summary>It did not wait: nobody asked the camera, or the cached group was short enough to decode at once.</summary>
    None,

    /// <summary>The keyframe came in time: the viewer starts at it, and the cached group is not sent.</summary>
    Fresh,

    /// <summary>No keyframe came in time: the viewer starts at the cached one, with the frames that came meanwhile.</summary>
    Missed,
}

/// <summary>
/// How a live viewer starts. By default from the stream's cached group of pictures, at once: the
/// newest keyframe and every frame after it, which the browser decodes up to the live moment out
/// of sight. With a long group that is up to a whole group to decode, seconds of video, which is
/// slow beside other streams. When the camera was just asked for a keyframe (ONVIF
/// SetSynchronizationPoint, sent by the control host) and the cached group reaches
/// <see cref="WorthWaitingFrom"/> or more, the viewer waits up to <see cref="Wait"/> for a newer
/// keyframe and starts there, with nothing to decode but that frame; if none comes in time it
/// starts from the cached group as it would have, with the frames that came meanwhile.
/// </summary>
/// <param name="Time">The clock the wait is measured on.</param>
public sealed record LiveStart(TimeProvider Time)
{
    /// <summary>How long a viewer waits for an asked-for keyframe unless told otherwise.</summary>
    public static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(1);

    /// <summary>
    /// A cached group shorter than this is decoded at once: decoding it out of sight costs less than
    /// the wait (about 35 ms per second of 1080p unloaded, Task 41), and a camera with a short group
    /// of pictures sends its next keyframe within the wait anyway, which would be taken for the
    /// asked-for one. Three seconds: cameras with a GOP of 2 s never wait.
    /// </summary>
    public static readonly TimeSpan DefaultWorthWaitingFrom = TimeSpan.FromSeconds(3);

    /// <summary>The camera was asked for a keyframe for this viewer, or for another one a moment ago.</summary>
    public bool KeyframeAsked { get; init; }

    /// <summary>The longest the viewer waits for it.</summary>
    public TimeSpan Wait { get; init; } = DefaultWait;

    /// <summary>The shortest cached group, from its keyframe to its newest frame, that is worth waiting instead of decoding.</summary>
    public TimeSpan WorthWaitingFrom { get; init; } = DefaultWorthWaitingFrom;
}
