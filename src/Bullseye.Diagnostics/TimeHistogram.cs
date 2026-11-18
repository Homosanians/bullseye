using System.Numerics;

namespace Bullseye.Diagnostics;

/// <summary>
/// Durations counted into a fixed set of buckets, as running totals: a reader takes the difference of two looks, so any number of readers can
/// look without taking anything from each other. Bucket widths grow with the value, 32 to each doubling, so a value is known to about 3 %
/// (4 ms at 175 ms, 8 ms at 400 ms); below 4 ms a bucket is 128 µs wide. It holds up to about 134 s, and anything longer stays in the last
/// bucket. Its size is fixed (<see cref="Buckets"/> counters, about 4 KB); recording takes no lock and allocates nothing, from any thread.
/// </summary>
public sealed class TimeHistogram
{
    /// <summary>How many buckets every histogram has: the hosts share this layout, so it never travels with the counts.</summary>
    public const int Buckets = 512;

    private const int UnitShift = 7;
    private const int SubBits = 5;
    private const int PerDoubling = 1 << SubBits;

    private readonly long[] _counts = new long[Buckets];
    private long _sumMicroseconds;

    /// <summary>All the time recorded so far, in microseconds.</summary>
    public long SumMicroseconds => Interlocked.Read(ref _sumMicroseconds);

    /// <summary>Counts one duration; a negative one counts as none.</summary>
    public void Record(TimeSpan duration) => RecordMicroseconds(duration.Ticks / TimeSpan.TicksPerMicrosecond);

    /// <inheritdoc cref="Record"/>
    public void RecordMicroseconds(long microseconds)
    {
        long value = Math.Max(0, microseconds);
        Interlocked.Increment(ref _counts[BucketOf(value)]);
        Interlocked.Add(ref _sumMicroseconds, value);
    }

    /// <summary>The counts so far. Each is read whole; a frame recorded meanwhile may be in the next look only.</summary>
    public void CopyTo(Span<long> counts)
    {
        for (int i = 0; i < Buckets; i++)
        {
            counts[i] = Volatile.Read(ref _counts[i]);
        }
    }

    /// <summary>The bucket a duration falls in.</summary>
    public static int BucketOf(long microseconds)
    {
        ulong unit = (ulong)Math.Max(0, microseconds) >> UnitShift;
        if (unit < PerDoubling)
        {
            return (int)unit;
        }

        int top = BitOperations.Log2(unit);
        int doubling = top - SubBits;
        int bucket = PerDoubling + (doubling * PerDoubling) + (int)((unit >> doubling) - PerDoubling);
        return Math.Min(bucket, Buckets - 1);
    }

    /// <summary>Where the bucket starts, in milliseconds.</summary>
    public static double LowerMs(int bucket)
    {
        if (bucket < PerDoubling)
        {
            return (bucket << UnitShift) / 1000.0;
        }

        int doubling = (bucket - PerDoubling) / PerDoubling;
        long unit = (long)(PerDoubling + ((bucket - PerDoubling) % PerDoubling)) << doubling;
        return (unit << UnitShift) / 1000.0;
    }

    /// <summary>Where the bucket ends, in milliseconds.</summary>
    public static double UpperMs(int bucket) =>
        bucket + 1 < Buckets ? LowerMs(bucket + 1) : (1L << (20 + UnitShift)) / 1000.0;

    /// <summary>
    /// The nearest-rank percentile of the counts (0 &lt; <paramref name="share"/> &lt;= 1): the middle of the bucket it falls in, and 0 for the first
    /// bucket, which is where durations of none are. Null without counts.
    /// </summary>
    public static double? PercentileMs(ReadOnlySpan<long> counts, double share)
    {
        long total = Total(counts);
        if (total == 0)
        {
            return null;
        }

        long rank = Math.Clamp((long)Math.Ceiling(share * total), 1, total);
        long seen = 0;
        for (int i = 0; i < counts.Length; i++)
        {
            seen += counts[i];
            if (seen >= rank)
            {
                return i == 0 ? 0 : (LowerMs(i) + UpperMs(i)) / 2;
            }
        }

        return null;
    }

    /// <summary>The end of the highest bucket with a count: the longest duration, known to its bucket. Null without counts.</summary>
    public static double? MaxMs(ReadOnlySpan<long> counts)
    {
        for (int i = counts.Length - 1; i >= 0; i--)
        {
            if (counts[i] > 0)
            {
                return UpperMs(i);
            }
        }

        return null;
    }

    /// <summary>How many durations the counts hold.</summary>
    public static long Total(ReadOnlySpan<long> counts)
    {
        long total = 0;
        foreach (long count in counts)
        {
            total += count;
        }

        return total;
    }
}
