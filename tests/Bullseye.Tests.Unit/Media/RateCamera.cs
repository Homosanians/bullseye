using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Media;

/// <summary>
/// A simulated camera whose media clock runs at <see cref="MediaPerSecond"/> times real time, on a
/// <see cref="StreamTimeline"/> with the clock in the test's hands. Frames come at 25 per second of real time
/// with a keyframe every 25th, and each frame's RTP timestamp steps by the camera's own idea of 40 ms. Every
/// sample is checked as it is made: time goes forward, except at the one frame where the timeline is
/// <see cref="TimelineSample.Retimed"/> or has <see cref="TimelineSample.Jumped"/>.
/// </summary>
internal sealed class RateCamera
{
    public const long FrameWall = 400_000;
    public const int Fps = 25;

    private uint _rtp = 3_000_000_000;
    private uint _noise = 2_463_534_242;
    private long _late;
    private long _frame;
    private MediaTime _previous;

    /// <param name="mediaPerSecond">How many seconds of the camera's media time pass per second of real time: 0.5 for a slow clock, 2 for a fast one.</param>
    /// <param name="jitter">Each frame arrives late by a pseudo-random time up to this, in 100 ns ticks.</param>
    public RateCamera(double mediaPerSecond = 1, long jitter = 0, TimestampPolicy policy = TimestampPolicy.Auto, int keyframeEvery = Fps)
    {
        MediaPerSecond = mediaPerSecond;
        Jitter = jitter;
        KeyframeEvery = keyframeEvery;
        Timeline = new StreamTimeline(new UnifiedClock(Time), policy: policy);
        Retimings = [];
    }

    public double MediaPerSecond { get; set; }

    public long Jitter { get; set; }

    public int KeyframeEvery { get; }

    public SteppedTime Time { get; } = new(DriftingCamera.Start);

    public StreamTimeline Timeline { get; }

    public TimelineSample Last { get; private set; }

    public long Frames => _frame;

    /// <summary>The samples at which the timeline changed how it makes time, with the frame number and whether that frame was a keyframe.</summary>
    public List<(long Frame, bool Keyframe, TimelineSample Sample, TimeSpan TimelineStep)> Retimings { get; }

    public long Jumps { get; private set; }

    public MediaTime Now => MediaTime.FromUtc(DriftingCamera.Start.AddTicks(Time.GetTimestamp()));

    /// <summary>The worst distance from the clock over the frames since <see cref="ForgetWorstDrift"/>.</summary>
    public TimeSpan WorstDrift { get; private set; }

    public void ForgetWorstDrift() => WorstDrift = TimeSpan.Zero;

    /// <summary>Runs frames at the pace of 25 per second of real time.</summary>
    public void Run(TimeSpan duration)
    {
        long frames = duration.Ticks / FrameWall;
        for (long i = 0; i < frames; i++)
        {
            Next();
        }
    }

    /// <summary>One frame, <paramref name="wall"/> after the one before it on the server's clock, <paramref name="mediaTicks"/> by the camera's.</summary>
    public TimelineSample Next(long wall = FrameWall, uint? mediaTicks = null)
    {
        long late = 0;
        if (Jitter > 0)
        {
            _noise = unchecked((_noise * 1_664_525) + 1_013_904_223);
            late = (_noise >> 8) % (Jitter + 1);
        }

        Time.Advance(wall + late - _late);
        _late = late;
        uint step = mediaTicks ?? (uint)Math.Round(3_600 * MediaPerSecond);
        _rtp = unchecked(_rtp + step);
        bool keyframe = _frame % KeyframeEvery == 0;
        _frame++;
        TimelineSample sample = Timeline.Map(_rtp, keyframe);
        Check(sample, keyframe);
        return sample;
    }

    private void Check(TimelineSample sample, bool keyframe)
    {
        long step = sample.Time.Ticks - _previous.Ticks;
        if (_previous.Ticks != 0 && step <= 0 && !sample.Retimed && !sample.Jumped)
        {
            Assert.Fail($"Time went from {_previous.Ticks} to {sample.Time.Ticks} at frame {_frame}.");
        }

        if (sample.Retimed)
        {
            Retimings.Add((_frame, keyframe, sample, TimeSpan.FromTicks(step * 1000 / 9)));
        }

        if (sample.Jumped)
        {
            Jumps++;
        }

        _previous = sample.Time;
        Last = sample;
        TimeSpan drift = sample.Drift.Duration();
        if (drift > WorstDrift)
        {
            WorstDrift = drift;
        }
    }
}
