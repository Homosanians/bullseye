namespace Bullseye.Media.Domain;

/// <summary>
/// Extends 32-bit RTP timestamps to 64 bits. At 90 kHz the 32-bit value wraps about
/// every 13.3 hours, so a stream that runs for a day crosses the wrap at least once.
/// One instance per track of one stream, used from one thread at a time.
/// </summary>
public sealed class RtpTimestampUnwrapper
{
    private bool _started;
    private uint _last;
    private long _extended;

    /// <summary>
    /// Returns the extended timestamp. Each step is taken as the shortest signed distance
    /// from the previous value, so a wrap moves forward and a reordered frame moves back.
    /// </summary>
    public long Unwrap(uint rtpTimestamp)
    {
        if (!_started)
        {
            _started = true;
            _last = rtpTimestamp;
            _extended = rtpTimestamp;
            return _extended;
        }

        int delta = unchecked((int)(rtpTimestamp - _last));
        _extended += delta;
        _last = rtpTimestamp;
        return _extended;
    }
}
