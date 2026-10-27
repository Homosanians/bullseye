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

/// <summary>A click-to-move pulse: a continuous move at <paramref name="Pan"/> and <paramref name="Tilt"/> (-1..1) for <paramref name="Length"/>, then a stop.</summary>
public readonly record struct PtzPulse(double Pan, double Tilt, TimeSpan Length);

/// <summary>How one move by an amount (a click to move, a tap) is sent.</summary>
public enum PtzStepKind
{
    /// <summary>A relative move in the field-of-view space.</summary>
    Fov,

    /// <summary>A relative move in the generic translation space, by the calibrated share of the range.</summary>
    Relative,

    /// <summary>A short continuous move in the generic velocity space.</summary>
    Pulse,

    /// <summary>An absolute move to a worked-out position.</summary>
    Absolute,

    /// <summary>The camera has nothing for the mode asked.</summary>
    Unsupported,
}

/// <summary>What a camera's node offers for moves by an amount, read from its spaces: the move modes it supports.</summary>
public readonly record struct PtzStepSpaces(bool Fov, bool Relative, bool Continuous, bool Absolute)
{
    /// <summary>The modes the camera supports, by their setting names (<c>generic</c>, <c>fov</c>, <c>absolute</c>): what the settings offer.</summary>
    public IReadOnlyList<string> Modes => [.. new[] { Continuous ? "generic" : null, Fov ? "fov" : null, Absolute ? "absolute" : null }.OfType<string>()];
}

/// <summary>
/// The move modes (PTZ round 2, as another recorder has them): generic (a velocity move), FOV-relative and absolute, and auto, the best the camera has. Autotracking
/// will send its corrections through the same choice.
/// </summary>
public static class PtzStepChoice
{
    /// <summary>
    /// How to send a move by an amount in <paramref name="mode"/>. Auto takes the field-of-view space, else the generic relative move, else a pulse, else an
    /// absolute move. A mode the camera does not have is <see cref="PtzStepKind.Unsupported"/>, never quietly another.
    /// </summary>
    public static PtzStepKind Choose(Settings.PtzMoveMode mode, PtzStepSpaces spaces) => mode switch
    {
        Settings.PtzMoveMode.Generic => spaces.Continuous ? PtzStepKind.Pulse : PtzStepKind.Unsupported,
        Settings.PtzMoveMode.Fov => spaces.Fov ? PtzStepKind.Fov : PtzStepKind.Unsupported,
        Settings.PtzMoveMode.Absolute => spaces.Absolute ? PtzStepKind.Absolute : PtzStepKind.Unsupported,
        _ => spaces.Fov ? PtzStepKind.Fov
            : spaces.Relative ? PtzStepKind.Relative
            : spaces.Continuous ? PtzStepKind.Pulse
            : spaces.Absolute ? PtzStepKind.Absolute
            : PtzStepKind.Unsupported,
    };
}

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
            // The space's range is the whole picture each way (±100 on most cameras, ±1 on some): the offset is a share of it, whatever its size.
            pan = spaces.FovPan!.Value.Clamp(right * FovScale(spaces.FovPan.Value));
            tilt = spaces.FovTilt!.Value.Clamp(up * FovScale(spaces.FovTilt!.Value));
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

    /// <summary>What a whole picture is in a field-of-view space: the larger end of its range (100 for ±100).</summary>
    private static double FovScale(PtzSpan span)
    {
        double size = Math.Max(Math.Abs(span.Min), Math.Abs(span.Max));
        return size > 0 ? size : 100;
    }

    /// <summary>The speed of a click-to-move pulse at the edge of the picture (a share of the camera's speed).</summary>
    public const double PulseSpeed = 0.5;

    /// <summary>The longest a click-to-move pulse lasts, for a click at a corner of the picture.</summary>
    public const int PulseLongestMilliseconds = 1200;

    /// <summary>
    /// Click to move on a camera without a relative move, or in the generic mode: a short continuous move towards the point, in the generic velocity space. The
    /// velocity points at the click (pan right and tilt up positive), at <see cref="PulseSpeed"/>; it lasts from <see cref="PtzNudge.TimedMilliseconds"/> for a
    /// click near the middle to <see cref="PulseLongestMilliseconds"/> at a corner. Null for a click on the middle itself or not on the picture.
    /// </summary>
    public static PtzPulse? Pulse(double x, double y)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || x < 0 || x > 1 || y < 0 || y > 1)
        {
            return null;
        }

        double right = x - 0.5;
        double up = 0.5 - y;
        double distance = Math.Min(1, Math.Sqrt((right * right) + (up * up)) / Math.Sqrt(0.5));
        if (distance < 0.02)
        {
            return null;
        }

        double length = Math.Sqrt((right * right) + (up * up));
        int milliseconds = (int)Math.Round(PtzNudge.TimedMilliseconds + ((PulseLongestMilliseconds - PtzNudge.TimedMilliseconds) * distance));
        return new PtzPulse(right / length * PulseSpeed, up / length * PulseSpeed, TimeSpan.FromMilliseconds(milliseconds));
    }

    /// <summary>
    /// Click to move in the absolute mode: the position that puts the point in the middle, from where the camera points now (<paramref name="now"/>) and its
    /// absolute ranges, by the same calibration as the proportional move. Null when the camera does not report pan and tilt.
    /// </summary>
    public static PtzPoint? Absolute(double x, double y, PtzPoint now, PtzSpan pan, PtzSpan tilt, double? zoomLevel)
    {
        if (now.Pan is not { } atPan || now.Tilt is not { } atTilt || !double.IsFinite(x) || !double.IsFinite(y) || x < 0 || x > 1 || y < 0 || y > 1)
        {
            return null;
        }

        double narrowing = 1 + (ZoomGain * Math.Clamp(zoomLevel ?? 0, 0, 1));
        double toPan = atPan + ((x - 0.5) * WidePanShare * pan.Width / narrowing);
        double toTilt = atTilt + ((0.5 - y) * WideTiltShare * tilt.Width / narrowing);
        return new PtzPoint(pan.Clamp(toPan), tilt.Clamp(toTilt), now.Zoom);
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
