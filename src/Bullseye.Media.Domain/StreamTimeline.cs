namespace Bullseye.Media.Domain;

/// <summary>
/// The result of mapping one RTP timestamp. <paramref name="Jumped"/> is true when the
/// stream's own timeline broke (a stall, an encoder restart, a timestamp reset) and the
/// mapping was re-anchored to the clock. <paramref name="Drift"/> is how far the mapped
/// time is ahead of the server clock; negative means behind. <paramref name="Retimed"/> is true on the one
/// frame where the timeline changed how it makes time (see <see cref="StreamTimeline.Correction"/>): the
/// time was set from the clock, as for a jump, and a consumer sees a step in it.
/// </summary>
public readonly record struct TimelineSample(MediaTime Time, bool Jumped, TimeSpan Drift, bool Retimed = false);

/// <summary>
/// Maps one stream's RTP timestamps onto the unified timeline. The first packet is
/// anchored to the server clock; after that, time advances by RTP deltas only, so
/// network jitter does not reach the timeline.
/// <para>
/// Drift: a camera's clock is never exactly the server's. When the drift, smoothed over about
/// sixty frames so that network jitter does not count, passes <see cref="DriftDeadband"/>, the
/// anchor is moved toward the clock by at most <see cref="MaxSlew"/> of the stream time that
/// passes, and never further than back to the deadband. While the drift stays under
/// <see cref="FollowFrom"/>, over any stretch of frames the time handed out differs from the camera's
/// own by less than 0.05 % of that stretch plus one tick: a pause, a burst or a step of the server's
/// clock is given back slowly.
/// </para>
/// <para>
/// A clock off by more than the slew can follow (an encoder that falls behind its own timestamps in
/// daylight runs 0.2 to 1 % slow) would drift without end, and the streams of one camera, each off at
/// its own rate, would sit minutes apart. Past <see cref="FollowFrom"/> (behind the clock, judged by the
/// least late frame of the last ten to twenty seconds, since a frame is never early: a camera that sends
/// in bursts looks seconds behind on average while its clock keeps time) the slew grows by
/// <see cref="FollowPartsPerMillionPerSecond"/> for each second of drift beyond it, up to
/// <see cref="CatchUpPartsPerMillion"/>, where the rate correction takes over: the drift settles a
/// second plus a second for each 2 % the clock is off (plus what the clock loses in the twenty seconds
/// the least late frame may be old), and no step is changed by more than 10 %.
/// The timeline never steps, and a frame that is newer than every frame before it still gets a later
/// time than every frame before it. The caller sees the drift in <see cref="TimelineSample.Drift"/>.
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
/// <para>
/// A camera whose clock runs at the wrong rate (cheap firmware: its timestamps advance at half the speed of real
/// time) is measured by a <see cref="ClockRateTracker"/>. When the rate is clearly off and steady, the timeline scales
/// every step of the camera's timestamps by the rate, so the stream keeps pace with real time and keeps the camera's
/// own frame spacing. It never goes backward, ever: a change of the rate re-bases the anchor first, so the time
/// stays continuous, and the rate moves slowly. When correction starts or stops, at the next keyframe
/// (<see cref="TimelineSample.Retimed"/>), the time is set from the clock, but never before a time already handed
/// out. Behind the clock (a slow clock) that is a step forward, and the footage before it, stamped at the wrong rate,
/// stays as recorded. Ahead of it (a fast clock stamped its first minutes ahead) the time goes on from where it is at
/// the corrected rate, and is brought back to the clock by a catch-up slew of up to
/// <see cref="CatchUpPartsPerMillion"/> while it is more than five seconds ahead: no step back, no overlap, and the
/// footage is labelled ahead of the clock for a while (the first stretch's excess divided by that share). When
/// the rate keeps changing, frames are stamped by their arrival, smoothed, which is the last resort.
/// The jump rules judge a step after the scaling, so they are the same for a corrected stream.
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

    /// <summary>
    /// The slew while a correction that began more than five seconds ahead of the clock catches up with it, and the most
    /// the slew grows to past <see cref="FollowFrom"/>: 10 %.
    /// </summary>
    public const long CatchUpPartsPerMillion = 100_000;

    /// <summary>The smoothed drift past which the slew grows beyond <see cref="MaxSlew"/>, so that a clock further off is still followed.</summary>
    public static readonly TimeSpan FollowFrom = TimeSpan.FromSeconds(1);

    /// <summary>How much the slew grows for each second of smoothed drift past <see cref="FollowFrom"/>: 2 %.</summary>
    public const long FollowPartsPerMillionPerSecond = 20_000;

    private static readonly long FollowFromTicks = FollowFrom.Ticks * 9 / 1000;

    private const long CatchUpAheadTicks = 5L * MediaTime.ClockRate;
    private const long CatchUpEndTicks = MediaTime.ClockRate;
    private const long Million = 1_000_000;
    private const long MinimumScale = 100_000;
    private const long MaximumScale = 10_000_000;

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

    // The least late frame's drift in this window of stream time and in the one before, in ticks (long.MinValue: no frame yet),
    // and where this window began on the timeline. See NoteLeastLate.
    private long _leastLate = long.MinValue;
    private long _leastLateBefore = long.MinValue;
    private long _leastLateSince;

    /// <summary>How much stream time one window of the least late frame spans: ten seconds, so two of them reach past a camera's bursts.</summary>
    private const long LeastLateWindowTicks = 10L * MediaTime.ClockRate;

    // True from the keyframe at which a correction started with the timeline more than five seconds ahead of the clock,
    // until it is within a second of it: the slew is then 10 % and not 500 ppm.
    private bool _catchingUp;

    // How the camera's steps are turned into time: the scale is real time per media time, in millionths (a million is
    // the camera's clock as it is), and the mode is what the tracker last asked for and the timeline has taken up.
    private ClockCorrectionMode _mode;
    private long _scale = Million;
    private readonly ClockRateTracker _tracker;
    private readonly StreamTimeline? _leader;
    private ClockCorrectionHolder _published = new(ClockCorrection.None, Million);

    // Arrival stamping: the arrival of the last frame and the smoothed interval between frames, in ticks.
    private long _arrivalLast;
    private long _arrivalInterval = MediaTime.ClockRate / 15;

    /// <summary>The most arrival-stamped time may differ from the clock: a second either way.</summary>
    private const long ArrivalBoundTicks = MediaTime.ClockRate;

    /// <param name="clock">The process-wide clock.</param>
    /// <param name="clockRate">RTP clock rate of the stream: 90,000 for video.</param>
    /// <param name="maxForwardGap">A forward step larger than this is a jump. Default 5 s.</param>
    /// <param name="maxReorder">A backward step larger than this is a jump. Default 1 s.</param>
    /// <param name="policy">Whose timestamps to use: see <see cref="Policy"/>.</param>
    /// <param name="options">When a clock is taken to run at the wrong rate; the defaults when null.</param>
    /// <param name="leader">
    /// The timeline of the same stream's video, for its audio: the audio does not measure the clock itself, it takes up what
    /// the video timeline has taken up (its mode and rate) at its next frame, so the two tracks of one camera are always
    /// treated alike. Null for a track that measures its own clock (the video; or audio when the stream has no video).
    /// </param>
    public StreamTimeline(
        UnifiedClock clock,
        int clockRate = MediaTime.ClockRate,
        TimeSpan? maxForwardGap = null,
        TimeSpan? maxReorder = null,
        TimestampPolicy policy = TimestampPolicy.Auto,
        ClockRateOptions? options = null,
        StreamTimeline? leader = null)
    {
        _leader = leader;
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(clockRate);
        _clock = clock;
        _clockRate = clockRate;
        _maxForwardGap = (long)((maxForwardGap ?? TimeSpan.FromSeconds(5)).TotalSeconds * clockRate);
        _maxReorder = (long)((maxReorder ?? TimeSpan.FromSeconds(1)).TotalSeconds * clockRate);
        _tracker = new ClockRateTracker(policy, options);
        _mode = _tracker.Mode;
        _published = new ClockCorrectionHolder(Describe(), _scale);
    }

    /// <summary>
    /// <c>cameras.timestamps</c>: <see cref="TimestampPolicy.Auto"/> measures the camera's clock and corrects it when it is
    /// plainly wrong, <see cref="TimestampPolicy.Camera"/> always trusts it, <see cref="TimestampPolicy.Arrival"/> never does.
    /// May be set from any thread; it takes effect at the next keyframe of the stream.
    /// </summary>
    public TimestampPolicy Policy
    {
        get => _tracker.Policy;
        set => _tracker.Policy = value;
    }


    /// <summary>What the timeline does about its camera's clock now. May be read from any thread.</summary>
    public ClockCorrection Correction => Volatile.Read(ref _published).Value;

    /// <summary>The newest fit of the camera's clock rate, for diagnostics; null before the first. May be read from any thread.</summary>
    public ClockRateFit? LastFit => _tracker.LastFit;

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
        // The camera's timestamps mean nothing when frames are stamped by their arrival.
        if (!_started || _restarted || _mode == ClockCorrectionMode.ArrivalStamped)
        {
            return null;
        }

        // The shortest signed distance from the newest timestamp, as the unwrapper takes it.
        long rtp = _lastRtp + unchecked((int)(rtpTimestamp - (uint)_lastRtp));
        return new MediaTime(_anchorTime.Ticks + ToTicks(rtp - _anchorRtp));
    }

    /// <param name="rtpTimestamp">The frame's RTP timestamp.</param>
    /// <param name="atKeyframe">
    /// Whether the frame starts a group of pictures (always true for audio). A change in how time is made waits for
    /// one, because the recorder starts a segment there and a step in the time costs it no frames.
    /// </param>
    public TimelineSample Map(uint rtpTimestamp, bool atKeyframe = true)
    {
        long rtp = _unwrapper.Unwrap(rtpTimestamp);
        MediaTime now = _clock.Now;

        if (!_started)
        {
            _started = true;
            Anchor(rtp, now);
            _arrivalLast = now.Ticks;
            Observe(rtp, now);
            return new TimelineSample(_latest, Jumped: false, TimeSpan.Zero);
        }

        bool arrival = _mode == ClockCorrectionMode.ArrivalStamped;
        long step = rtp - _lastRtp;
        long scaledStep = Corrected(step);
        if (_restarted || (!arrival && (scaledStep > _maxForwardGap || scaledStep < -_maxReorder)))
        {
            _restarted = false;

            // Re-anchor to the clock, but never at or before a time already handed out. The pairs gathered so far
            // belong to a clock that has broken; what was decided of its rate stays until new pairs say otherwise.
            MediaTime floor = new(_latest.Ticks + 1);
            Anchor(rtp, now > floor ? now : floor);
            _arrivalLast = now.Ticks;
            BreakFit();
            Observe(rtp, now);
            return new TimelineSample(_latest, Jumped: true, _latest.Since(now));
        }

        Observe(rtp, now);
        if (TakeUpTracker(rtp, now, atKeyframe) is { } retimed)
        {
            return retimed;
        }

        if (_mode == ClockCorrectionMode.ArrivalStamped)
        {
            _lastRtp = rtp;
            return MapByArrival(now);
        }

        _lastRtp = rtp;
        MediaTime mapped = new(_anchorTime.Ticks + ToTicks(rtp - _anchorRtp));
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
        NoteLeastLate(mapped, now);
        _smoothedDrift += mapped.Ticks - now.Ticks - (_smoothedDrift / SmoothingFrames);
        long excess = (Math.Abs(_smoothedDrift) / SmoothingFrames) - DeadbandTicks;
        if (excess <= 0)
        {
            _slewOwed = 0;
            return mapped;
        }

        // Whole ticks only; what is left of a tick stays owed for the next frame, and never a whole tick of it.
        long advance = mapped.Ticks - _latest.Ticks;
        // Far ahead of the clock (a fast clock that was found late): catch up quickly, a few percent, so that the footage is
        // not labelled ahead of the clock for hours.
        if (_catchingUp && _smoothedDrift / SmoothingFrames < CatchUpEndTicks)
        {
            _catchingUp = false;
        }

        // Told to trust the camera's timestamps (cameras.timestamps = camera): the gentle slew only, never the follow past FollowFrom.
        long ppm = _catchingUp ? CatchUpPartsPerMillion
            : _tracker.Policy == TimestampPolicy.Camera ? SlewPartsPerMillion
            : SlewRate(FollowDrift());
        long owed = _slewOwed + (advance * ppm);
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
        _leastLate = Shifted(_leastLate, correction);
        _leastLateBefore = Shifted(_leastLateBefore, correction);
        return new MediaTime(mapped.Ticks + correction);
    }

    /// <summary>
    /// Takes a frame's drift into the least late of the last <see cref="LeastLateWindowTicks"/> to two of them of stream time. A
    /// frame can arrive late and never early, so the least late frame tells the camera's clock: a camera that sends in bursts makes
    /// the smoothed drift seconds behind while its clock keeps time, and that is no reason to follow faster.
    /// </summary>
    private void NoteLeastLate(MediaTime mapped, MediaTime now)
    {
        long drift = mapped.Ticks - now.Ticks;
        if (mapped.Ticks - _leastLateSince >= LeastLateWindowTicks)
        {
            _leastLateBefore = _leastLate;
            _leastLate = long.MinValue;
            _leastLateSince = mapped.Ticks;
        }

        _leastLate = Math.Max(_leastLate, drift);
    }

    // A drift noted before the anchor moved, as it is after: none stays none.
    private static long Shifted(long drift, long correction) => drift == long.MinValue ? drift : drift + correction;

    /// <summary>
    /// The drift the follow past <see cref="FollowFrom"/> is judged on: the smoothed drift, but never further from the clock than
    /// the least late frame of the window says, and none at all when that frame is on the other side of the clock.
    /// </summary>
    private long FollowDrift()
    {
        long smoothed = _smoothedDrift / SmoothingFrames;
        long leastLate = Math.Max(_leastLate, _leastLateBefore);
        if (leastLate == long.MinValue)
        {
            return Math.Abs(smoothed);
        }

        // Behind the clock (negative): the least late frame is the least behind. Ahead (positive): the smoothed drift, pulled
        // down by late frames, is the least ahead, and is kept.
        return smoothed < 0 ? Math.Max(0, -leastLate) : Math.Abs(smoothed);
    }

    /// <summary>
    /// The slew, in parts per million of the stream time that passes, for a smoothed drift of <paramref name="driftTicks"/> either
    /// way: <see cref="MaxSlew"/> up to <see cref="FollowFrom"/>, then <see cref="FollowPartsPerMillionPerSecond"/> more for each
    /// second past it, at most <see cref="CatchUpPartsPerMillion"/>.
    /// </summary>
    private static long SlewRate(long driftTicks)
    {
        long past = driftTicks - FollowFromTicks;
        return past <= 0
            ? SlewPartsPerMillion
            : Math.Min(CatchUpPartsPerMillion, SlewPartsPerMillion + (past * FollowPartsPerMillionPerSecond / MediaTime.ClockRate));
    }

    /// <summary>
    /// Takes up what the tracker has decided. A new rate while the correction goes on is taken at once, with the anchor
    /// moved to the last frame first so the time stays continuous. A change of mode waits for a keyframe and is then a
    /// step: the time is set from the clock. Returns that frame's sample, or null when there is no such step.
    /// </summary>
    private TimelineSample? TakeUpTracker(long rtp, MediaTime now, bool atKeyframe)
    {
        // A follower (the audio of a stream with video) takes up what its leader has taken up, no sooner: the two tracks
        // are then always treated alike, and the audio changes at the keyframe the video changed at.
        ClockCorrectionMode want;
        long wantScale;
        if (_leader is { } leader)
        {
            (want, wantScale) = leader.Applied;
        }
        else
        {
            want = _tracker.Mode;
            wantScale = want == ClockCorrectionMode.RateCorrected
                ? Math.Clamp((long)Math.Round(_tracker.Rate * Million), MinimumScale, MaximumScale)
                : Million;
        }

        if (want == _mode)
        {
            if (wantScale != _scale)
            {
                _anchorTime = new MediaTime(_anchorTime.Ticks + ToTicks(_lastRtp - _anchorRtp));
                _anchorRtp = _lastRtp;
                _scale = wantScale;
                Publish();
            }

            return null;
        }

        if (!atKeyframe)
        {
            return null;
        }

        // Set where the fitted line puts this frame (the least late estimate of when the camera produced it), not at the
        // arrival of this one keyframe, which a burst or a queue may have delayed: audio and video, each fitted on their own,
        // then land on the same instant. Without a fit, or when it is not plausible, the clock.
        MediaTime at = now;
        if (want == ClockCorrectionMode.RateCorrected
            && _leader is null
            && _tracker.TryPredictArrival(Seconds(rtp), out double predicted))
        {
            long ticks = (long)(predicted * MediaTime.ClockRate);
            if (ticks <= now.Ticks && ticks >= now.Ticks - (5L * MediaTime.ClockRate))
            {
                at = new MediaTime(ticks);
            }
        }

        // Never before a time already handed out, however far that is ahead of the clock (a camera whose clock runs fast
        // stamped its first minutes ahead of it): the corrected time goes on from the current time, at the corrected rate,
        // and the slew brings it back to the clock. No step back, so no recording overlaps itself.
        MediaTime floor = new(_latest.Ticks + 1);
        MediaTime target = at < floor ? floor : at;

        _mode = want;
        _scale = wantScale;
        Anchor(rtp, target);
        _catchingUp = target.Ticks - now.Ticks > CatchUpAheadTicks;
        if (_catchingUp)
        {
            _smoothedDrift = (target.Ticks - now.Ticks) * SmoothingFrames;
        }
        _arrivalLast = now.Ticks;
        Publish();
        return new TimelineSample(target, Jumped: false, target.Since(now), Retimed: true);
    }

    /// <summary>
    /// The time of a frame when the camera's timestamps are of no use: one interval after the last, the interval being
    /// the smoothed gap between arrivals, drawn an eighth of the way to the time of arrival, and never more than a second
    /// from it. Strictly increasing. A pause of the camera is mostly kept, a burst is spread.
    /// </summary>
    private TimelineSample MapByArrival(MediaTime now)
    {
        long interval = Math.Clamp(now.Ticks - _arrivalLast, 0, MediaTime.ClockRate);
        _arrivalLast = now.Ticks;
        _arrivalInterval += (interval - _arrivalInterval) / 8;
        long time;
        if (_latest.Ticks - now.Ticks > ArrivalBoundTicks)
        {
            // Far ahead of the clock (the time was never stepped back): go on at half the pace until the clock catches up.
            time = _latest.Ticks + Math.Max(_arrivalInterval / 2, 1);
        }
        else
        {
            time = _latest.Ticks + Math.Max(_arrivalInterval, 1);
            time += (now.Ticks - time) / 8;
            time = Math.Clamp(time, now.Ticks - ArrivalBoundTicks, now.Ticks + ArrivalBoundTicks);
        }

        if (time <= _latest.Ticks)
        {
            time = _latest.Ticks + 1;
        }

        _latest = new MediaTime(time);
        return new TimelineSample(_latest, Jumped: false, _latest.Since(now));
    }

    // The camera's steps as the timeline counts them, in the camera's own ticks: what the jump limits are judged on.
    private long Corrected(long step) =>
        _scale == Million ? step : (long)((Int128)step * _scale / Million);

    // Camera ticks to timeline ticks, at the scale in use.
    private long ToTicks(long cameraTicks) =>
        _scale == Million
            ? cameraTicks * MediaTime.ClockRate / _clockRate
            : (long)((Int128)cameraTicks * _scale * MediaTime.ClockRate / ((Int128)_clockRate * Million));

    private double Seconds(long rtp) => rtp / (double)_clockRate;

    private static double ArrivalSeconds(MediaTime now) => now.Ticks / (double)MediaTime.ClockRate;

    private void Observe(long rtp, MediaTime now)
    {
        if (_leader is null)
        {
            _tracker.Observe(Seconds(rtp), ArrivalSeconds(now));
        }
    }

    private void BreakFit()
    {
        if (_leader is null)
        {
            _tracker.Break();
        }
    }

    /// <summary>What the timeline has taken up (read by its followers): the mode and the scale in millionths.</summary>
    internal (ClockCorrectionMode Mode, long Scale) Applied
    {
        get
        {
            ClockCorrectionHolder held = Volatile.Read(ref _published);
            return (held.Value.Mode, held.Scale);
        }
    }

    private ClockCorrection Describe() =>
        new(_mode, _mode == ClockCorrectionMode.RateCorrected ? Million / (double)_scale : 1);

    private void Publish() => Volatile.Write(ref _published, new ClockCorrectionHolder(Describe(), _scale));

    private sealed class ClockCorrectionHolder(ClockCorrection value, long scale)
    {
        public ClockCorrection Value { get; } = value;

        public long Scale { get; } = scale;
    }

    private void Anchor(long rtp, MediaTime time)
    {
        _anchorRtp = rtp;
        _anchorTime = time;
        _lastRtp = rtp;
        _latest = time;
        _smoothedDrift = 0;
        _slewOwed = 0;
        _catchingUp = false;
        _leastLate = long.MinValue;
        _leastLateBefore = long.MinValue;
        _leastLateSince = time.Ticks;
    }
}
