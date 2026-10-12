using System.Globalization;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>When to send the request that keeps a camera from timing the session out.</summary>
public static class KeepAlive
{
    /// <summary>What RTSP says a session lasts when the camera names no timeout.</summary>
    public const int DefaultSessionTimeoutSeconds = 60;

    private static readonly TimeSpan Fastest = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Reads the timeout from a Session header such as <c>12345678;timeout=60</c>. Cameras put
    /// spaces around the semicolon and the equals sign, which the library's own reader does not
    /// accept. Returns null when the header names no usable timeout.
    /// </summary>
    public static int? SessionTimeoutSeconds(string? sessionHeader)
    {
        if (string.IsNullOrWhiteSpace(sessionHeader))
        {
            return null;
        }

        foreach (string part in sessionHeader.Split(';').Skip(1))
        {
            string[] pair = part.Split('=', 2);
            if (pair.Length == 2
                && pair[0].Trim().Equals("timeout", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(pair[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int seconds)
                && seconds > 0)
            {
                return seconds;
            }
        }

        return null;
    }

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
