using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.SystemHealth;

namespace Bullseye.Control.Host.AiLoad;

/// <summary>
/// The AI load (2026-11-15): every <see cref="Interval"/> it reads the AI host's status the system sampler last read (never asking the
/// AI host again), the tier-2 queue and the modules' own figures, turns them into each row's figures (<see cref="AiLoadBuilder"/>), and
/// keeps the minute's mean of each series in the <see cref="AiLoadRing"/> when the minute closes. It also judges, for the health alarm,
/// which modules are stuck and which run far over their usual load (<see cref="Troubles"/>). Nothing a sample does stops the sampling.
/// </summary>
public sealed class AiLoadSampler(
    SystemFacts facts,
    AiLoadRing ring,
    ModuleRegistry registry,
    ModuleFigureIntake figures,
    Func<IReadOnlyDictionary<string, int>> queue,
    TimeProvider time,
    ILogger<AiLoadSampler> log,
    Func<string, long>? dropped = null,
    Func<AiLoadRecheckReading?>? recheck = null) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    /// <summary>
    /// "Far over its usual load": the last <see cref="RecentMinutes"/> minutes' mean is more than this many times the usual, the 95th
    /// percentile of the day before them: the detector and the modules work in bursts (motion, passing vehicles), so a busy stretch
    /// like the day's own bursts is usual, and only a load well above them is not.
    /// </summary>
    public const double OverFactor = 3;

    /// <summary>The recent stretch the "over its usual load" check reads, in minutes.</summary>
    public const int RecentMinutes = 10;

    /// <summary>Below this many seconds of work a minute (a tenth of one core) no load is far over anything.</summary>
    public const double OverFloorSecondsPerMinute = 6;

    /// <summary>The usual load needs at least half the day before the recent stretch measured, so a box a few hours old raises nothing.</summary>
    public const int UsualMinutes = (AiLoadRing.Slots - RecentMinutes) / 2;

    /// <summary>Hysteresis: a row over its usual stays so until its last <see cref="ClearMinutes"/> minutes are under this many times the usual.</summary>
    public const double ClearFactor = 2;

    /// <summary>The stretch that has to be back under <see cref="ClearFactor"/> times the usual before the alarm ends.</summary>
    public const int ClearMinutes = 5;

    /// <summary>The sparkline's points: a day in ten-minute means.</summary>
    public const int SparkPoints = 144;

    private readonly AiLoadBuilder _builder = new();
    private readonly AiLoadRecheck _recheck = new();
    private readonly Dictionary<string, (double Sum, int Count)> _minute = new(StringComparer.Ordinal);
    private readonly AiLoadFrameWindow _minuteFrames = new();
    private long _openMinute = -1;
    private SystemFactsReading? _lastReading;
    private readonly HashSet<string> _over = new(StringComparer.Ordinal);
    private AiLoadNow _now = AiLoadNow.Empty;
    private IReadOnlyList<AiLoadTrouble> _troubles = [];
    private bool _failing;
    private bool _recheckFailing;

    /// <summary>The last sample's rows.</summary>
    public AiLoadNow Now => Volatile.Read(ref _now);

    /// <summary>The modules stuck, or far over their usual load, at the last sample: what the health alarm raises.</summary>
    public IReadOnlyList<AiLoadTrouble> Troubles => Volatile.Read(ref _troubles);

    public AiLoadRing Ring => ring;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        ring.Load(time.GetUtcNow().ToUnixTimeMilliseconds());
        try
        {
            using var timer = new PeriodicTimer(Interval, time);
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                SampleOnce();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>One sample. Never throws.</summary>
    internal void SampleOnce()
    {
        try
        {
            SystemFactsReading reading = facts.Latest;
            long unixMs = time.GetUtcNow().ToUnixTimeMilliseconds();

            // The AI host's figures are those of the system sampler's last reading: a reading already used gives no new rates. A new one
            // is a new object, whatever the wall clock says (a clock stepped back never stops the sampling); the time between two is
            // measured on the monotonic clock.
            if (ReferenceEquals(reading, _lastReading) && Now.Sources.Count > 0)
            {
                return;
            }

            double? elapsed = _lastReading is { Stamp: > 0 } before && reading.Stamp > 0 ? time.GetElapsedTime(before.Stamp, reading.Stamp).TotalSeconds : null;
            _lastReading = reading;
            AiStatusReply? ai = reading.Ai;
            long at = reading.UnixMs > 0 ? reading.UnixMs : unixMs;
            ModuleManifest[] modules = [.. registry.All.Where(module => module.Tier2 is not null || module.Metrics.Count > 0)];
            string detectorName = registry.Find(AiLoadBuilder.Detector)?.Name ?? "Detection";
            (AiLoadNow now, Dictionary<string, double?> values) = _builder.Sample(ai, at, detectorName, modules, queue(), figures.Latest, dropped, elapsed);

            // The second look at skipped moments, while some camera has it on: its series beside the rows', and whether it keeps up.
            AiLoadRecheckReading? second = ReadRecheck();
            _recheck.Sample(second, elapsed, values, ai?.RecheckPacing);
            Add(at, values);
            if (second is not null)
            {
                now = now with { Recheck = new AiLoadRecheckNow(second.Status, RecheckTrend(at)) };
            }

            Volatile.Write(ref _now, now);
            Volatile.Write(ref _troubles, Judge(now, at));
            _failing = false;
        }
        catch (Exception error)
        {
            if (!_failing)
            {
                _failing = true;
                AiLoadLog.SampleFailed(log, error.Message);
            }
        }
    }

    /// <summary>A day of one series in ten-minute means, oldest first, for a row's sparkline.</summary>
    public (long StartUnixMs, int StepMs, IReadOnlyList<double?> Values) Spark(string key, long nowUnixMs)
    {
        (long start, IReadOnlyList<double?> minutes) = ring.Series(key, nowUnixMs);
        int per = AiLoadRing.Slots / SparkPoints;
        var points = new double?[SparkPoints];
        for (int i = 0; i < SparkPoints; i++)
        {
            double[] measured = [.. minutes.Skip(i * per).Take(per).Where(value => value is not null).Select(value => value!.Value)];
            points[i] = measured.Length > 0 ? Math.Round(measured.Average(), 3) : null;
        }

        return (start, per * AiLoadRing.StepMs, points);
    }

    /// <summary>The second look's reading; null, logged once until it reads again, when it cannot be read (a busy log database), so the rows are still sampled.</summary>
    private AiLoadRecheckReading? ReadRecheck()
    {
        try
        {
            AiLoadRecheckReading? reading = recheck?.Invoke();
            _recheckFailing = false;
            return reading;
        }
        catch (Exception error)
        {
            if (!_recheckFailing)
            {
                _recheckFailing = true;
                AiLoadLog.RecheckFailed(log, error.Message);
            }

            return null;
        }
    }

    /// <summary>Whether the second look at skipped moments keeps up over its last hours (<see cref="AiLoadRecheck.Trend"/>).</summary>
    public AiLoadRecheckTrend RecheckTrend(long nowUnixMs) => AiLoadRecheck.Trend(ring, nowUnixMs);

    /// <summary>
    /// Whether the source's live load of the last <see cref="RecentMinutes"/> minutes is far over its usual: more than <see cref="OverFactor"/>
    /// times the 95th percentile of the day before them (at least <see cref="UsualMinutes"/> measured minutes), and over the floor. Its last
    /// <see cref="ClearMinutes"/> minutes have to be over both as well: they are the stretch <see cref="Settled"/> judges, so a row that has
    /// just settled (those minutes under <see cref="ClearFactor"/> times) is never over again on the busy minutes still in the 10, only on
    /// new load that lifts its last minutes over <see cref="OverFactor"/> times themselves.
    /// </summary>
    public bool OverUsual(string source, long nowUnixMs) =>
        Usual(source, nowUnixMs) is { } load
        && load.Recent > OverFloorSecondsPerMinute && load.Recent > load.Usual * OverFactor
        && load.Last > OverFloorSecondsPerMinute && load.Last > load.Usual * OverFactor;

    /// <summary>Whether a row over its usual has settled: its last <see cref="ClearMinutes"/> minutes under <see cref="ClearFactor"/> times the usual, or under the floor.</summary>
    public bool Settled(string source, long nowUnixMs) =>
        Usual(source, nowUnixMs) is not { } load || load.Last < load.Usual * ClearFactor || load.Last <= OverFloorSecondsPerMinute;

    /// <summary>
    /// The usual, recent and last loads of the source's live work: each minute's load less its time on old footage (catch-up, re-index,
    /// measure: work someone asked for, which the page shows but which is no sign of trouble). A minute with no background series (kept
    /// before it was counted, or the detector's) is all live.
    /// </summary>
    private (double Usual, double Recent, double Last)? Usual(string source, long nowUnixMs)
    {
        (_, IReadOnlyList<double?> load) = ring.Series($"{source}.load", nowUnixMs);
        (_, IReadOnlyList<double?> background) = ring.Series($"{source}.background", nowUnixMs);
        double?[] minutes = [.. load.Select((value, i) => value is double v ? Math.Max(0, v - (background[i] ?? 0)) : (double?)null)];
        double[] recent = [.. minutes.Skip(minutes.Length - RecentMinutes).Where(v => v is not null).Select(v => v!.Value)];
        double[] last = [.. minutes.Skip(minutes.Length - ClearMinutes).Where(v => v is not null).Select(v => v!.Value)];
        double[] before = [.. minutes.Take(minutes.Length - RecentMinutes).Where(v => v is not null).Select(v => v!.Value).Order()];
        if (recent.Length < RecentMinutes / 2 || before.Length < UsualMinutes)
        {
            return null;
        }

        double usual = before[Math.Min(before.Length - 1, (int)Math.Ceiling(before.Length * 0.95) - 1)];
        return (usual, recent.Average(), last.Length > 0 ? last.Average() : 0);
    }

    private List<AiLoadTrouble> Judge(AiLoadNow now, long unixMs)
    {
        var troubles = new List<AiLoadTrouble>();
        foreach (AiLoadSourceNow source in now.Sources)
        {
            if (source.StuckSinceUnixMs is long since)
            {
                troubles.Add(new AiLoadTrouble(source.Id, source.Name, Stuck: true, DateTimeOffset.FromUnixTimeMilliseconds(since)));
                continue;
            }

            // Over at 3 times its usual (the last 10 minutes and the last 5); back only under 2 times for 5 minutes, so a load near the
            // line does not flap the alarm. Settled, the last 5 are under 2 times, so the busy minutes still in the 10 cannot reopen it.
            bool over = source.State is not null && (_over.Contains(source.Id) ? !Settled(source.Id, unixMs) : OverUsual(source.Id, unixMs));
            if (over)
            {
                _over.Add(source.Id);
                troubles.Add(new AiLoadTrouble(source.Id, source.Name, Stuck: false, null));
            }
            else
            {
                _over.Remove(source.Id);
            }
        }

        return troubles;
    }

    /// <summary>
    /// Adds a sample to its minute; a sample of a later minute closes the open one into the ring as each series' mean. The per-frame series are
    /// not means of the samples: theirs are worked out from all the minute's frames together, whatever each sample held.
    /// </summary>
    private void Add(long unixMs, Dictionary<string, double?> values)
    {
        long minute = unixMs / AiLoadRing.StepMs;
        if (_openMinute >= 0 && minute != _openMinute)
        {
            var means = new Dictionary<string, double?>(_minute.Count, StringComparer.Ordinal);
            foreach ((string key, (double sum, int count)) in _minute)
            {
                means[key] = count > 0 ? sum / count : null;
            }

            _minuteFrames.WriteTo(means);
            ring.Record(_openMinute * AiLoadRing.StepMs, means);
            _minute.Clear();
            _minuteFrames.Clear();
        }

        _minuteFrames.Add(_builder.LastWindow);
        _openMinute = minute;
        foreach ((string key, double? value) in values)
        {
            (double sum, int count) = _minute.TryGetValue(key, out var held) ? held : (0, 0);
            _minute[key] = value is double v ? (sum + v, count + 1) : (sum, count);
        }
    }
}

/// <summary>A row the health alarm names: stuck since a moment, or far over its usual load.</summary>
public sealed record AiLoadTrouble(string Source, string Name, bool Stuck, DateTimeOffset? Since);
