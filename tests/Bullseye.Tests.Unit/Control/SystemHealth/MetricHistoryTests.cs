using Bullseye.Control.Domain.SystemHealth;

namespace Bullseye.Tests.Unit.Control.SystemHealth;

public class MetricHistoryTests
{
    private const long Minute = 60_000;
    private const long Start = 1_800_000_000_000; // a whole five-minute boundary

    private static Dictionary<string, double?> Sample(params (string Key, double? Value)[] values) =>
        values.ToDictionary(v => v.Key, v => v.Value);

    [Fact]
    public void A_minute_is_the_mean_of_its_fine_points()
    {
        var history = new MetricHistory();
        history.Add(Start, Sample((SeriesKey.CpuRecording, 10)));
        history.Add(Start + 5_000, Sample((SeriesKey.CpuRecording, 20)));
        history.Add(Start + 10_000, Sample((SeriesKey.CpuRecording, null)));
        history.Add(Start + 15_000, Sample((SeriesKey.CpuRecording, 30)));
        history.Add(Start + Minute, Sample((SeriesKey.CpuRecording, 99)));

        IReadOnlyList<MetricPoint> minutes = history.Read(SeriesKey.CpuRecording, Tier.Minute, 0);

        Assert.Equal([new MetricPoint(Start, 20)], minutes);
    }

    [Fact]
    public void A_minute_whose_points_are_all_null_is_null()
    {
        var history = new MetricHistory();
        history.Add(Start, Sample((SeriesKey.CpuRecording, 1), (SeriesKey.DiskBusy, null)));
        history.Add(Start + 5_000, Sample((SeriesKey.CpuRecording, 1)));
        history.Add(Start + Minute, Sample((SeriesKey.CpuRecording, 1)));

        Assert.Equal([new MetricPoint(Start, null)], history.Read(SeriesKey.DiskBusy, Tier.Minute, 0));
        Assert.Equal(
            [new MetricPoint(Start, null), new MetricPoint(Start + 5_000, null), new MetricPoint(Start + Minute, null)],
            history.Read(SeriesKey.DiskBusy, Tier.Fine, 0));
    }

    [Fact]
    public void Losses_and_pressure_keep_their_worst_point()
    {
        string camDropped = SeriesKey.Camera("cam1", "dropped");
        string camSkipped = SeriesKey.Camera("cam1", "skipped");
        string camIn = SeriesKey.Camera("cam1", "in");
        var history = new MetricHistory();
        history.Add(Start, Sample((SeriesKey.Dropped, 1), (SeriesKey.PressureIo, 5), (camDropped, 0), (camSkipped, 7), (camIn, 2)));
        history.Add(Start + 5_000, Sample((SeriesKey.Dropped, 9), (SeriesKey.PressureIo, 1), (camDropped, 4), (camSkipped, 3), (camIn, 4)));
        history.Add(Start + Minute, Sample());

        Assert.Equal(9, history.Read(SeriesKey.Dropped, Tier.Minute, 0).Single().Value);
        Assert.Equal(5, history.Read(SeriesKey.PressureIo, Tier.Minute, 0).Single().Value);
        Assert.Equal(4, history.Read(camDropped, Tier.Minute, 0).Single().Value);
        Assert.Equal(7, history.Read(camSkipped, Tier.Minute, 0).Single().Value);
        Assert.Equal(3, history.Read(camIn, Tier.Minute, 0).Single().Value);
    }

    [Fact]
    public void The_fine_ring_holds_one_hour()
    {
        var history = new MetricHistory();
        for (int i = 0; i < 721; i++)
        {
            history.Add(Start + (i * 5_000L), Sample((SeriesKey.Load, i)));
        }

        IReadOnlyList<MetricPoint> fine = history.Read(SeriesKey.Load, Tier.Fine, 0);

        Assert.Equal(720, fine.Count);
        Assert.Equal(new MetricPoint(Start + 5_000, 1), fine[0]);
        Assert.Equal(new MetricPoint(Start + (720 * 5_000L), 720), fine[^1]);
    }

    [Fact]
    public void Five_minute_points_fold_from_minutes()
    {
        var history = new MetricHistory();
        for (int m = 0; m < 5; m++)
        {
            history.Add(Start + (m * Minute), Sample((SeriesKey.MemUsed, m * 10), (SeriesKey.Skipped, m)));
        }
        history.Add(Start + (5 * Minute), Sample((SeriesKey.MemUsed, 0), (SeriesKey.Skipped, 0)));
        Assert.Empty(history.Read(SeriesKey.MemUsed, Tier.FiveMinutes, 0));

        history.Add(Start + (6 * Minute), Sample((SeriesKey.MemUsed, 0), (SeriesKey.Skipped, 0)));

        Assert.Equal([new MetricPoint(Start, 20)], history.Read(SeriesKey.MemUsed, Tier.FiveMinutes, 0));
        Assert.Equal([new MetricPoint(Start, 4)], history.Read(SeriesKey.Skipped, Tier.FiveMinutes, 0));
    }

    [Fact]
    public void A_loaded_minute_joins_the_minute_ring_and_folds_without_raising_MinuteClosed()
    {
        var history = new MetricHistory();
        int raised = 0;
        history.MinuteClosed += (_, _) => raised++;
        history.LoadMinute(Start, Sample((SeriesKey.NetIn, 10)));
        history.LoadMinute(Start + Minute, Sample((SeriesKey.NetIn, 30)));
        history.LoadMinute(Start + (5 * Minute), Sample((SeriesKey.NetIn, 1)));

        Assert.Equal(0, raised);
        Assert.Equal(3, history.Read(SeriesKey.NetIn, Tier.Minute, 0).Count);
        Assert.Equal([new MetricPoint(Start, 20)], history.Read(SeriesKey.NetIn, Tier.FiveMinutes, 0));
    }

    [Fact]
    public void Read_returns_only_points_after_since()
    {
        var history = new MetricHistory();
        for (int i = 0; i < 4; i++)
        {
            history.Add(Start + (i * 5_000L), Sample((SeriesKey.NetOut, i)));
        }

        IReadOnlyList<MetricPoint> points = history.Read(SeriesKey.NetOut, Tier.Fine, Start + 5_000);

        Assert.Equal([new MetricPoint(Start + 10_000, 2), new MetricPoint(Start + 15_000, 3)], points);
        Assert.Empty(history.Read("no.such.key", Tier.Fine, 0));
    }

    [Fact]
    public void A_forgotten_camera_has_no_series()
    {
        string gone = SeriesKey.Camera("gone", "in");
        string kept = SeriesKey.Camera("kept", "in");
        var history = new MetricHistory();
        history.LoadMinute(Start - Minute, Sample((gone, 1)));
        history.Add(Start, Sample((gone, 1), (kept, 1)));
        history.Add(Start + Minute, Sample((gone, 1), (kept, 1)));

        history.Forget(key => key.StartsWith("cam.gone.", StringComparison.Ordinal));
        history.Add(Start + (2 * Minute), Sample((kept, 1)));

        Assert.DoesNotContain(gone, history.Keys);
        Assert.Contains(kept, history.Keys);
        foreach (Tier tier in Enum.GetValues<Tier>())
        {
            Assert.Empty(history.Read(gone, tier, 0));
        }
        Assert.Equal(2, history.Read(kept, Tier.Minute, 0).Count);
    }

    [Fact]
    public void Closing_a_minute_raises_MinuteClosed_once()
    {
        var history = new MetricHistory();
        var closed = new List<(long UnixMs, IReadOnlyDictionary<string, double?> Values)>();
        history.MinuteClosed += (unixMs, values) => closed.Add((unixMs, values));

        history.Add(Start + 1_000, Sample((SeriesKey.Inference, 4)));
        history.Add(Start + 6_000, Sample((SeriesKey.Inference, 6)));
        Assert.Empty(closed);
        history.Add(Start + Minute + 1_000, Sample((SeriesKey.Inference, 8)));
        history.Add(Start + Minute + 6_000, Sample((SeriesKey.Inference, 8)));

        (long unixMs, IReadOnlyDictionary<string, double?> values) = Assert.Single(closed);
        Assert.Equal(Start, unixMs);
        Assert.Equal(5, values[SeriesKey.Inference]);
    }
}
