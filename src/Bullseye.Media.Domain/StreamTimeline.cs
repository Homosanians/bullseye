namespace Bullseye.Media.Domain;

/// <summary>
/// The result of mapping one RTP timestamp. <paramref name="Jumped"/> is true when the
/// stream's own timeline broke (a stall, an encoder restart, a timestamp reset) and the
/// mapping was re-anchored to the clock. <paramref name="Drift"/> is how far the mapped
/// time is ahead of the server clock; negative means behind.
/// </summary>
public readonly record struct TimelineSample(MediaTime Time, bool Jumped, TimeSpan Drift);

/// <summary>
/// Maps one stream's RTP timestamps onto the unified timeline. The first packet is
/// anchored to the server clock; after that, time advances by RTP deltas only, so
/// network jitter does not reach the timeline.
/// </summary>
public sealed class StreamTimeline
{
    private readonly UnifiedClock _clock;
    private readonly int _clockRate;
    private readonly long _maxForwardGap;
    private readonly long _maxReorder;
    private readonly RtpTimestampUnwrapper _unwrapper = new();
    private bool _started;
    private bool _restarted;
    private long _anchorRtp;
    private MediaTime _anchorTime;
    private long _lastRtp;
    private MediaTime _latest;

    /// <param name="clock">The process-wide clock.</param>
    /// <param name="clockRate">RTP clock rate of the stream: 90,000 for video.</param>
    /// <param name="maxForwardGap">A forward step larger than this is a jump. Default 5 s.</param>
    /// <param name="maxReorder">A backward step larger than this is a jump. Default 1 s.</param>
    public StreamTimeline(
        UnifiedClock clock,
        int clockRate = MediaTime.ClockRate,
        TimeSpan? maxForwardGap = null,
        TimeSpan? maxReorder = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(clockRate);
        _clock = clock;
        _clockRate = clockRate;
        _maxForwardGap = (long)((maxForwardGap ?? TimeSpan.FromSeconds(5)).TotalSeconds * clockRate);
        _maxReorder = (long)((maxReorder ?? TimeSpan.FromSeconds(1)).TotalSeconds * clockRate);
    }

    /// <summary>
    /// Tells the timeline that the stream starts over, as it does when the camera is
    /// connected to again: the next timestamp has nothing to do with the ones before it,
    /// however close it happens to be. That timestamp is anchored to the clock like a jump,
    /// never at or before a time already handed out. Before the first packet this does nothing.
    /// </summary>
    public void Restart() => _restarted = _started;

    public TimelineSample Map(uint rtpTimestamp)
    {
        long rtp = _unwrapper.Unwrap(rtpTimestamp);
        MediaTime now = _clock.Now;

        if (!_started)
        {
            _started = true;
            Anchor(rtp, now);
            return new TimelineSample(_latest, Jumped: false, TimeSpan.Zero);
        }

        long step = rtp - _lastRtp;
        if (_restarted || step > _maxForwardGap || step < -_maxReorder)
        {
            _restarted = false;

            // Re-anchor to the clock, but never at or before a time already handed out.
            MediaTime floor = new(_latest.Ticks + 1);
            Anchor(rtp, now > floor ? now : floor);
            return new TimelineSample(_latest, Jumped: true, _latest.Since(now));
        }

        _lastRtp = rtp;
        MediaTime mapped = new(_anchorTime.Ticks + ((rtp - _anchorRtp) * MediaTime.ClockRate / _clockRate));
        if (mapped > _latest)
        {
            _latest = mapped;
        }

        return new TimelineSample(mapped, Jumped: false, mapped.Since(now));
    }

    private void Anchor(long rtp, MediaTime time)
    {
        _anchorRtp = rtp;
        _anchorTime = time;
        _lastRtp = rtp;
        _latest = time;
    }
}
