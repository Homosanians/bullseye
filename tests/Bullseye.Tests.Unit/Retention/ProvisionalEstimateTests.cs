using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>
/// A camera with less than an hour of measured footage: its estimate comes from what it records now, marked provisional,
/// until the hour of measurement replaces it. Its share of the space is unchanged by it.
/// </summary>
public class ProvisionalEstimateTests
{
    private const long Limit = 1_000_000_000;

    /// <summary>A day of bytes at 6000 kbit/s.</summary>
    private const double SixMegabitsPerDay = 6_000_000 / 8.0 * 86_400;

    private static readonly DateTimeOffset Now = Footage.Now;

    private static RetentionPolicy Space() =>
        Footage.Policy(Footage.Camera with { HighQualityShare = 30, QualitySplit = QualitySplit.Space }, Limit) with
        {
            Strategy = RetentionStrategy.Space,
        };

    /// <summary>A stream that recorded <paramref name="covered"/> up to now at <paramref name="bytesPerHour"/>.</summary>
    private static StreamFigure Stream(string camera, StreamRole stream, TimeSpan covered, long bytesPerHour, double? live = null) =>
        new(camera, stream)
        {
            UsedBytes = (long)(bytesPerHour * covered.TotalHours),
            BytesWindow = (long)(bytesPerHour * covered.TotalHours),
            SpanWindow = covered,
            CoveredWindow = covered,
            OldestUtc = Now - covered,
            NewestEndUtc = Now,
            LiveBytesPerDay = live,
        };

    /// <summary>The yard, measured for a week, beside the gate, added twenty minutes ago.</summary>
    private static StreamFigure[] YardAndNewGate(double? gateLive) =>
    [
        Stream("yard", StreamRole.Main, TimeSpan.FromDays(7), 2_000_000_000),
        Stream("yard", StreamRole.Sub, TimeSpan.FromDays(7), 200_000_000),
        Stream("gate", StreamRole.Main, TimeSpan.FromMinutes(20), 2_700_000_000, gateLive),
        Stream("gate", StreamRole.Sub, TimeSpan.FromMinutes(20), 270_000_000, gateLive / 10),
    ];

    [Fact]
    public void A_camera_with_no_hour_of_history_but_a_live_bitrate_gets_a_provisional_estimate_from_it()
    {
        SpaceBudgetResult result = SpaceBudgets.Compute(YardAndNewGate(SixMegabitsPerDay), Space(), Limit, Now);

        StreamBudget main = result.Find("gate", StreamRole.Main)!;
        Assert.True(main.Provisional);
        Assert.Equal(SixMegabitsPerDay, main.BytesPerDay);
        Assert.NotNull(main.EstimatedDays);
        Assert.Equal(main.BudgetBytes / SixMegabitsPerDay, main.EstimatedDays!.Value, 6);

        StreamBudget sub = result.Find("gate", StreamRole.Sub)!;
        Assert.True(sub.Provisional);
        Assert.Equal(SixMegabitsPerDay / 10, sub.BytesPerDay);
    }

    [Fact]
    public void A_provisional_estimate_changes_no_budget_so_it_deletes_nothing_it_would_not()
    {
        SpaceBudgetResult live = SpaceBudgets.Compute(YardAndNewGate(SixMegabitsPerDay), Space(), Limit, Now);
        SpaceBudgetResult none = SpaceBudgets.Compute(YardAndNewGate(null), Space(), Limit, Now);

        Assert.Equal(
            none.Streams.Select(budget => (budget.CameraId, budget.Stream, budget.BudgetBytes)),
            live.Streams.Select(budget => (budget.CameraId, budget.Stream, budget.BudgetBytes)));
    }

    [Fact]
    public void Without_a_live_bitrate_a_camera_with_no_hour_of_history_is_still_not_estimated()
    {
        SpaceBudgetResult result = SpaceBudgets.Compute(YardAndNewGate(null), Space(), Limit, Now);

        StreamBudget main = result.Find("gate", StreamRole.Main)!;
        Assert.False(main.Provisional);
        Assert.Null(main.BytesPerDay);
        Assert.Null(main.EstimatedDays);
    }

    [Fact]
    public void Once_an_hour_is_measured_the_measured_rate_replaces_the_live_one()
    {
        StreamFigure[] figures =
        [
            Stream("gate", StreamRole.Main, TimeSpan.FromHours(2), 2_700_000_000, SixMegabitsPerDay),
            Stream("gate", StreamRole.Sub, TimeSpan.FromHours(2), 270_000_000, SixMegabitsPerDay / 10),
        ];

        StreamBudget main = SpaceBudgets.Compute(figures, Space(), Limit, Now).Find("gate", StreamRole.Main)!;

        Assert.False(main.Provisional);
        Assert.Equal(2_700_000_000 * 24.0, main.BytesPerDay!.Value, 0);
    }

    [Fact]
    public void A_measured_camera_is_never_provisional_whatever_its_live_bitrate()
    {
        StreamFigure[] figures = [Stream("yard", StreamRole.Main, TimeSpan.FromDays(7), 2_000_000_000, SixMegabitsPerDay)];

        StreamBudget main = SpaceBudgets.Compute(figures, Space(), Limit, Now).Find("yard", StreamRole.Main)!;

        Assert.False(main.Provisional);
        Assert.Equal(2_000_000_000 * 24.0, main.BytesPerDay!.Value, 0);
    }

    [Fact]
    public void A_provisional_stream_takes_the_event_part_the_measured_cameras_show_for_its_quality()
    {
        StreamBudget[] streams =
        [
            new("gate", StreamRole.Main) { BudgetBytes = 1, UsedBytes = 1, BytesPerDay = 1000, Provisional = true, EventBytesPerDay = 0 },
            new("gate", StreamRole.Sub) { BudgetBytes = 1, UsedBytes = 1, BytesPerDay = 100, Provisional = true },
            new("porch", StreamRole.Main) { BudgetBytes = 1, UsedBytes = 1, BytesPerDay = 500, EventBytesPerDay = 100 },
            new("yard", StreamRole.Main) { BudgetBytes = 1, UsedBytes = 1, BytesPerDay = 400, EventBytesPerDay = 120 },
            new("yard", StreamRole.Sub) { BudgetBytes = 1, UsedBytes = 1, BytesPerDay = 40, EventBytesPerDay = 4 },
        ];

        IReadOnlyList<StreamBudget> result = SpaceBudgets.WithProvisionalEventRates(streams);

        // The main streams measured show 20 % and 30 % events: the gate's main is given their mean, its sub the yard's 10 %.
        Assert.Equal(250, result[0].EventBytesPerDay!.Value, 6);
        Assert.Equal(10, result[1].EventBytesPerDay!.Value, 6);
        Assert.Equal(streams[2..], result.Skip(2));
    }

    [Fact]
    public void With_no_measured_camera_a_provisional_stream_keeps_its_own_event_part()
    {
        StreamBudget[] streams = [new("gate", StreamRole.Main) { BudgetBytes = 1, UsedBytes = 1, BytesPerDay = 1000, Provisional = true, EventBytesPerDay = 50 }];

        Assert.Equal(50, SpaceBudgets.WithProvisionalEventRates(streams)[0].EventBytesPerDay);
    }
}
