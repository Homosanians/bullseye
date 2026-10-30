namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>Why a stream session ended.</summary>
public enum RtspEndReason
{
    /// <summary>The caller cancelled.</summary>
    Canceled,

    /// <summary>The camera went silent: no packet for the configured time.</summary>
    Timeout,

    /// <summary>
    /// The camera rejected the user name or password, or asked for one and none was given.
    /// Retrying would only repeat the wrong login, and many cameras lock an account after a few.
    /// </summary>
    AuthenticationFailed,

    /// <summary>The camera could not be reached, or answered a request with an error status.</summary>
    Refused,

    /// <summary>The camera closed the connection or said goodbye.</summary>
    ClosedByCamera,

    /// <summary>The camera's answer could not be used: no description, or no H.264 or H.265 track.</summary>
    Unusable,

    /// <summary>
    /// One of the caller's own callbacks threw. The stream works; whatever takes its frames does
    /// not, and connecting again would only repeat that, so the receiver stops and reports it.
    /// </summary>
    SinkFailed,

    /// <summary>
    /// The caller asked for a new session (<see cref="RtspStreamReceiver.RestartSession"/>) because what the camera sends no longer
    /// fits the session. The receiver connects again at once, without the wait that follows a failure.
    /// </summary>
    Restarted,

    /// <summary>
    /// A session that only asks for the description (<see cref="RtspDescribeProbe"/>) has it, or the camera answered 551
    /// (it knows no such option). Nothing was set up or played.
    /// </summary>
    Described,
}

/// <summary>
/// How one session ended. <paramref name="VideoFrames"/> is how many access units it
/// delivered; the reconnect backoff starts over after a session that delivered any.
/// <paramref name="Detail"/> is text for the log and never holds a credential.
/// </summary>
public sealed record RtspSessionEnd(RtspEndReason Reason, long VideoFrames, string Detail);
