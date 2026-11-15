using Bullseye.Control.Domain.Analysis;

namespace Bullseye.Control.Domain.Autotrack;

/// <summary>
/// Where the camera aims, as the point of the picture (0..1 from the top left) to bring to its middle, and on which axes the target is out, so the camera
/// moves on them. An axis that is not out is left alone, whatever its point says.
/// </summary>
public readonly record struct AimPoint(double X, double Y, bool PanOut, bool TiltOut)
{
    /// <summary>Framing by the edges: the predicted box (left, top, right, bottom) the point was worked out from, so a zoom keeps it in the safe area.</summary>
    public (double Left, double Top, double Right, double Bottom)? Box { get; init; }

    /// <summary>Neither axis is out: the camera may keep pace with a walker or zoom, but does not turn toward the target.</summary>
    public bool Inside => !PanOut && !TiltOut;
}

/// <summary>
/// Framing by the box's edges (<c>autotrack.aim</c> <c>edges</c>). The picture has a safe area, a margin in from each of its edges
/// (<see cref="AutotrackFigures.EdgeMarginShare"/> of the dead zone). The camera moves only when an edge of the predicted box leaves it, and just enough to
/// bring that edge back to the safe area's inner band (<see cref="AutotrackFigures.EdgeReleaseShare"/> of the dead zone further in), so a box standing on the
/// safe area's edge does not make the camera hunt; a continuous move goes on until the edge it turns toward is inside the inner band, while the far edge keeps
/// the safe area's margin (an overshoot does not turn it back).
/// <list type="bullet">
/// <item>An edge touching the edge of the picture (<see cref="AutotrackFigures.EdgeTouch"/>) is not the object's own: a near car is cut off there, and its
/// visible middle slides as the camera turns. It is taken as unknown and the camera moves toward it, by the dead zone at most and never so far that the box's
/// other, known edge leaves the inner band. It starts only with at least <see cref="AutotrackFigures.EdgeReleaseShare"/> of the dead zone to go, and a
/// continuous move goes on until none is left, so a parked cut-off box does not start again on the detector's jitter.</item>
/// <item>A box that cannot fit (wider or taller than the inner band, cut off at both ends, or cut off at one end with its other end already at the margin):
/// a person's top (the head) is kept inside the inner band, anything else's middle within the dead zone of the middle.</item>
/// </list>
/// Pure.
/// </summary>
public static class EdgeFraming
{
    /// <summary>
    /// The point to aim at for the <paramref name="predicted"/> box (left, top, right, bottom, shares of the picture) of a <paramref name="target"/> whose last
    /// sighting's box tells which of its edges are cut off. <paramref name="chasePan"/> and <paramref name="chaseTilt"/>: the way the camera is shifting the view
    /// on that axis now (1 toward the right or the bottom of the picture, -1 toward the left or the top, 0 still): it goes on until the edge on that side is
    /// inside the inner band, and the edge on the other side keeps the safe area's margin.
    /// </summary>
    public static AimPoint Aim(
        TargetSighting target, (double Left, double Top, double Right, double Bottom) predicted, double deadZone, int chasePan = 0, int chaseTilt = 0)
    {
        ArgumentNullException.ThrowIfNull(target);
        PictureBox seen = target.Box;
        double centreX = (predicted.Left + predicted.Right) / 2;
        double centreY = (predicted.Top + predicted.Bottom) / 2;
        (double shiftX, bool panOut) = Axis(
            predicted.Left, predicted.Right, seen.Left <= AutotrackFigures.EdgeTouch, seen.Left + seen.Width >= 1 - AutotrackFigures.EdgeTouch,
            deadZone, chasePan, Middle(centreX, deadZone));
        (double, bool) fallbackY = target.Label == DetectorLabels.Person ? Head(predicted.Top, deadZone, chaseTilt) : Middle(centreY, deadZone);
        (double shiftY, bool tiltOut) = Axis(
            predicted.Top, predicted.Bottom, seen.Top <= AutotrackFigures.EdgeTouch, seen.Top + seen.Height >= 1 - AutotrackFigures.EdgeTouch,
            deadZone, chaseTilt, fallbackY);
        return new AimPoint(0.5 + shiftX, 0.5 + shiftY, panOut, tiltOut) { Box = predicted };
    }

    /// <summary>
    /// The most the picture may grow about its middle with the <paramref name="box"/> (left, top, right, bottom) still inside the safe area; infinity for a box
    /// on the middle.
    /// </summary>
    public static double MostZoom((double Left, double Top, double Right, double Bottom) box, double deadZone)
    {
        double reach = 0.5 - Margin(deadZone);
        double most = double.PositiveInfinity;
        foreach (double edge in new[] { box.Left, box.Top, box.Right, box.Bottom })
        {
            double off = Math.Abs(edge - 0.5);
            if (off > 1e-9)
            {
                most = Math.Min(most, Math.Max(0, reach / off));
            }
        }

        return most;
    }

    /// <summary>The safe area's margin in from each edge of the picture.</summary>
    public static double Margin(double deadZone) => deadZone * AutotrackFigures.EdgeMarginShare;

    /// <summary>The inner band's margin: where a move brings an edge back to.</summary>
    public static double Inner(double deadZone) => Margin(deadZone) + (deadZone * AutotrackFigures.EdgeReleaseShare);

    /// <summary>
    /// One axis: how far to shift the view (positive toward <paramref name="high"/>, the right or the bottom) and whether it is out. <paramref name="lowCut"/>
    /// and <paramref name="highCut"/>: that end touched the edge of the picture in the sighting. <paramref name="chase"/>: the way the view is shifting now.
    /// </summary>
    private static (double Shift, bool Out) Axis(double low, double high, bool lowCut, bool highCut, double deadZone, int chase, (double, bool) fallback)
    {
        double inner = Inner(deadZone);
        double margin = Margin(deadZone);
        double lowEdge = chase < 0 ? inner : margin;
        double highEdge = chase > 0 ? inner : margin;
        double least = deadZone * AutotrackFigures.EdgeReleaseShare;
        if (lowCut && highCut)
        {
            return fallback;
        }

        if (lowCut || highCut)
        {
            // Toward the end cut off, as far as the known end allows; with no room left the box cannot fit. A move starts with enough room to be worth it
            // and, once under way toward the cut, goes on until no room is left.
            double room = lowCut ? 1 - inner - high : low - inner;
            bool towardCut = lowCut ? chase < 0 : chase > 0;
            if (towardCut ? room <= 0 : room < least)
            {
                return fallback;
            }

            double shift = Math.Min(deadZone, room);
            return (lowCut ? -shift : shift, true);
        }

        if (high - low > 1 - (2 * inner))
        {
            return fallback;
        }

        if (low < lowEdge)
        {
            return (low - inner, true);
        }

        if (high > 1 - highEdge)
        {
            return (high - (1 - inner), true);
        }

        return (0, false);
    }

    /// <summary>A box that cannot fit, not a person's height: its middle, within the dead zone of the middle of the picture.</summary>
    private static (double, bool) Middle(double centre, double deadZone) => (centre - 0.5, Math.Abs(centre - 0.5) > deadZone);

    /// <summary>
    /// A person too tall to fit: the top (the head) kept in the inner band. Out when it nears the top of the picture, or is more than the dead zone below the
    /// inner band (the camera turns down toward the feet only while the head stays in).
    /// </summary>
    private static (double, bool) Head(double top, double deadZone, int chase)
    {
        double inner = Inner(deadZone);
        double shift = top - inner;
        return (shift, top < (chase < 0 ? inner : Margin(deadZone)) || shift > deadZone);
    }
}
