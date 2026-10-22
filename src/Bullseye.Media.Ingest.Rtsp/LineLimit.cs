namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// Lets one line through per interval and counts the ones it held back, which the next line tells of.
/// Used on the receive thread of one session: not thread-safe, and it never blocks.
/// </summary>
internal struct LineLimit
{
    private long _last;
    private bool _any;
    private long _suppressed;

    /// <summary>Whether <see cref="Passes"/> would let a line through now; counts nothing.</summary>
    public readonly bool WouldPass(TimeProvider time, TimeSpan interval) =>
        !_any || time.GetElapsedTime(_last, time.GetTimestamp()) >= interval;

    public bool Passes(TimeProvider time, TimeSpan interval, out long suppressed)
    {
        long now = time.GetTimestamp();
        if (_any && time.GetElapsedTime(_last, now) < interval)
        {
            _suppressed++;
            suppressed = 0;
            return false;
        }

        _any = true;
        _last = now;
        suppressed = _suppressed;
        _suppressed = 0;
        return true;
    }
}
