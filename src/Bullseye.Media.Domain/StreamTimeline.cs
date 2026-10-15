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
/// <para>
/// Drift: a camera's clock is never exactly the server's. When the drift, smoothed over about
/// sixty frames so that network jitter does not count, passes <see cref="DriftDeadband"/>, the
/// anchor is moved toward the clock by at most <see cref="MaxSlew"/> of the stream time that
/// passes, and never further than back to the deadband. The timeline never steps: over any
/// stretch of frames, the time handed out differs from the camera's own by less than 0.05 % of
/// that stretch plus one tick. A frame that is newer than every frame before it still gets a
/// later time than every frame before it. A clock further off than the slew can follow keeps
/// drifting; the caller sees it in <see cref="TimelineSample.Drift"/>.
/// </para>
/// <para>
/// Jumps are told from the RTP timestamps alone, so a slew is never taken for a jump and a jump
/// is found the same whether the timeline is slewing or not. A jump or a restart anchors to the
/// clock again and forgets the drift of the stream before it.
/// </para>
/// <para>
/// Arithmetic: whole 90 kHz ticks throughout. The smoothed drift is kept in sixty-fourths of a
/// tick and the slew that is owed in millionths, so nothing is rounded away from one frame to the
/// next and nothing accumulates. Between two jumps the anchor stays where it is; a stream that
/// never jumps can run for thirty-six years before the multiplication in <see cref="Map"/> overflows.
/// </para>
/// <para>Threading: one instance per track of one stream, used from one thread at a time.</para>
/// </summary>
public sealed class StreamTimeline
{
    /// <summary>The smoothed drift that is tolerated before the timeline starts to follow the clock.</summary>
    public static readonly TimeSpan DriftDeadband = TimeSpan.FromMilliseconds(200);

    /// <summary>The most the timeline is slewed, as a share of the stream time that passes: 500 parts per million.</summary>
    public const double MaxSlew = SlewPartsPerMillion / 1_000_000.0;

    private const long SlewPartsPerMillion = 500;
    private const long Million = 1_000_000;

    /// <summary>The weight of one frame in the smoothed drift is one part in this many.</summary>
    private const long SmoothingFrames = 64;

    private static readonly long DeadbandTicks = DriftDeadband.Ticks * 9 / 1000;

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

    // The drift, smoothed, in ticks times SmoothingFrames; positive when the timeline is ahead of the clock.
    private long _smoothedDrift;

    // The slew that the stream time passed so far has paid for and that is not applied yet, in millionths of a tick.
    private long _slewOwed;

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

    /// <summary>
    /// The time a frame with this timestamp would be given now, without mapping it: no anchor
    /// moves, no drift is learnt, nothing is remembered. Null before the first packet, and after
    /// <see cref="Restart"/> until the new session's first packet is mapped. It relates an RTCP
    /// sender report, which names a timestamp and the camera's clock for it, to this timeline.
    /// Same thread as <see cref="Map"/>.
    /// </summary>
    public MediaTime? TimeOf(uint rtpTimestamp)
    {
        if (!_started || _restarted)
        {
            return null;
        }

        // The shortest signed distance from the newest timestamp, as the unwrapper takes it.
        long rtp = _lastRtp + unchecked((int)(rtpTimestamp - (uint)_lastRtp));
        return new MediaTime(_anchorTime.Ticks + ((rtp - _anchorRtp) * MediaTime.ClockRate / _clockRate));
    }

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
            // A reordered frame does not come here: it is mapped with the anchor as it is and corrects nothing.
            mapped = Slew(mapped, now);
            _latest = mapped;
        }

        return new TimelineSample(mapped, Jumped: false, mapped.Since(now));
    }

    /// <summary>
    /// Takes the newest time into the smoothed drift and, when that is outside the deadband, moves
    /// the anchor toward the clock. Returns the newest time as corrected. Only the newest time is
    /// ever corrected, by less than its distance from the latest time handed out, so the timeline
    /// stays strictly increasing.
    /// </summary>
    private MediaTime Slew(MediaTime mapped, MediaTime now)
    {
        _smoothedDrift += mapped.Ticks - now.Ticks - (_smoothedDrift / SmoothingFrames);
        long excess = (Math.Abs(_smoothedDrift) / SmoothingFrames) - DeadbandTicks;
        if (excess <= 0)
        {
            _slewOwed = 0;
            return mapped;
        }

        // Whole ticks only; what is left of a tick stays owed for the next frame, and never a whole tick of it.
        long advance = mapped.Ticks - _latest.Ticks;
        long owed = _slewOwed + (advance * SlewPartsPerMillion);
        long whole = Math.Min(owed / Million, Math.Min(excess, advance - 1));
        _slewOwed = Math.Min(owed - (whole * Million), Million - 1);
        if (whole == 0)
        {
            return mapped;
        }

        // Ahead of the clock: hold back. Behind it: push on.
        long correction = _smoothedDrift > 0 ? -whole : whole;
        _anchorTime = new MediaTime(_anchorTime.Ticks + correction);
        _smoothedDrift += correction * SmoothingFrames;
        return new MediaTime(mapped.Ticks + correction);
    }

    private void Anchor(long rtp, MediaTime time)
    {
        _anchorRtp = rtp;
        _anchorTime = time;
        _lastRtp = rtp;
        _latest = time;
        _smoothedDrift = 0;
        _slewOwed = 0;
    }
}
