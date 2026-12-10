using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Media;

/// <summary>
/// A clock moved by hand that has no timers, so that moving it costs nothing: a simulated month of
/// video moves it sixty-five million times. Times are in 100 ns ticks, as in <see cref="TimeSpan"/>.
/// </summary>
internal sealed class SteppedTime(DateTimeOffset start) : TimeProvider
{
    private long _elapsed;
    private long _wallOffset;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => _elapsed;

    public override DateTimeOffset GetUtcNow() => start.AddTicks(_elapsed + _wallOffset);

    public void Advance(long ticks) => _elapsed += ticks;

    public void Advance(TimeSpan by) => _elapsed += by.Ticks;

    /// <summary>Changes only the wall clock, as an NTP correction does.</summary>
    public void StepWallClock(TimeSpan by) => _wallOffset += by.Ticks;
}

/// <summary>
/// A simulated camera on a <see cref="StreamTimeline"/>, with the server's clock in the test's hands.
/// Every frame that is not a jump is checked as it is mapped, and the first violation fails the test:
/// <list type="bullet">
/// <item>time moves forward: never back, never the same time twice;</item>
/// <item>the step differs from the camera's own by at most the slew rate of that step, plus the one tick that whole ticks cost;</item>
/// <item>over every run of frames since the last jump, however long, the steps together differ from the
/// camera's own by less than the slew rate of that stretch plus one tick. That is what "never steps" means.</item>
/// </list>
/// The slew rate is <see cref="StreamTimeline.MaxSlew"/> while every drift since the last jump stayed under
/// <see cref="StreamTimeline.FollowFrom"/>; from the first frame past it, the timeline may follow the clock faster, and a step
/// may differ by <see cref="StreamTimeline.CatchUpPartsPerMillion"/> of it at most.
/// </summary>
internal sealed class DriftingCamera
{
    /// <summary>One frame at 25 fps on the 90 kHz clock.</summary>
    public const uint FrameTicks = 3_600;

    /// <summary>One frame at 25 fps on the server's clock, in 100 ns ticks.</summary>
    public const long FrameTime = 400_000;

    public static readonly DateTimeOffset Start = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);

    private const long Million = 1_000_000;
    private const long SlewPpm = 500;

    private readonly long _jitter;
    private uint _rtp;
    private uint _noise = 2_463_534_242;
    private long _late;
    private MediaTime _previous;

    // Since the last jump: the stream's own ticks, and how far the timeline's steps differ from them in sum.
    private long _streamTicks;
    private long _corrected;
    private long _lowestAhead;
    private long _lowestBehind;

    // Since the last jump: whether a drift reached FollowFrom, so the slew may be faster than 500 ppm.
    private bool _following;

    /// <summary>Whether a drift since the last jump reached <see cref="StreamTimeline.FollowFrom"/>.</summary>
    public bool Following => _following;

    /// <param name="jitter">Each frame arrives late by a pseudo-random time up to this, in 100 ns ticks.</param>
    /// <param name="firstRtp">The first RTP timestamp; the default crosses the 32-bit wrap within the first hours.</param>
    public DriftingCamera(long jitter = 0, uint firstRtp = 4_000_000_000)
    {
        _jitter = jitter;
        _rtp = firstRtp;
        Timeline = new StreamTimeline(new UnifiedClock(Time));
        Last = Timeline.Map(_rtp);
        _previous = Last.Time;
    }

    public SteppedTime Time { get; } = new(Start);

    public StreamTimeline Timeline { get; }

    public TimelineSample Last { get; private set; }

    public long Jumps { get; private set; }

    /// <summary>The largest distance from the server clock since the start or <see cref="ForgetWorstDrift"/>.</summary>
    public TimeSpan WorstDrift { get; private set; }

    /// <summary>How many frames had their step changed.</summary>
    public long FramesSlewed { get; private set; }

    /// <summary>The sum of all changes to steps, in 90 kHz ticks: positive when the timeline was pushed on.</summary>
    public long TotalSlew { get; private set; }

    public MediaTime Now => MediaTime.FromUtc(Start.AddTicks(Time.GetTimestamp()));

    /// <summary>
    /// What one frame of a camera whose clock is fast by <paramref name="ppmFast"/> parts per million
    /// takes on the server's clock, in 100 ns ticks. Exact for multiples of 5 ppm; negative means slow.
    /// </summary>
    public static long FrameOfCameraFastBy(int ppmFast) => FrameTime - (FrameTime * ppmFast / Million);

    public void ForgetWorstDrift() => WorstDrift = TimeSpan.Zero;

    /// <summary>The next frame in order: <paramref name="serverTicks"/> later on the server, <paramref name="rtpStep"/> later by the camera.</summary>
    public TimelineSample Next(long serverTicks = FrameTime, uint rtpStep = FrameTicks)
    {
        long late = 0;
        if (_jitter > 0)
        {
            _noise = unchecked((_noise * 1_664_525) + 1_013_904_223);
            late = (_noise >> 8) % (_jitter + 1);
        }

        Time.Advance(serverTicks + late - _late);
        _late = late;
        _rtp = unchecked(_rtp + rtpStep);
        TimelineSample sample = Timeline.Map(_rtp);
        Check(sample, rtpStep);
        return sample;
    }

    public void Run(long frames, long serverTicks = FrameTime)
    {
        for (long i = 0; i < frames; i++)
        {
            Next(serverTicks);
        }
    }

    /// <summary>The camera is connected to again after <paramref name="away"/>, and its timestamps start somewhere else.</summary>
    public TimelineSample Reconnect(TimeSpan away, uint firstRtp)
    {
        Timeline.Restart();
        Time.Advance(away);
        _late = 0;
        _rtp = firstRtp;
        TimelineSample sample = Timeline.Map(_rtp);
        Check(sample, 0);
        return sample;
    }

    private void Check(TimelineSample sample, uint rtpStep)
    {
        long step = sample.Time.Ticks - _previous.Ticks;
        if (step <= 0)
        {
            Assert.Fail($"Time went from {_previous.Ticks} to {sample.Time.Ticks}: a step of {step} ticks.");
        }

        _previous = sample.Time;
        Last = sample;
        if (sample.Jumped)
        {
            Jumps++;
            _streamTicks = 0;
            _corrected = 0;
            _lowestAhead = 0;
            _lowestBehind = 0;
            _following = false;
            return;
        }

        // The smoothed drift is an average of the drifts seen, each before its frame's correction (a few milliseconds at most),
        // so it reaches FollowFrom only after one of them came within that of it.
        _following |= sample.Drift.Duration() + TimeSpan.FromMilliseconds(5) >= StreamTimeline.FollowFrom;
        long ppm = _following ? StreamTimeline.CatchUpPartsPerMillion : SlewPpm;
        long change = step - rtpStep;
        if (Math.Abs(change) > (rtpStep * ppm / Million) + 1)
        {
            Assert.Fail($"A step of {rtpStep} ticks became {step}: more than the slew rate allows.");
        }

        if (change != 0)
        {
            FramesSlewed++;
            TotalSlew += change;
        }

        // For every earlier frame i: corrected - corrected[i] < (stream - stream[i]) * 500 ppm + 1 tick, in
        // both directions. Kept as a running minimum, in millionths of a tick, so each frame costs the same.
        _streamTicks += rtpStep;
        _corrected += change;
        long ahead = (_corrected * Million) - (_streamTicks * SlewPpm);
        long behind = (-_corrected * Million) - (_streamTicks * SlewPpm);
        if (!_following && (ahead - _lowestAhead >= Million || behind - _lowestBehind >= Million))
        {
            Assert.Fail($"After {_streamTicks} ticks of stream the timeline was moved faster than 500 ppm over some stretch.");
        }

        _lowestAhead = Math.Min(_lowestAhead, ahead);
        _lowestBehind = Math.Min(_lowestBehind, behind);

        TimeSpan drift = sample.Drift.Duration();
        if (drift > WorstDrift)
        {
            WorstDrift = drift;
        }
    }
}
