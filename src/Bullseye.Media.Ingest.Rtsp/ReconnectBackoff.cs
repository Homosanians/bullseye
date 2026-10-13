namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// The waits between reconnect attempts of one stream: the first wait, doubling after
/// every attempt, held at the cap. <see cref="Reset"/> starts the sequence over.
/// </summary>
public sealed class ReconnectBackoff
{
    private readonly TimeSpan _initial;
    private readonly TimeSpan _cap;
    private TimeSpan _next;

    public ReconnectBackoff(TimeSpan initial, TimeSpan cap)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(initial, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(cap, TimeSpan.Zero);
        _cap = cap;
        _initial = initial < cap ? initial : cap;
        _next = _initial;
    }

    /// <summary>The wait before the next attempt.</summary>
    public TimeSpan Next()
    {
        TimeSpan wait = _next;
        _next = wait >= _cap / 2 ? _cap : wait * 2;
        return wait;
    }

    public void Reset() => _next = _initial;
}
