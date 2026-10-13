using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Media;

/// <summary>A camera clock that runs fast or slow against the server's, over an hour of 25 fps video.</summary>
public class TimelineDriftTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);
    private const int FramesPerHour = 60 * 60 * 25;

    private readonly ManualTimeProvider _time = new(Start);

    /// <summary>Feeds an hour of frames; the camera's 40 ms are <paramref name="serverFrame"/> of the server's time.</summary>
    private (TimelineSample Last, bool EverJumped, bool AlwaysForward, double WorstDriftMs) RunHour(TimeSpan serverFrame)
    {
        var timeline = new StreamTimeline(new UnifiedClock(_time));
        uint rtp = 1_000;
        TimelineSample sample = timeline.Map(rtp);
        MediaTime previous = sample.Time;
        bool jumped = false;
        bool forward = true;
        double worst = 0;
        for (int i = 1; i < FramesPerHour; i++)
        {
            _time.Advance(serverFrame);
            rtp = unchecked(rtp + 3_600);
            sample = timeline.Map(rtp);
            jumped |= sample.Jumped;
            forward &= sample.Time > previous;
            previous = sample.Time;
            worst = Math.Max(worst, Math.Abs(sample.Drift.TotalMilliseconds));
        }

        return (sample, jumped, forward, worst);
    }

    [Theory]
    [InlineData(39.996)] // the camera's clock is 100 ppm fast: 360 ms an hour
    [InlineData(40.004)] // 100 ppm slow
    public void A_camera_clock_that_is_off_is_followed_without_a_jump_and_without_going_back(double serverFrameMs)
    {
        var result = RunHour(TimeSpan.FromMilliseconds(serverFrameMs));

        Assert.False(result.EverJumped);
        Assert.True(result.AlwaysForward);
        Assert.InRange(result.WorstDriftMs, 0, 260);
        Assert.InRange(Math.Abs(result.Last.Drift.TotalMilliseconds), 0, 260);
    }

    [Fact]
    public void Without_drift_the_timeline_is_exactly_the_rtp_clock()
    {
        var result = RunHour(TimeSpan.FromMilliseconds(40));

        Assert.Equal(Start + (TimeSpan.FromMilliseconds(40) * (FramesPerHour - 1)), result.Last.Time.ToUtc());
    }

    [Fact]
    public void A_steady_offset_inside_the_deadband_is_left_alone()
    {
        var timeline = new StreamTimeline(new UnifiedClock(_time));
        timeline.Map(1_000);
        // The second frame arrives 100 ms late and every later one on time: a constant -100 ms.
        _time.Advance(TimeSpan.FromMilliseconds(140));
        timeline.Map(1_000 + 3_600);
        TimelineSample sample = default;
        for (int i = 2; i < 10_000; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(40));
            sample = timeline.Map((uint)(1_000 + (i * 3_600)));
        }

        Assert.Equal(TimeSpan.FromMilliseconds(-100), sample.Drift);
    }

    [Fact]
    public void One_late_frame_does_not_move_the_timeline()
    {
        var timeline = new StreamTimeline(new UnifiedClock(_time));
        timeline.Map(1_000);
        _time.Advance(TimeSpan.FromSeconds(2));

        TimelineSample late = timeline.Map(1_000 + 3_600);

        Assert.Equal(Start.AddMilliseconds(40), late.Time.ToUtc());
    }
}
