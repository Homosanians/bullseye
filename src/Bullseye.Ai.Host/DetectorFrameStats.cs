using Bullseye.Contracts.Ai;
using Bullseye.Diagnostics;

namespace Bullseye.Ai.Host;

/// <summary>
/// How many tier-2 jobs are computing right now: decoding, running models, tracking or making pictures, not waiting for footage or for the
/// detector. It is counted by the jobs themselves as each piece of work starts and ends, so a job thread that lives a second is never missed,
/// and a job that holds its place but does not compute does not count. A second look's frames in the detector are the detector's own work.
/// </summary>
public sealed class ComputingJobs
{
    private int _now;

    public int Now => Volatile.Read(ref _now);

    public void Enter() => Interlocked.Increment(ref _now);

    public void Exit() => Interlocked.Decrement(ref _now);
}

/// <summary>
/// What the detector's live frames took, all cameras together, as running totals for the AI load: the wall time of each detector call, the
/// inference thread's CPU time and run-queue wait in it (that one thread's only, not any helper threads of a model), and the jobs computing as it
/// started. Fixed size; a frame allocates nothing.
/// </summary>
public sealed class DetectorFrameStats
{
    /// <summary>Frames are counted by 0, 1, 2, and this many or more jobs computing.</summary>
    public const int JobsBuckets = 4;

    private readonly long[] _framesByJobs = new long[JobsBuckets];
    private long _jobsSum;

    public TimeHistogram Wall { get; } = new();

    public TimeHistogram ThreadCpu { get; } = new();

    public TimeHistogram RunQueueWait { get; } = new();

    /// <summary>One analysed frame. A figure either reading lacks (-1) is not counted: absent is not zero.</summary>
    public void Record(TimeSpan wall, in ThreadClockReading before, in ThreadClockReading after, int computingJobs)
    {
        Wall.Record(wall);
        if (before.CpuNanoseconds >= 0 && after.CpuNanoseconds >= 0)
        {
            ThreadCpu.RecordMicroseconds((after.CpuNanoseconds - before.CpuNanoseconds) / 1000);
        }

        if (before.RunQueueWaitNanoseconds >= 0 && after.RunQueueWaitNanoseconds >= 0)
        {
            RunQueueWait.RecordMicroseconds((after.RunQueueWaitNanoseconds - before.RunQueueWaitNanoseconds) / 1000);
        }

        int jobs = Math.Max(0, computingJobs);
        Interlocked.Increment(ref _framesByJobs[Math.Min(jobs, JobsBuckets - 1)]);
        Interlocked.Add(ref _jobsSum, jobs);
    }

    public DetectorFrames ToWire()
    {
        var frames = new DetectorFrames
        {
            Wall = ToWire(Wall),
            ThreadCpu = ToWire(ThreadCpu),
            RunQueueWait = ToWire(RunQueueWait),
            ComputingJobsSum = Interlocked.Read(ref _jobsSum),
        };
        for (int i = 0; i < JobsBuckets; i++)
        {
            frames.FramesByComputingJobs.Add(Interlocked.Read(ref _framesByJobs[i]));
        }

        return frames;
    }

    /// <summary>The histogram's non-empty buckets; null when it has counted nothing.</summary>
    public static TimeCounts? ToWire(TimeHistogram histogram)
    {
        ArgumentNullException.ThrowIfNull(histogram);
        long[] counts = new long[TimeHistogram.Buckets];
        histogram.CopyTo(counts);
        TimeCounts? wire = null;
        for (int i = 0; i < counts.Length; i++)
        {
            if (counts[i] > 0)
            {
                wire ??= new TimeCounts { SumUs = histogram.SumMicroseconds };
                wire.Buckets.Add((uint)i);
                wire.Counts.Add((ulong)counts[i]);
            }
        }

        return wire;
    }
}

/// <summary>
/// One camera's gaps between analysed frames while it is awake, by the frames' own times, which is what its tracker sees: lookback frames count
/// at their own spacing, and neither the first frame of a wake nor a frame of the slow floor between wakes makes a gap. One writer at a time.
/// </summary>
public sealed class FrameGapMeter
{
    private long _wake;
    private DateTimeOffset? _last;

    public TimeHistogram Histogram { get; } = new();

    /// <param name="wake">The wake the frame was offered in (<see cref="SlotFrame.Wake"/>), fixed when it was offered, since its detections come back later; 0: the camera was asleep.</param>
    /// <param name="at">The analysed frame's time.</param>
    public void Note(long wake, DateTimeOffset at)
    {
        if (wake == 0)
        {
            _last = null;
            return;
        }

        if (wake == _wake && _last is { } last && at > last)
        {
            Histogram.Record(at - last);
        }

        _wake = wake;
        _last = at;
    }
}
