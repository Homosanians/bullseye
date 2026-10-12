namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>When to send the request that keeps a camera from timing the session out.</summary>
public static class KeepAlive
{
    private static readonly TimeSpan Fastest = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Half the session timeout the camera announced, so one lost request is survivable,
    /// but never longer than <paramref name="longest"/> and never faster than once a second.
    /// A camera that announced no timeout (zero) gets <paramref name="longest"/>.
    /// </summary>
    public static TimeSpan IntervalFor(TimeSpan longest, int sessionTimeoutSeconds)
    {
        if (sessionTimeoutSeconds <= 0)
        {
            return longest;
        }

        TimeSpan half = TimeSpan.FromSeconds(sessionTimeoutSeconds / 2.0);
        if (half < Fastest)
        {
            half = Fastest;
        }

        return half < longest ? half : longest;
    }
}
