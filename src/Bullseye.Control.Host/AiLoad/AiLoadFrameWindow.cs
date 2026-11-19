using Bullseye.Contracts.Ai;
using Bullseye.Diagnostics;

namespace Bullseye.Control.Host.AiLoad;

/// <summary>
/// The detector's frames and the modules' model runs over one stretch of time, as bucket counts: what the AI host's running totals grew by. Stretches
/// add up, so a minute's percentiles are those of all its frames, and never an average of shorter stretches' percentiles. Absent figures stay
/// absent: a stretch with no CPU clock gives no CPU series, not a zero. Its size is bounded: four histograms, and one for each module.
/// </summary>
public sealed class AiLoadFrameWindow
{
    /// <summary>
    /// The detector's series: per-frame milliseconds, but for the two about jobs (mean jobs computing as a frame started, percent of frames with
    /// any) and the three of the shadow confirm rule (tracks it would have confirmed sooner and those it would have added, all cameras, as
    /// counts over the stretch; and the mean ms sooner). <c>frame_cpu</c> and <c>frame_wait</c> are the inference thread's only, not those of
    /// any helper threads of a model.
    /// </summary>
    public static readonly IReadOnlyList<string> DetectorMetrics =
    [
        "p50", "p95", "p99", "frame_mean", "frame_cpu", "frame_wait", "frame_wait_p95", "gap_p95", "jobs_at_frame", "frames_with_jobs",
        "shadow_early", "shadow_early_ms", "shadow_rescued",
    ];

    /// <summary>A module's series: the milliseconds of one run of its models.</summary>
    public static readonly IReadOnlyList<string> ModuleMetrics = ["run_p50", "run_p95"];

    private readonly Part _wall = new();
    private readonly Part _cpu = new();
    private readonly Part _wait = new();
    private readonly Part _gaps = new();
    private readonly Dictionary<string, Part> _runs = new(StringComparer.Ordinal);
    private readonly long[] _jobs = new long[4];
    private long _jobsSum;

    // The shadow confirm rule's counts over the stretch, all cameras; whether any camera's were counted (else its series are absent, not 0).
    private bool _shadowCounted;
    private long _shadowEarly;
    private long _shadowEarlyMs;
    private long _shadowRescued;

    // Scratch for one difference, so a sample allocates no more of these.
    private readonly long[] _now = new long[TimeHistogram.Buckets];
    private readonly long[] _before = new long[TimeHistogram.Buckets];
    private readonly long[] _grown = new long[TimeHistogram.Buckets];

    /// <summary>Empties it.</summary>
    public void Clear()
    {
        _wall.Clear();
        _cpu.Clear();
        _wait.Clear();
        _gaps.Clear();
        _runs.Clear();
        Array.Clear(_jobs);
        _jobsSum = 0;
        _shadowCounted = false;
        _shadowEarly = _shadowEarlyMs = _shadowRescued = 0;
    }

    /// <summary>What the detector's totals grew by since <paramref name="before"/> (null: there was no count yet, so all of it is new).</summary>
    public void AddDetector(DetectorFrames? now, DetectorFrames? before)
    {
        if (now is null)
        {
            return;
        }

        AddGrowth(_wall, now.Wall, before?.Wall);
        AddGrowth(_cpu, now.ThreadCpu, before?.ThreadCpu);
        AddGrowth(_wait, now.RunQueueWait, before?.RunQueueWait);
        for (int i = 0; i < _jobs.Length && i < now.FramesByComputingJobs.Count; i++)
        {
            long had = before is not null && i < before.FramesByComputingJobs.Count ? before.FramesByComputingJobs[i] : 0;
            _jobs[i] += Math.Max(0, now.FramesByComputingJobs[i] - had);
        }

        _jobsSum += Math.Max(0, now.ComputingJobsSum - (before?.ComputingJobsSum ?? 0));
    }

    /// <summary>What a camera's gaps grew by. Returns its own figures over the stretch, which also join all the cameras' gaps.</summary>
    public (double? P50, double? P95, double? Max) AddCameraGaps(TimeCounts? now, TimeCounts? before)
    {
        long sum = Grow(now, before);
        Add(_gaps, sum);
        return (Rounded(TimeHistogram.PercentileMs(_grown, 0.5)), Rounded(TimeHistogram.PercentileMs(_grown, 0.95)), Rounded(TimeHistogram.MaxMs(_grown)));
    }

    /// <summary>What a camera's shadow confirm counts grew by over the stretch: tracks confirmed sooner, the ms sooner added up, and tracks added.</summary>
    public void AddCameraShadow(long early, long earlyMs, long rescued)
    {
        _shadowCounted = true;
        _shadowEarly += early;
        _shadowEarlyMs += earlyMs;
        _shadowRescued += rescued;
    }

    /// <summary>What a module's model runs grew by.</summary>
    public void AddModelRuns(string module, TimeCounts? now, TimeCounts? before)
    {
        if (now is null)
        {
            return;
        }

        if (!_runs.TryGetValue(module, out Part? part))
        {
            part = new Part();
            _runs[module] = part;
        }

        AddGrowth(part, now, before);
    }

    /// <summary>Adds another stretch to this one.</summary>
    public void Add(AiLoadFrameWindow other)
    {
        ArgumentNullException.ThrowIfNull(other);
        _wall.Add(other._wall);
        _cpu.Add(other._cpu);
        _wait.Add(other._wait);
        _gaps.Add(other._gaps);
        foreach ((string module, Part part) in other._runs)
        {
            if (!_runs.TryGetValue(module, out Part? mine))
            {
                mine = new Part();
                _runs[module] = mine;
            }

            mine.Add(part);
        }

        for (int i = 0; i < _jobs.Length; i++)
        {
            _jobs[i] += other._jobs[i];
        }

        _jobsSum += other._jobsSum;
        _shadowCounted |= other._shadowCounted;
        _shadowEarly += other._shadowEarly;
        _shadowEarlyMs += other._shadowEarlyMs;
        _shadowRescued += other._shadowRescued;
    }

    /// <summary>The median and the 95th percentile of the frames' wall time.</summary>
    public (double? P50, double? P95) FrameMs => (Rounded(_wall.Percentile(0.5)), Rounded(_wall.Percentile(0.95)));

    /// <summary>Every series' value for the stretch, keyed as the day's ring keeps them; null where it holds nothing to say. A module without a run has no key.</summary>
    public void WriteTo(IDictionary<string, double?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        string d = AiLoadBuilder.Detector;
        values[$"{d}.p50"] = Rounded(_wall.Percentile(0.5));
        values[$"{d}.p95"] = Rounded(_wall.Percentile(0.95));
        values[$"{d}.p99"] = Rounded(_wall.Percentile(0.99));
        values[$"{d}.frame_mean"] = Rounded(_wall.MeanMs);
        values[$"{d}.frame_cpu"] = Rounded(_cpu.MeanMs);
        values[$"{d}.frame_wait"] = Rounded(_wait.MeanMs);
        values[$"{d}.frame_wait_p95"] = Rounded(_wait.Percentile(0.95));
        values[$"{d}.gap_p95"] = Rounded(_gaps.Percentile(0.95));
        long frames = _jobs.Sum();
        values[$"{d}.jobs_at_frame"] = frames > 0 ? Math.Round((double)_jobsSum / frames, 3) : null;
        values[$"{d}.frames_with_jobs"] = frames > 0 ? Math.Round(100.0 * (frames - _jobs[0]) / frames, 3) : null;
        values[$"{d}.shadow_early"] = _shadowCounted ? _shadowEarly : null;
        values[$"{d}.shadow_early_ms"] = _shadowEarly > 0 ? Math.Round((double)_shadowEarlyMs / _shadowEarly, 3) : null;
        values[$"{d}.shadow_rescued"] = _shadowCounted ? _shadowRescued : null;
        foreach ((string module, Part part) in _runs)
        {
            values[$"{module}.run_p50"] = Rounded(part.Percentile(0.5));
            values[$"{module}.run_p95"] = Rounded(part.Percentile(0.95));
        }
    }

    private void AddGrowth(Part part, TimeCounts? now, TimeCounts? before)
    {
        long sum = Grow(now, before);
        Add(part, sum);
    }

    private void Add(Part part, long sum)
    {
        for (int i = 0; i < _grown.Length; i++)
        {
            part.Counts[i] += _grown[i];
        }

        part.SumUs += sum;
    }

    /// <summary>Leaves in <see cref="_grown"/> what the counts grew by, and returns what their sum did. A total that went down started again: all of it is new.</summary>
    private long Grow(TimeCounts? now, TimeCounts? before)
    {
        Array.Clear(_grown);
        if (now is null)
        {
            return 0;
        }

        Expand(now, _now);
        Expand(before, _before);
        bool again = TimeHistogram.Total(_now) < TimeHistogram.Total(_before);
        for (int i = 0; i < _grown.Length; i++)
        {
            _grown[i] = again ? _now[i] : Math.Max(0, _now[i] - _before[i]);
        }

        return again ? now.SumUs : Math.Max(0, now.SumUs - (before?.SumUs ?? 0));
    }

    private static void Expand(TimeCounts? counts, long[] into)
    {
        Array.Clear(into);
        if (counts is null)
        {
            return;
        }

        for (int i = 0; i < counts.Buckets.Count && i < counts.Counts.Count; i++)
        {
            if (counts.Buckets[i] < TimeHistogram.Buckets)
            {
                into[counts.Buckets[i]] = (long)counts.Counts[i];
            }
        }
    }

    private static double? Rounded(double? value) => value is double v ? Math.Round(v, 3) : null;

    private sealed class Part
    {
        public long[] Counts { get; } = new long[TimeHistogram.Buckets];

        public long SumUs { get; set; }

        public double? MeanMs => TimeHistogram.Total(Counts) is > 0 and var total ? SumUs / 1000.0 / total : null;

        public double? Percentile(double share) => TimeHistogram.PercentileMs(Counts, share);

        public void Add(Part other)
        {
            for (int i = 0; i < Counts.Length; i++)
            {
                Counts[i] += other.Counts[i];
            }

            SumUs += other.SumUs;
        }

        public void Clear()
        {
            Array.Clear(Counts);
            SumUs = 0;
        }
    }
}
