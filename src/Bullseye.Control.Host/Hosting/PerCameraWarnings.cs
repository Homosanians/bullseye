using System.Collections.Concurrent;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// A warning logged at most once per <paramref name="every"/> for each camera: a camera that keeps failing is not logged on every joystick refresh,
/// and its warnings never hide another camera's. Safe from several threads; it holds one entry per camera that has warned.
/// </summary>
internal sealed class PerCameraWarnings(TimeProvider time, TimeSpan every)
{
    private readonly ConcurrentDictionary<string, long> _warned = new(StringComparer.Ordinal);

    /// <summary>True when the camera's warning is due now, and marks it as given: the first time, and again once <c>every</c> has passed since the last.</summary>
    public bool Due(string cameraId)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        long now = time.GetTimestamp();
        while (true)
        {
            if (!_warned.TryGetValue(cameraId, out long last))
            {
                if (_warned.TryAdd(cameraId, now))
                {
                    return true;
                }

                continue;
            }

            if (time.GetElapsedTime(last, now) < every)
            {
                return false;
            }

            if (_warned.TryUpdate(cameraId, now, last))
            {
                return true;
            }
        }
    }
}
