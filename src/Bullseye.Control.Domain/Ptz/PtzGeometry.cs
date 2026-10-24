namespace Bullseye.Control.Domain.Ptz;

/// <summary>A range of values a camera space accepts.</summary>
public readonly record struct PtzSpan(double Min, double Max)
{
    public double Width => Max - Min;

    public double Clamp(double value) => Math.Min(Max, Math.Max(Min, value));
}

/// <summary>Where a camera points, in its own units. A member the camera does not report is null.</summary>
public readonly record struct PtzPoint(double? Pan, double? Tilt, double? Zoom);

/// <summary>The relative-move spaces a camera's node lists.</summary>
public sealed record PtzRelativeSpaces
{
    public PtzSpan? FovPan { get; init; }

    public PtzSpan? FovTilt { get; init; }

    public PtzSpan? FovZoom { get; init; }

    public PtzSpan? Pan { get; init; }

    public PtzSpan? Tilt { get; init; }

    public PtzSpan? Zoom { get; init; }
}

/// <summary>
/// What a click means to the camera.
/// <paramref name="Fov"/> is true when the numbers are in the camera's field-of-view space (percent of the picture).
/// <paramref name="Method"/> is <c>fov</c> or <c>proportional</c>.
/// <paramref name="ZoomAssumed"/> is true when the proportional move had no zoom level to scale by and took the camera as zoomed out.
/// </summary>
public sealed record PtzCenterPlan(bool Fov, double Pan, double Tilt, double? Zoom, string Method, bool ZoomAssumed, bool ZoomIgnored);

/// <summary>
/// Click-to-center and position checks. A click is a point of the picture, x and y in 0..1 from the top left. The point is to
/// become the middle of the picture, so the camera moves by the point's offset from the middle.
/// <list type="bullet">
/// <item><b>Field-of-view space</b>, when the camera has one: the move is the offset as a share of the picture, in percent.
/// A click at the right edge is 50 percent of the picture to the right (pan +50); a click at the top edge is tilt +50. Pan right and tilt
/// up are positive, as in ONVIF.</item>
/// <item><b>Proportional move</b>, otherwise: in the camera's generic translation space. The picture at its widest is taken to
/// span a fixed share of the camera's whole pan and tilt range (<see cref="WidePanShare"/>, <see cref="WideTiltShare"/>), and a
/// zoomed-in picture spans less by <see cref="ZoomGain"/>; the offset is scaled by that. The shares are a calibration that
/// fits most cameras roughly, not an exact figure, which is why a click-to-center is verified by the user's eye, not by this box.</item>
/// </list>
/// </summary>
public static class PtzGeometry
{
    /// <summary>The share of the pan range the widest picture covers.</summary>
    public const double WidePanShare = 0.25;

    /// <summary>The share of the tilt range the widest picture covers.</summary>
    public const double WideTiltShare = 0.15;

    /// <summary>How much narrower the picture is fully zoomed in, less one: at 7, an eighth.</summary>
    public const double ZoomGain = 7;

    /// <summary>
    /// The relative move for a click. Null when the camera has no relative move for pan and tilt, or the click is not a point of
    /// the picture. <paramref name="zoomStep"/> is -1..1 (out to in) as a share of the zoom space's largest value; it is dropped
    /// (<see cref="PtzCenterPlan.ZoomIgnored"/>) when the camera has no relative zoom. <paramref name="zoomLevel"/> is the zoom as
    /// a share of its range, 0..1, when the camera reports it.
    /// </summary>
    public static PtzCenterPlan? Center(double x, double y, double? zoomStep, PtzRelativeSpaces spaces, double? zoomLevel)
    {
        ArgumentNullException.ThrowIfNull(spaces);
        if (!double.IsFinite(x) || !double.IsFinite(y) || x < 0 || x > 1 || y < 0 || y > 1)
        {
            return null;
        }

        double right = x - 0.5;
        double up = 0.5 - y;
        bool fov = spaces.FovPan is not null && spaces.FovTilt is not null;
        double pan;
        double tilt;
        bool assumed = false;
        if (fov)
        {
            pan = spaces.FovPan!.Value.Clamp(right * 100);
            tilt = spaces.FovTilt!.Value.Clamp(up * 100);
        }
        else if (spaces.Pan is { } panSpace && spaces.Tilt is { } tiltSpace)
        {
            assumed = zoomLevel is null;
            double level = Math.Clamp(zoomLevel ?? 0, 0, 1);
            double narrowing = 1 + (ZoomGain * level);
            pan = panSpace.Clamp(right * WidePanShare * panSpace.Width / narrowing);
            tilt = tiltSpace.Clamp(up * WideTiltShare * tiltSpace.Width / narrowing);
        }
        else
        {
            return null;
        }

        double? zoom = null;
        bool ignored = false;
        if (zoomStep is { } step && double.IsFinite(step) && step != 0)
        {
            PtzSpan? zoomSpace = fov && spaces.FovZoom is not null ? spaces.FovZoom : spaces.Zoom;
            if (zoomSpace is { } space)
            {
                zoom = space.Clamp(Math.Clamp(step, -1, 1) * space.Max);
            }
            else
            {
                ignored = true;
            }
        }

        return new PtzCenterPlan(fov, pan, tilt, zoom, fov ? "fov" : "proportional", assumed, ignored);
    }

    /// <summary>
    /// The relative move of a nudge (a tap of a pad button): a click a <see cref="PtzNudge.Step"/> of the picture away from its middle in the direction of
    /// <paramref name="pan"/> (right is positive) and <paramref name="tilt"/> (up is positive), and a zoom step of the same size. Null when the camera
    /// has no relative move for pan and tilt.
    /// </summary>
    public static PtzCenterPlan? Nudge(double pan, double tilt, double zoom, PtzRelativeSpaces spaces, double? zoomLevel) =>
        Center(0.5 + (PtzNudge.Step * Math.Clamp(pan, -1, 1)), 0.5 - (PtzNudge.Step * Math.Clamp(tilt, -1, 1)), zoom == 0 ? null : Math.Clamp(zoom, -1, 1) * PtzNudge.Step, spaces, zoomLevel);

    /// <summary>
    /// True when two positions agree, member by member, within <paramref name="panTiltTolerance"/> and <paramref name="zoomTolerance"/>.
    /// A member only one of them reports is not compared; positions with no member in common are not the same.
    /// </summary>
    public static bool Within(PtzPoint a, PtzPoint b, double panTiltTolerance, double zoomTolerance)
    {
        bool compared = false;
        if (a.Pan is { } ap && b.Pan is { } bp)
        {
            compared = true;
            if (Math.Abs(ap - bp) > panTiltTolerance)
            {
                return false;
            }
        }

        if (a.Tilt is { } at && b.Tilt is { } bt)
        {
            compared = true;
            if (Math.Abs(at - bt) > panTiltTolerance)
            {
                return false;
            }
        }

        if (a.Zoom is { } az && b.Zoom is { } bz)
        {
            compared = true;
            if (Math.Abs(az - bz) > zoomTolerance)
            {
                return false;
            }
        }

        return compared;
    }

    /// <summary>How far apart two positions are, the largest difference of a member both report; null when they share none.</summary>
    public static double? Distance(PtzPoint a, PtzPoint b)
    {
        double? largest = null;
        void Take(double? first, double? second)
        {
            if (first is { } one && second is { } two)
            {
                largest = Math.Max(largest ?? 0, Math.Abs(one - two));
            }
        }

        Take(a.Pan, b.Pan);
        Take(a.Tilt, b.Tilt);
        Take(a.Zoom, b.Zoom);
        return largest;
    }
}
