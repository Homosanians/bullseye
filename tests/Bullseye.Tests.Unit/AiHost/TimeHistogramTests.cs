using Bullseye.Diagnostics;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>The bounded histogram behind the detector's per-frame figures.</summary>
public sealed class TimeHistogramTests
{
    private static long[] Counts(TimeHistogram histogram)
    {
        long[] counts = new long[TimeHistogram.Buckets];
        histogram.CopyTo(counts);
        return counts;
    }

    [Fact]
    public void An_empty_histogram_has_no_percentile_and_no_maximum()
    {
        long[] counts = Counts(new TimeHistogram());
        Assert.Null(TimeHistogram.PercentileMs(counts, 0.5));
        Assert.Null(TimeHistogram.MaxMs(counts));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    [InlineData(175)]
    [InlineData(220)]
    [InlineData(350)]
    [InlineData(500)]
    [InlineData(5000)]
    public void One_value_comes_back_within_its_bucket(double ms)
    {
        var histogram = new TimeHistogram();
        histogram.Record(TimeSpan.FromMilliseconds(ms));
        long[] counts = Counts(histogram);

        Assert.InRange(TimeHistogram.PercentileMs(counts, 0.5)!.Value, (ms * 0.985) - 0.13, (ms * 1.015) + 0.13);
        Assert.InRange(TimeHistogram.MaxMs(counts)!.Value, ms, (ms * 1.04) + 0.13);
        Assert.Equal((long)(ms * 1000), histogram.SumMicroseconds);
    }

    [Theory]
    [InlineData(175, 5)]
    [InlineData(350, 9)]
    [InlineData(500, 9)]
    public void Buckets_are_fine_enough_where_decisions_are_made(double ms, double widest)
    {
        int bucket = TimeHistogram.BucketOf((long)(ms * 1000));
        Assert.True(TimeHistogram.UpperMs(bucket) - TimeHistogram.LowerMs(bucket) <= widest);
    }

    [Fact]
    public void Percentiles_follow_the_frames_and_not_their_average()
    {
        var histogram = new TimeHistogram();
        for (int i = 0; i < 900; i++)
        {
            histogram.Record(TimeSpan.FromMilliseconds(200));
        }

        for (int i = 0; i < 90; i++)
        {
            histogram.Record(TimeSpan.FromMilliseconds(400));
        }

        for (int i = 0; i < 10; i++)
        {
            histogram.Record(TimeSpan.FromMilliseconds(1600));
        }

        long[] counts = Counts(histogram);
        Assert.InRange(TimeHistogram.PercentileMs(counts, 0.50)!.Value, 197, 203);
        Assert.InRange(TimeHistogram.PercentileMs(counts, 0.95)!.Value, 394, 406);
        Assert.InRange(TimeHistogram.PercentileMs(counts, 0.99)!.Value, 394, 406);
        Assert.InRange(TimeHistogram.PercentileMs(counts, 0.999)!.Value, 1570, 1630);
    }

    [Fact]
    public void A_value_past_the_end_stays_in_the_last_bucket_and_a_negative_one_in_the_first()
    {
        var histogram = new TimeHistogram();
        histogram.Record(TimeSpan.FromHours(3));
        histogram.Record(TimeSpan.FromMilliseconds(-5));
        long[] counts = Counts(histogram);

        Assert.Equal(1, counts[^1]);
        Assert.Equal(1, counts[0]);
        Assert.Equal(2, counts.Sum());
    }

    [Fact]
    public void Durations_of_none_read_as_zero_and_not_as_the_middle_of_their_bucket()
    {
        var histogram = new TimeHistogram();
        histogram.Record(TimeSpan.Zero);

        Assert.Equal(0, TimeHistogram.PercentileMs(Counts(histogram), 0.95));
    }

    [Fact]
    public void Every_bucket_starts_where_the_one_before_it_ends()
    {
        for (int bucket = 1; bucket < TimeHistogram.Buckets; bucket++)
        {
            Assert.Equal(TimeHistogram.UpperMs(bucket - 1), TimeHistogram.LowerMs(bucket));
            Assert.Equal(bucket, TimeHistogram.BucketOf((long)Math.Round(TimeHistogram.LowerMs(bucket) * 1000)));
        }
    }

    [Fact]
    public void Recording_allocates_nothing()
    {
        var histogram = new TimeHistogram();
        histogram.Record(TimeSpan.FromMilliseconds(1));
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10_000; i++)
        {
            histogram.Record(TimeSpan.FromMilliseconds(i % 900));
        }

        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
    }

    [Fact]
    public async Task Writers_on_several_threads_lose_nothing()
    {
        var histogram = new TimeHistogram();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            for (int i = 0; i < 20_000; i++)
            {
                histogram.Record(TimeSpan.FromMilliseconds(5));
            }
        })));

        Assert.Equal(80_000, Counts(histogram).Sum());
        Assert.Equal(80_000 * 5_000, histogram.SumMicroseconds);
    }
}
