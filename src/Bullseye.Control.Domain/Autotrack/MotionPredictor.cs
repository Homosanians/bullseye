using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Domain.Autotrack;

/// <summary>A box in the picture: its left and top, width and height, each a share of the picture (0..1 from the top left).</summary>
public readonly record struct PictureBox(double Left, double Top, double Width, double Height)
{
    public double CenterX => Left + (Width / 2);

    public double CenterY => Top + (Height / 2);
}

/// <summary>
/// One sighting of a tracked object at a detector step, shaped as the AI host's <c>TargetBox</c> (1k D2): its track, label, box, and velocity in shares of the
/// picture a second (x right, y down), already compensated for the camera's own motion, at <paramref name="At"/> on the unified timeline.
/// </summary>
public sealed record TargetSighting(long TrackId, string Label, PictureBox Box, double Vx, double Vy, DateTimeOffset At)
{
    /// <summary>The tracker matched the box to a detection in this frame; false when it only predicted it.</summary>
    public bool Matched { get; init; } = true;

    /// <summary>The tracker has given the track up.</summary>
    public bool Lost { get; init; }

    /// <summary>The track is confirmed (seen in enough frames to be trusted); only a confirmed track is taken as a new target.</summary>
    public bool Confirmed { get; init; } = true;

    /// <summary>The track has not passed D23's moved test yet (the AI host's pick says so): it stood where it was confirmed, a parked car or a seated person.</summary>
    public bool Unmoved { get; init; }

    /// <summary>When the track began (a frame's time), when the AI host's pick says; null when unknown.</summary>
    public DateTimeOffset? Start { get; init; }
}

/// <summary>
/// The camera's own commanded motion over a stretch of time, as the picture sees it: how fast the view turns, in shares of the picture a second, pan right and
/// tilt up positive. A view turning right moves what stands still to the left. <paramref name="Scale"/> is the zoom (1k Task 12): the rate of the logarithm of
/// the picture's size, so over t seconds everything grows by exp(Scale × t) about the middle of the picture; 0 is no zoom, negative a zoom out.
/// </summary>
public readonly record struct ImageMotion(DateTimeOffset From, DateTimeOffset To, double Pan, double Tilt, double Scale = 0);

/// <summary>Where a target will be: its aim point carried forward by its own velocity, less the camera's own motion (1k D7).</summary>
public static class MotionPredictor
{
    /// <summary>
    /// The point of the box the camera aims at (<c>autotrack.aim</c>). Head and body, the default: the middle for a vehicle or anything else, and
    /// <see cref="AutotrackFigures.PersonAim"/> of the box down from its top for a person, so the picture holds the head and body, not the feet. Centre: the
    /// middle of the box for every label. Edges frames the whole box instead (<see cref="EdgeFraming"/>); its point, used to tell a moving target from a
    /// standing one, is head and body's.
    /// </summary>
    public static (double X, double Y) Aim(TargetSighting target, AutotrackAim aim = AutotrackAim.HeadBody)
    {
        ArgumentNullException.ThrowIfNull(target);
        PictureBox box = target.Box;
        double y = target.Label == DetectorLabels.Person && aim != AutotrackAim.Centre ? box.Top + (box.Height * AutotrackFigures.PersonAim) : box.CenterY;
        return (box.CenterX, y);
    }

    /// <summary>
    /// Where the aim point will be in the picture at <paramref name="at"/>: carried by the target's velocity from its sighting, and moved against each stretch
    /// of the camera's own motion (<paramref name="own"/>) that falls between the sighting and <paramref name="at"/>.
    /// </summary>
    /// <remarks>
    /// <paramref name="maxLead"/>, when given, caps how long the target's own velocity carries it; the camera's motion is taken away in full.
    /// <paramref name="within"/>, when given, keeps the point the velocity carries inside that box, before the camera's motion is taken away: the controller
    /// passes the box as sighted, widened only where it was seen to move, so the aim is never led off the target by a velocity alone (2026-11-22, Dune:
    /// a velocity read from a box shrinking led the aim 0.375 above its middle). A lost target's path is not held so.
    /// </remarks>
    public static (double X, double Y) Predict(
        TargetSighting target, DateTimeOffset at, IReadOnlyList<ImageMotion>? own = null, TimeSpan? maxLead = null, AutotrackAim aim = AutotrackAim.HeadBody,
        PictureBox? within = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        (double x, double y) = Aim(target, aim);
        double seconds = Lead(target, at, maxLead);
        double ledX = x + (target.Vx * seconds);
        double ledY = y + (target.Vy * seconds);
        if (within is { } box)
        {
            ledX = Math.Clamp(ledX, box.Left, box.Left + box.Width);
            ledY = Math.Clamp(ledY, box.Top, box.Top + box.Height);
        }

        return Carry(ledX, ledY, target.At, at, own);
    }

    /// <summary>
    /// Where the whole box will be at <paramref name="at"/>, as <see cref="Predict"/> carries its aim point: each corner carried by the target's velocity and
    /// moved against the camera's own motion (a zoom grows the box about the middle of the picture, so the corners are carried, not the middle and the size).
    /// </summary>
    /// <remarks><paramref name="within"/>, when given, keeps the box's middle as the velocity carries it inside that box, as <see cref="Predict"/> does its point.</remarks>
    public static (double Left, double Top, double Right, double Bottom) PredictBox(
        TargetSighting target, DateTimeOffset at, IReadOnlyList<ImageMotion>? own = null, PictureBox? within = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        PictureBox box = target.Box;
        double seconds = Lead(target, at, null);
        double dx = target.Vx * seconds;
        double dy = target.Vy * seconds;
        if (within is { } reach)
        {
            dx = Math.Clamp(box.CenterX + dx, reach.Left, reach.Left + reach.Width) - box.CenterX;
            dy = Math.Clamp(box.CenterY + dy, reach.Top, reach.Top + reach.Height) - box.CenterY;
        }

        (double left, double top) = Carry(box.Left + dx, box.Top + dy, target.At, at, own);
        (double right, double bottom) = Carry(box.Left + box.Width + dx, box.Top + box.Height + dy, target.At, at, own);
        return (left, top, right, bottom);
    }

    private static double Lead(TargetSighting target, DateTimeOffset at, TimeSpan? maxLead)
    {
        double seconds = (at - target.At).TotalSeconds;
        return maxLead is { } cap ? Math.Min(seconds, cap.TotalSeconds) : seconds;
    }

    /// <summary>
    /// Where a point of the picture that stands still in the scene is at <paramref name="to"/>, from where it was at <paramref name="from"/>: grown away from the
    /// middle by the camera's own zoom, and moved against its own pan and tilt. Autotrack never zooms while it turns the camera, so the order of the two does
    /// not matter.
    /// </summary>
    public static (double X, double Y) Carry(double x, double y, DateTimeOffset from, DateTimeOffset to, IReadOnlyList<ImageMotion>? own)
    {
        (double pan, double tilt) = OwnShift(from, to, own);
        double scale = Math.Exp(OwnScale(from, to, own));
        return (0.5 + (scale * (x - 0.5)) - pan, 0.5 + (scale * (y - 0.5)) + tilt);
    }

    /// <summary>The logarithm of how much the camera's own zoom grew the picture between <paramref name="from"/> and <paramref name="to"/> (0: no zoom).</summary>
    public static double OwnScale(DateTimeOffset from, DateTimeOffset to, IReadOnlyList<ImageMotion>? own)
    {
        double scale = 0;
        foreach (ImageMotion motion in own ?? [])
        {
            DateTimeOffset start = motion.From > from ? motion.From : from;
            DateTimeOffset end = motion.To < to ? motion.To : to;
            double overlap = (end - start).TotalSeconds;
            if (overlap > 0)
            {
                scale += motion.Scale * overlap;
            }
        }

        return scale;
    }

    /// <summary>
    /// How far the camera's own motion turned the view between <paramref name="from"/> and <paramref name="to"/>, in shares of the picture, pan right and tilt up
    /// positive: what stands still moves left by the pan and down by the tilt.
    /// </summary>
    public static (double Pan, double Tilt) OwnShift(DateTimeOffset from, DateTimeOffset to, IReadOnlyList<ImageMotion>? own)
    {
        double pan = 0;
        double tilt = 0;
        foreach (ImageMotion motion in own ?? [])
        {
            DateTimeOffset start = motion.From > from ? motion.From : from;
            DateTimeOffset end = motion.To < to ? motion.To : to;
            double overlap = (end - start).TotalSeconds;
            if (overlap > 0)
            {
                pan += motion.Pan * overlap;
                tilt += motion.Tilt * overlap;
            }
        }

        return (pan, tilt);
    }
}
