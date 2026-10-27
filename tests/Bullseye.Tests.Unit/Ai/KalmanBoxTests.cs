using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Tracking;

namespace Bullseye.Tests.Unit.AiDomain;

public sealed class KalmanBoxTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 25, 12, 0, 0, TimeSpan.Zero);

    private static Box At(float centreX) => new(centreX - 0.05f, 0.4f, centreX + 0.05f, 0.6f);

    [Fact]
    public void A_box_moving_at_constant_speed_is_predicted_within_one_percent_after_ten_steps()
    {
        // 0.25 of the frame per second, seen every 0.2 s.
        var filter = new KalmanBox(At(0.1f), Start);
        for (int step = 1; step < 10; step++)
        {
            filter.Predict(Start.AddSeconds(0.2 * step));
            filter.Update(At(0.1f + (0.05f * step)));
        }

        filter.Predict(Start.AddSeconds(0.2 * 10));

        Box expected = At(0.1f + (0.05f * 10));
        Assert.InRange(Math.Abs(filter.Box.X1 - expected.X1), 0f, 0.01f);
        Assert.InRange(Math.Abs(filter.Box.X2 - expected.X2), 0f, 0.01f);
        Assert.InRange(Math.Abs(filter.Box.Y1 - expected.Y1), 0f, 0.01f);
    }

    [Fact]
    public void The_prediction_follows_time_not_steps_when_the_rate_changes()
    {
        var filter = new KalmanBox(At(0.1f), Start);
        for (int step = 1; step <= 10; step++)
        {
            filter.Predict(Start.AddSeconds(0.2 * step));
            filter.Update(At(0.1f + (0.05f * step)));
        }

        // One second later in one step: 0.25 further, as if five steps of 0.2 s had passed.
        filter.Predict(Start.AddSeconds(2.0 + 1.0));

        Assert.InRange(Math.Abs(((filter.Box.X1 + filter.Box.X2) / 2f) - (0.6f + 0.25f)), 0f, 0.01f);
    }

    [Fact]
    public void A_prediction_to_a_time_not_after_the_state_changes_nothing()
    {
        var filter = new KalmanBox(At(0.5f), Start);
        filter.Predict(Start.AddSeconds(1));
        Box before = filter.Box;

        filter.Predict(Start);

        Assert.Equal(before, filter.Box);
    }
}
