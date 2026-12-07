namespace Bullseye.Control.Domain.Ptz;

/// <summary>One point of a camera's zoom curve: at <paramref name="Level"/> (0..1 of its absolute zoom range) the picture is <paramref name="Times"/> narrower than at its widest.</summary>
public readonly record struct NarrowingPoint(double Level, double Times);

/// <summary>
/// How many times narrower the picture is at a zoom level than at its widest: the camera's own curve where its response measurement found one
/// (<see cref="Autotrack.PtzResponse.ZoomNarrowing"/>), else <see cref="Guess"/>, the rough 1 + <see cref="PtzGeometry.ZoomGain"/> × level that fits no camera
/// well (a 3× optical camera narrows far less, a 30× one far more). Between the points it is linear. Above the last point (a curve measured part of the way)
/// it goes on from that point at the guess's slope, so it never goes flat before the end of the range: a flat tail would read a zoom in as no narrower, and
/// autotrack would zoom out to make a target bigger. The points kept are monotone (each at least the one before), by leaving points out, never by changing
/// them, so that a narrowing has one level (<see cref="LevelFor"/>).
/// </summary>
public sealed class NarrowingCurve
{
    /// <summary>The points measured and kept.</summary>
    private readonly NarrowingPoint[] _points;

    /// <summary>The points the curve is drawn through: those kept, and where they stop short of the end of the range, the guess's slope on to it.</summary>
    private readonly NarrowingPoint[] _line;

    private NarrowingCurve(NarrowingPoint[] points, bool measured)
    {
        _points = points;
        NarrowingPoint last = points[^1];
        _line = last.Level < 1 ? [.. points, new NarrowingPoint(1, last.Times + (PtzGeometry.ZoomGain * (1 - last.Level)))] : points;
        Measured = measured;
    }

    /// <summary>The guess for a camera whose curve was not measured: 1 at the widest, 1 + <see cref="PtzGeometry.ZoomGain"/> fully zoomed, linear between.</summary>
    public static NarrowingCurve Guess { get; } = new([new NarrowingPoint(0, 1), new NarrowingPoint(1, 1 + PtzGeometry.ZoomGain)], measured: false);

    /// <summary>True for a camera's measured curve, false for <see cref="Guess"/>.</summary>
    public bool Measured { get; }

    /// <summary>The points measured and kept, by level.</summary>
    public IReadOnlyList<NarrowingPoint> Points => _points;

    /// <summary>The narrowing fully zoomed in (past the last point measured, on at the guess's slope).</summary>
    public double Most => _line[^1].Times;

    /// <summary>The narrowing at the last point measured: what the camera was seen to do, without the slope beyond it.</summary>
    public double MostMeasured => _points[^1].Times;

    /// <summary>
    /// A measured curve from its points, or null when they do not make one: fewer than two usable points (a finite level in 0..1 and a narrowing of at least
    /// 1), or all at one level. The lowest level is the widest the curve starts from and is always kept; of the others, those that keep the curve monotone
    /// are kept, as many as can be (a point below the one before it is a bad reading, but so is a point far above the ones after it, as a passing car makes):
    /// where two choices keep as many, the earlier readings are kept and the one that falls below them is left out.
    /// </summary>
    public static NarrowingCurve? Of(IReadOnlyList<NarrowingPoint>? points)
    {
        if (points is null)
        {
            return null;
        }

        NarrowingPoint[] usable = [.. points
            .Where(point => double.IsFinite(point.Level) && double.IsFinite(point.Times) && point.Level >= 0 && point.Level <= 1 && point.Times >= 1)
            .OrderBy(point => point.Level)
            .DistinctBy(point => point.Level)];
        if (usable.Length < 2)
        {
            return null;
        }

        NarrowingPoint[] kept = Monotone(usable);
        return kept.Length < 2 ? null : new NarrowingCurve(kept, measured: true);
    }

    /// <summary>The longest run of the points, from the first, whose narrowings never fall; of runs as long, the one with the earlier points.</summary>
    private static NarrowingPoint[] Monotone(NarrowingPoint[] points)
    {
        int count = points.Length;
        int[] length = new int[count];
        int[] before = new int[count];
        length[0] = 1;
        before[0] = -1;
        for (int i = 1; i < count; i++)
        {
            length[i] = 0;
            before[i] = -1;
            for (int j = 0; j < i; j++)
            {
                if (length[j] == 0 || points[j].Times > points[i].Times)
                {
                    continue;
                }

                if (length[j] + 1 > length[i])
                {
                    length[i] = length[j] + 1;
                    before[i] = j;
                }
            }
        }

        int end = 0;
        for (int i = 1; i < count; i++)
        {
            if (length[i] > length[end])
            {
                end = i;
            }
        }

        var run = new List<NarrowingPoint>();
        for (int at = end; at >= 0; at = before[at])
        {
            run.Add(points[at]);
        }

        run.Reverse();
        return [.. run];
    }

    /// <summary>The camera's measured curve where its response has one, else <see cref="Guess"/>.</summary>
    public static NarrowingCurve For(Autotrack.PtzResponse? response) => Of(response?.ZoomNarrowing) ?? Guess;

    /// <summary>The narrowing at <paramref name="level"/> (0..1 of the zoom range; null, as not zoomed, is the widest).</summary>
    public double At(double? level)
    {
        double at = Math.Clamp(level is { } value && double.IsFinite(value) ? value : 0, 0, 1);
        if (at <= _line[0].Level)
        {
            return _line[0].Times;
        }

        for (int i = 1; i < _line.Length; i++)
        {
            NarrowingPoint low = _line[i - 1];
            NarrowingPoint high = _line[i];
            if (at <= high.Level)
            {
                return high.Level > low.Level ? low.Times + ((at - low.Level) / (high.Level - low.Level) * (high.Times - low.Times)) : high.Times;
            }
        }

        return _line[^1].Times;
    }

    /// <summary>
    /// The lowest zoom level at which the picture is <paramref name="times"/> narrower: the inverse of <see cref="At"/>. A narrowing at or below the first point's
    /// is its level; one at or above <see cref="Most"/> is the end of the range.
    /// </summary>
    public double LevelFor(double times)
    {
        if (!double.IsFinite(times) || times <= _line[0].Times)
        {
            return _line[0].Level;
        }

        for (int i = 1; i < _line.Length; i++)
        {
            NarrowingPoint low = _line[i - 1];
            NarrowingPoint high = _line[i];
            if (times <= high.Times && high.Times > low.Times)
            {
                return low.Level + ((times - low.Times) / (high.Times - low.Times) * (high.Level - low.Level));
            }
        }

        return _line[^1].Level;
    }
}
