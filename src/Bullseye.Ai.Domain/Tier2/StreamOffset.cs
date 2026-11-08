using Bullseye.Ai.Domain.Frames;

namespace Bullseye.Ai.Domain.Tier2;

/// <summary>How much a stream's picture changed between two of its frames, per second, stamped halfway between them.</summary>
public readonly record struct ChangeSample(DateTimeOffset At, double Rate);

/// <summary>A measured offset: how much later the main stream shows a moment than the sub stream (main = sub + offset), and how well the two agreed.</summary>
/// <param name="Score">The peak correlation of the two streams' change, from <see cref="StreamOffset.MinScore"/> to 1.</param>
/// <param name="Prominence">How far the peak stands over the best lag outside it (<see cref="StreamOffset.MinProminence"/> at least).</param>
/// <param name="Resolution">
/// What the offset is good to: half a frame of the slower stream. A change is only seen at a frame, so the curves can agree on any
/// lag within that much; the 10 ms steps are finer than the measurement.
/// </param>
/// <summary>The best lag found, before any threshold: what <see cref="StreamOffset.Measure"/> decides on.</summary>
/// <param name="AtEdge">The peak is at the end of the lags searched: the true lag may lie beyond.</param>
public sealed record OffsetPeak(TimeSpan Lag, double Score, double Prominence, bool AtEdge, TimeSpan Resolution);

public sealed record OffsetMeasurement(TimeSpan Offset, double Score, double Prominence, TimeSpan Resolution, int SubSamples, int MainSamples);

/// <summary>
/// The sub-to-main offset (1f Task 8). Sub and main come from separate encoders, so one shows a moment 100-500 ms before
/// the other. Both streams of one window are decoded small, each frame's change from the one before is taken as a rate (so the two
/// frame rates compare), and the lag at which the two change curves agree best is the offset. A scene with nothing moving has no curve
/// to align: no measurement, and the stored offset is left alone. So is a peak at the edge of the lags searched (the true lag may lie
/// beyond it) and one that does not stand clear of the next best lag (periodic motion, trees or rain, agrees at many lags). Pairs of
/// frames next to a keyframe are not taken at all (<see cref="Change"/>): an I-frame's quality jump is a change in one stream only.
/// </summary>
public static class StreamOffset
{
    /// <summary>
    /// The largest offset looked for, either way: a project decision saw 100-500 ms, and the search reaches well past it so that a larger lag
    /// shows as an edge peak and is refused rather than read as the nearest lag searched.
    /// </summary>
    public static readonly TimeSpan MaxLag = TimeSpan.FromSeconds(3);

    /// <summary>The lags tried are this far apart.</summary>
    public static readonly TimeSpan LagStep = TimeSpan.FromMilliseconds(10);

    /// <summary>The curves are compared at points this far apart.</summary>
    public static readonly TimeSpan GridStep = TimeSpan.FromMilliseconds(20);

    /// <summary>The longest window an offset job reads (each stream once, one after the other).</summary>
    public static readonly TimeSpan MaxWindow = TimeSpan.FromSeconds(30);

    /// <summary>Below this peak correlation the streams did not agree on any lag: no measurement.</summary>
    public const double MinScore = 0.5;

    /// <summary>
    /// The peak must beat the best correlation outside its own lobe by this much. Repetitive motion (StreamOffsetTests' swaying
    /// branches) leaves peaks within a few hundredths of each other; a scene with distinct events clears it by several tenths.
    /// </summary>
    public const double MinProminence = 0.1;

    /// <summary>Fewer changes than this in either stream is too little to align.</summary>
    public const int MinSamples = 10;

    /// <summary>
    /// The mean absolute difference of two grey planes, 0-255. Planes of different sizes (a format change between them) give none.
    /// </summary>
    public static double? Difference(GreyPlane previous, GreyPlane current)
    {
        if (previous.Width != current.Width || previous.Height != current.Height || previous.Width <= 0 || previous.Height <= 0)
        {
            return null;
        }

        int count = previous.Width * previous.Height;
        ReadOnlySpan<byte> a = previous.Pixels.Span[..count];
        ReadOnlySpan<byte> b = current.Pixels.Span[..count];
        long sum = 0;
        for (int i = 0; i < count; i++)
        {
            sum += Math.Abs(a[i] - b[i]);
        }

        return (double)sum / count;
    }

    /// <summary>
    /// One change sample from two frames in order, or none when they are not after one another, do not compare, or either is a
    /// keyframe (its quality jump is the encoder's, not the scene's).
    /// </summary>
    public static ChangeSample? Change(DateTimeOffset previousAt, GreyPlane previous, DateTimeOffset currentAt, GreyPlane current, bool nextToKeyframe = false)
    {
        TimeSpan gap = currentAt - previousAt;
        if (nextToKeyframe || gap <= TimeSpan.Zero || Difference(previous, current) is not { } difference)
        {
            return null;
        }

        return new ChangeSample(previousAt + (gap / 2), difference / gap.TotalSeconds);
    }

    /// <summary>
    /// The lag of <paramref name="main"/> behind <paramref name="sub"/> at which their change agrees best (Pearson correlation over
    /// the sub stream's span), within <see cref="MaxLag"/> either way; none when either is too short, flat, or no lag reaches
    /// <see cref="MinScore"/>. Both lists are in time order.
    /// </summary>
    public static OffsetMeasurement? Measure(IReadOnlyList<ChangeSample> sub, IReadOnlyList<ChangeSample> main)
    {
        OffsetPeak? peak = Peak(sub, main);
        return peak is null || peak.AtEdge || peak.Score < MinScore || peak.Prominence < MinProminence
            ? null
            : new OffsetMeasurement(peak.Lag, peak.Score, peak.Prominence, peak.Resolution, sub.Count, main.Count);
    }

    /// <summary>The best lag of <paramref name="main"/> behind <paramref name="sub"/>, how well and how clearly; none when either is too short or flat.</summary>
    public static OffsetPeak? Peak(IReadOnlyList<ChangeSample> sub, IReadOnlyList<ChangeSample> main)
    {
        ArgumentNullException.ThrowIfNull(sub);
        ArgumentNullException.ThrowIfNull(main);
        if (sub.Count < MinSamples || main.Count < MinSamples)
        {
            return null;
        }

        var grid = new List<DateTimeOffset>();
        for (DateTimeOffset at = sub[0].At; at <= sub[^1].At; at += GridStep)
        {
            grid.Add(at);
        }

        double[] x = grid.Select(at => At(sub, at)!.Value).ToArray();
        int lags = (int)(MaxLag / LagStep);
        double[] scores = new double[(2 * lags) + 1];
        int best = 0;
        for (int i = 0; i < scores.Length; i++)
        {
            scores[i] = Correlation(x, grid, main, LagStep * (i - lags));

            // A tie keeps the lag nearer zero.
            if (scores[i] > scores[best] + 1e-12 || (Math.Abs(scores[i] - scores[best]) <= 1e-12 && Math.Abs(i - lags) < Math.Abs(best - lags)))
            {
                best = i;
            }
        }

        if (double.IsNegativeInfinity(scores[best]))
        {
            return null;
        }

        // The peak's lobe runs downhill both ways; the best lag outside it is the runner-up.
        int left = best, right = best;
        while (left > 0 && scores[left - 1] <= scores[left])
        {
            left--;
        }

        while (right < scores.Length - 1 && scores[right + 1] <= scores[right])
        {
            right++;
        }

        double runnerUp = double.NegativeInfinity;
        for (int i = 0; i < scores.Length; i++)
        {
            if (i < left || i > right)
            {
                runnerUp = Math.Max(runnerUp, scores[i]);
            }
        }

        double prominence = double.IsNegativeInfinity(runnerUp) ? scores[best] : scores[best] - Math.Max(runnerUp, -1);

        // An edge peak may be the slope of one beyond the search.
        bool atEdge = best == 0 || best == scores.Length - 1;
        return new OffsetPeak(LagStep * (best - lags), scores[best], prominence, atEdge, Max(Frame(sub), Frame(main)) / 2);
    }

    /// <summary>A stream's frame interval: the median gap between its change samples.</summary>
    private static TimeSpan Frame(IReadOnlyList<ChangeSample> samples)
    {
        TimeSpan[] gaps = samples.Zip(samples.Skip(1), (a, b) => b.At - a.At).Order().ToArray();
        return gaps[gaps.Length / 2];
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    /// <summary>The correlation of sub's curve with main's shifted back by <paramref name="lag"/>, over the points where main has a value.</summary>
    private static double Correlation(double[] x, List<DateTimeOffset> grid, IReadOnlyList<ChangeSample> main, TimeSpan lag)
    {
        double sx = 0, sy = 0, sxx = 0, syy = 0, sxy = 0;
        int n = 0;
        for (int i = 0; i < grid.Count; i++)
        {
            if (At(main, grid[i] + lag) is not { } y)
            {
                continue;
            }

            n++;
            sx += x[i];
            sy += y;
            sxx += x[i] * x[i];
            syy += y * y;
            sxy += x[i] * y;
        }

        if (n < MinSamples)
        {
            return double.NegativeInfinity;
        }

        double cov = sxy - (sx * sy / n);
        double vx = sxx - (sx * sx / n);
        double vy = syy - (sy * sy / n);
        return vx <= 1e-9 || vy <= 1e-9 ? double.NegativeInfinity : cov / Math.Sqrt(vx * vy);
    }

    /// <summary>The curve's value at a time, linear between samples; none outside them.</summary>
    private static double? At(IReadOnlyList<ChangeSample> samples, DateTimeOffset at)
    {
        if (at < samples[0].At || at > samples[^1].At)
        {
            return null;
        }

        int low = 0, high = samples.Count - 1;
        while (high - low > 1)
        {
            int middle = (low + high) / 2;
            if (samples[middle].At <= at)
            {
                low = middle;
            }
            else
            {
                high = middle;
            }
        }

        ChangeSample a = samples[low], b = samples[high];
        if (b.At <= a.At)
        {
            return a.Rate;
        }

        double t = (at - a.At) / (b.At - a.At);
        return a.Rate + ((b.Rate - a.Rate) * Math.Clamp(t, 0, 1));
    }
}
