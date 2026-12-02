using Bullseye.Contracts.Ai;
using Bullseye.Control.Host.Tier2;

namespace Bullseye.Control.Host.AiLoad;

/// <summary>
/// What the second look at skipped moments (<c>detection.recheck_skipped</c>) reports at a sample: where it stands, and the seconds of detector
/// time its jobs took since the control host started.
/// </summary>
public sealed record AiLoadRecheckReading(RecheckStatus Status, double DetectorSeconds);

/// <summary>
/// Whether the second look keeps up over the last <see cref="AiLoadRecheck.BehindHours"/> hours: <paramref name="GrewBy"/> is how many more
/// moments wait than then (null: not measured then or now), <paramref name="Dropped"/> how many were let go because too many waited.
/// </summary>
public sealed record AiLoadRecheckTrend(bool Behind, int? GrewBy, int Dropped);

/// <summary>The second look at a sample: where it stands and whether it keeps up.</summary>
public sealed record AiLoadRecheckNow(RecheckStatus Status, AiLoadRecheckTrend Trend);

/// <summary>
/// The second look's series in the AI load's ring (to see whether it keeps up), kept under <see cref="Source"/> a point a
/// minute like the rows': the moments waiting, the moments added and looked at a minute, those let go because too many waited a minute, the
/// detector's seconds a minute on its jobs, and from the AI host its pace (frames a second, the mean over the time a job ran; none in a minute
/// no job ran) and the live frames a minute skipped for want of time because they waited behind its frames. Kept only while some camera has the option on. Not
/// thread-safe: one sampler calls it.
/// </summary>
public sealed class AiLoadRecheck
{
    /// <summary>The series' source: <c>system/ai-load/series?source=recheck</c>.</summary>
    public const string Source = "recheck";

    /// <summary>The hours the "falls behind" check looks back over.</summary>
    public const int BehindHours = 3;

    /// <summary>This many more moments waiting, or more, is falling behind; fewer is not: spans come in bursts.</summary>
    public const int BehindMoments = 10;

    /// <summary>The waiting count of the window's start is read from its first this many minutes, and the end's from its last <see cref="EndMinutes"/>.</summary>
    public const int StartMinutes = 30;

    public const int EndMinutes = 10;

    public static readonly IReadOnlyList<string> Metrics = ["waiting", "added", "looked", "too_many", "detector", "pace", "live_skips"];

    private RecheckStatus? _before;
    private double _beforeSeconds;
    private RecheckPacingTotals? _beforePacing;

    /// <summary>Adds the sample's series to <paramref name="values"/>; <paramref name="elapsedSeconds"/> is the time since the previous sample.</summary>
    /// <param name="pacing">The AI host's pace totals in the same sample; null from an older AI host or none.</param>
    public void Sample(AiLoadRecheckReading? reading, double? elapsedSeconds, Dictionary<string, double?> values, RecheckPacingTotals? pacing = null)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (reading is null)
        {
            _before = null;
            _beforePacing = null;
            return;
        }

        SamplePacing(pacing, elapsedSeconds, values);

        RecheckStatus now = reading.Status;
        values[$"{Source}.waiting"] = now.Waiting;
        double? Rate(double grew) => _before is not null && elapsedSeconds > 0 ? Math.Round(grew / elapsedSeconds.Value * 60, 3) : null;
        values[$"{Source}.added"] = Rate(Grew(now.Added, _before?.Added));
        values[$"{Source}.looked"] = Rate(Grew(now.Looked, _before?.Looked));
        values[$"{Source}.too_many"] = Rate(Grew(now.TooMany, _before?.TooMany));
        values[$"{Source}.detector"] = Rate(Grew(reading.DetectorSeconds, _before is null ? null : _beforeSeconds));
        _before = now;
        _beforeSeconds = reading.DetectorSeconds;
    }

    // The pace over the time a job ran since the last sample, and the live busy skips in it a minute. AI host totals lower than before: it started again.
    private void SamplePacing(RecheckPacingTotals? now, double? elapsedSeconds, Dictionary<string, double?> values)
    {
        RecheckPacingTotals? before = _beforePacing;
        _beforePacing = now;
        if (now is null || before is null || elapsedSeconds is not > 0)
        {
            return;
        }

        bool restarted = now.RunningSeconds < before.RunningSeconds;
        double ran = restarted ? now.RunningSeconds : now.RunningSeconds - before.RunningSeconds;
        double frames = restarted ? now.Frames : now.Frames - before.Frames;
        long skips = restarted ? now.LiveSkips : now.LiveSkips - before.LiveSkips;
        values[$"{Source}.pace"] = ran > 0 ? Math.Round(Math.Max(0, frames) / ran, 3) : null;
        values[$"{Source}.live_skips"] = Math.Round(Math.Max(0, skips) / elapsedSeconds.Value * 60, 3);
    }

    /// <summary>Whether it keeps up, from the ring's last <see cref="BehindHours"/> hours.</summary>
    public static AiLoadRecheckTrend Trend(AiLoadRing ring, long nowUnixMs)
    {
        ArgumentNullException.ThrowIfNull(ring);
        int minutes = BehindHours * 60;
        IReadOnlyList<double?> waiting = ring.Series($"{Source}.waiting", nowUnixMs).Values;
        IReadOnlyList<double?> dropped = ring.Series($"{Source}.too_many", nowUnixMs).Values;
        double?[] window = [.. waiting.Skip(waiting.Count - minutes)];
        double? first = window.Take(StartMinutes).FirstOrDefault(value => value is not null);
        double? last = window.Skip(minutes - EndMinutes).LastOrDefault(value => value is not null);
        int? grew = first is double from && last is double to ? (int)Math.Round(to - from) : null;
        int gone = (int)Math.Round(dropped.Skip(dropped.Count - minutes).Sum(value => value ?? 0));
        return new AiLoadRecheckTrend(grew >= BehindMoments || gone > 0, grew, gone);
    }

    /// <summary>How much a running total grew; a total lower than before started again, so all of it is new.</summary>
    private static double Grew(double now, double? before) => before is double b && now >= b ? now - b : before is null ? 0 : now;
}
