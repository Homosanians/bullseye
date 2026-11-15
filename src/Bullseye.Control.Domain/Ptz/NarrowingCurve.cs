namespace Bullseye.Control.Domain.Ptz;

/// <summary>One point of a camera's zoom curve: at <paramref name="Level"/> (0..1 of its absolute zoom range) the picture is <paramref name="Times"/> narrower than at its widest.</summary>
public readonly record struct NarrowingPoint(double Level, double Times);

/// <summary>
/// How many times narrower the picture is at a zoom level than at its widest: the camera's own curve where its response measurement found one
/// (<see cref="Autotrack.PtzResponse.ZoomNarrowing"/>), else <see cref="Guess"/>, the rough 1 + <see cref="PtzGeometry.ZoomGain"/> × level that fits no camera
/// well (a 3× optical camera narrows far less, a 30× one far more). Between the points it is linear; outside them the end value holds. The points are made
/// monotone (each at least the one before) so that a narrowing has one level (<see cref="LevelFor"/>).
/// </summary>
public sealed class NarrowingCurve
{
    private readonly NarrowingPoint[] _points;

    private NarrowingCurve(NarrowingPoint[] points, bool measured)
    {
        _points = points;
        Measured = measured;
    }

    /// <summary>The guess for a camera whose curve was not measured: 1 at the widest, 1 + <see cref="PtzGeometry.ZoomGain"/> fully zoomed, linear between.</summary>
    public static NarrowingCurve Guess { get; } = new([new NarrowingPoint(0, 1), new NarrowingPoint(1, 1 + PtzGeometry.ZoomGain)], measured: false);

    /// <summary>True for a camera's measured curve, false for <see cref="Guess"/>.</summary>
    public bool Measured { get; }

    /// <summary>The points, by level.</summary>
    public IReadOnlyList<NarrowingPoint> Points => _points;

    /// <summary>The narrowing fully zoomed in (the last point's, held to the end of the range).</summary>
    public double Most => _points[^1].Times;

    /// <summary>
    /// A measured curve from its points, or null when they do not make one: fewer than two usable points (a finite level in 0..1 and a narrowing of at least
    /// 1), or all at one level.
    /// </summary>
    public static NarrowingCurve? Of(IReadOnlyList<NarrowingPoint>? points)
    {
        if (points is null)
        {
            return null;
        }

        NarrowingPoint[] usable = [.. points
            .Where(point => double.IsFinite(point.Level) && double.IsFinite(point.Times) && point.Level >= 0 && point.Level <= 1 && point.Times >= 1)
            .OrderBy(point => point.Level)];
        if (usable.Length < 2 || usable[^1].Level <= usable[0].Level)
        {
            return null;
        }

        // A point measured below the one before is the measurement's noise: the picture never widens as the camera zooms in.
        for (int i = 1; i < usable.Length; i++)
        {
            usable[i] = usable[i] with { Times = Math.Max(usable[i].Times, usable[i - 1].Times) };
        }

        return new NarrowingCurve(usable, measured: true);
    }

    /// <summary>The camera's measured curve where its response has one, else <see cref="Guess"/>.</summary>
    public static NarrowingCurve For(Autotrack.PtzResponse? response) => Of(response?.ZoomNarrowing) ?? Guess;

    /// <summary>The narrowing at <paramref name="level"/> (0..1 of the zoom range; null, as not zoomed, is the widest).</summary>
    public double At(double? level)
    {
        double at = Math.Clamp(level is { } value && double.IsFinite(value) ? value : 0, 0, 1);
        if (at <= _points[0].Level)
        {
            return _points[0].Times;
        }

        for (int i = 1; i < _points.Length; i++)
        {
            NarrowingPoint low = _points[i - 1];
            NarrowingPoint high = _points[i];
            if (at <= high.Level)
            {
                return high.Level > low.Level ? low.Times + ((at - low.Level) / (high.Level - low.Level) * (high.Times - low.Times)) : high.Times;
            }
        }

        return _points[^1].Times;
    }

    /// <summary>
    /// The lowest zoom level at which the picture is <paramref name="times"/> narrower: the inverse of <see cref="At"/>. A narrowing at or below the first point's
    /// is its level; one at or above <see cref="Most"/> is the level where the curve reaches it.
    /// </summary>
    public double LevelFor(double times)
    {
        if (!double.IsFinite(times) || times <= _points[0].Times)
        {
            return _points[0].Level;
        }

        for (int i = 1; i < _points.Length; i++)
        {
            NarrowingPoint low = _points[i - 1];
            NarrowingPoint high = _points[i];
            if (times <= high.Times && high.Times > low.Times)
            {
                return low.Level + ((times - low.Times) / (high.Times - low.Times) * (high.Level - low.Level));
            }
        }

        // Past the last point's narrowing: the first level that reaches it.
        int first = Array.FindIndex(_points, point => point.Times >= _points[^1].Times);
        return _points[first].Level;
    }
}
