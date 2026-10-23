using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Media;

public class ClockRateEstimatorTests
{
    // Feeds frames at 25 per second of arrival time, the camera's media running at mediaPerSecond times that.
    private static ClockRateEstimator Fed(double seconds, double mediaPerSecond, Func<int, double>? late = null)
    {
        var estimator = new ClockRateEstimator();
        int frames = (int)(seconds * 25);
        for (int i = 0; i < frames; i++)
        {
            double arrival = 1_000_000 + (i * 0.04);
            estimator.Add(500 + (i * 0.04 * mediaPerSecond), arrival + (late?.Invoke(i) ?? 0));
        }

        return estimator;
    }

    [Fact]
    public void Nothing_is_said_before_a_minute_of_frames()
    {
        Assert.False(Fed(55, 1).TryFit(out _));
        Assert.False(new ClockRateEstimator().TryFit(out _));
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(0.5)]
    [InlineData(2.0)]
    [InlineData(0.52)]
    public void The_rate_is_real_seconds_per_media_second_over_the_window_and_over_each_half(double mediaPerSecond)
    {
        Assert.True(Fed(130, mediaPerSecond).TryFit(out ClockRateFit? fit));

        Assert.Equal(1 / mediaPerSecond, fit.Rate, 3);
        Assert.Equal(1 / mediaPerSecond, fit.EarlierRate, 3);
        Assert.Equal(1 / mediaPerSecond, fit.LaterRate, 3);
        Assert.InRange(fit.SpanSeconds, 125, 131);
    }

    [Fact]
    public void Frames_that_come_late_in_bursts_do_not_move_the_rate_by_more_than_a_percent()
    {
        // A third of the frames are held for up to two seconds and the rest are on time.
        var random = new Random(3);
        double[] lateness = [.. Enumerable.Range(0, 100_000).Select(_ => random.Next(3) == 0 ? random.NextDouble() * 2 : 0)];

        Assert.True(Fed(150, 1, i => lateness[i]).TryFit(out ClockRateFit? fit));

        Assert.InRange(fit.Rate, 0.99, 1.01);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(2.0)]
    public void Stretches_of_seconds_in_which_a_busy_receiver_holds_every_frame_back_move_the_rate_by_less_than_three_percent(double mediaPerSecond)
    {
        // Every minute, a stretch of 12 s in which each frame is 1 to 4 s late (the lateness rising and falling).
        Assert.True(Fed(150, mediaPerSecond, i => (i / 25) % 60 < 12 ? 1 + (3 * Math.Abs(Math.Sin(i / 90.0))) : 0).TryFit(out ClockRateFit? fit));

        double expected = 1 / mediaPerSecond;
        Assert.InRange(fit.Rate, expected * 0.97, expected * 1.03);
    }

    [Fact]
    public void Pauses_with_no_frames_are_skipped()
    {
        var estimator = new ClockRateEstimator();
        double arrival = 1_000_000;
        double media = 500;
        for (int pause = 0; pause < 45; pause++)
        {
            for (int frame = 0; frame < 10; frame++)
            {
                estimator.Add(media, arrival);
                media += 0.04;
                arrival += 0.04;
            }

            media += 2.6;
            arrival += 2.6;
        }

        Assert.True(estimator.TryFit(out ClockRateFit? fit));
        Assert.InRange(fit.Rate, 0.99, 1.01);
    }

    [Fact]
    public void A_window_older_than_two_minutes_is_forgotten()
    {
        var estimator = new ClockRateEstimator();
        for (int i = 0; i < 25 * 300; i++)
        {
            // Half speed for the first 100 s, then right for 200.
            double arrival = i * 0.04;
            double media = i < 2_500 ? i * 0.02 : 50 + ((i - 2_500) * 0.04);
            estimator.Add(media, arrival);
        }

        Assert.True(estimator.TryFit(out ClockRateFit? fit));
        Assert.InRange(fit.Rate, 0.99, 1.01);
    }

    [Fact]
    public void A_reset_forgets_every_frame()
    {
        ClockRateEstimator estimator = Fed(130, 0.5);

        estimator.Reset();

        Assert.False(estimator.TryFit(out _));
    }
}
