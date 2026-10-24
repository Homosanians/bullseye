using System.Collections.Concurrent;

namespace Bullseye.Control.Host.Audit;

/// <summary>
/// Lets one playback audit row through per user, camera and stream in ten minutes, so that watching a recording
/// (a request for every segment) costs one row and no fsync a segment (decision D18).
/// </summary>
public sealed class ViewAuditThrottle
{
    /// <summary>How long a key's row stands for every view after it.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    private const int PruneAbove = 2_000;

    private readonly ConcurrentDictionary<string, DateTimeOffset> _written = new(StringComparer.Ordinal);

    /// <summary>True when the view is the first of its key, or the first since the key's last row is ten minutes old.</summary>
    public bool ShouldWrite(string userId, string cameraId, string stream, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(userId);
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(stream);
        string key = string.Concat(userId, "|", cameraId, "|", stream);
        bool write = false;
        _written.AddOrUpdate(
            key,
            _ =>
            {
                write = true;
                return now;
            },
            (_, last) =>
            {
                // A clock that went back starts the window again.
                write = now - last >= Window || now < last;
                return write ? now : last;
            });

        if (write && _written.Count > PruneAbove)
        {
            foreach (KeyValuePair<string, DateTimeOffset> pair in _written)
            {
                if (now - pair.Value >= Window)
                {
                    _written.TryRemove(pair);
                }
            }
        }

        return write;
    }
}
