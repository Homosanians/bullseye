using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.SystemHealth;

/// <summary>
/// The media core statuses of the last <see cref="SpanMs"/>, at most <see cref="Capacity"/>, oldest dropped first: the system page
/// compares the latest with the oldest to get each stream's frames received, written and dropped by cause over the window. A media core
/// that started again begins its totals from zero, so only statuses of the latest's process count. Not thread-safe: one sampler calls it.
/// </summary>
internal sealed class MediaWindow
{
    /// <summary>How far back the window reaches: the verdicts' 10 minutes.</summary>
    public const long SpanMs = 10 * 60_000;

    /// <summary>The most statuses kept: 10 minutes of 5-second samples.</summary>
    public const int Capacity = 120;

    private readonly Queue<MediaSample> _samples = new();

    /// <summary>
    /// Keeps <paramref name="status"/> (a media core that did not answer keeps nothing) and returns the oldest earlier status of the
    /// window from the same process; null when there is none.
    /// </summary>
    public MediaSample? Add(long unixMs, Wire.StatusReply? status)
    {
        while (_samples.Count > 0 && (_samples.Count >= Capacity || _samples.Peek().UnixMs < unixMs - SpanMs))
        {
            _samples.Dequeue();
        }

        if (status is null)
        {
            return null;
        }

        MediaSample? oldest = _samples.FirstOrDefault(sample => sample.UnixMs < unixMs && sample.Status.StartedUnixMs == status.StartedUnixMs);
        _samples.Enqueue(new MediaSample(unixMs, status));
        return oldest;
    }
}
