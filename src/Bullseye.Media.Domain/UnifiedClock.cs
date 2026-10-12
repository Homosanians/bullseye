namespace Bullseye.Media.Domain;

/// <summary>
/// The server's monotonic wall clock. It reads the wall clock once, at construction,
/// and advances by the monotonic timer from then on, so an NTP correction or a manual
/// clock change on the box never moves the timeline backward. One instance per process.
/// </summary>
public sealed class UnifiedClock
{
    private readonly TimeProvider _time;
    private readonly DateTimeOffset _startUtc;
    private readonly long _startTimestamp;

    public UnifiedClock(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        _time = time;
        _startUtc = time.GetUtcNow();
        _startTimestamp = time.GetTimestamp();
    }

    public MediaTime Now => MediaTime.FromUtc(_startUtc + _time.GetElapsedTime(_startTimestamp));
}
