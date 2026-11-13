using Bullseye.Control.Domain.Analysis;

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
}

/// <summary>
/// The camera's own commanded motion over a stretch of time, as the picture sees it: how fast the view turns, in shares of the picture a second, pan right and
/// tilt up positive. A view turning right moves what stands still to the left.
/// </summary>
public readonly record struct ImageMotion(DateTimeOffset From, DateTimeOffset To, double Pan, double Tilt);

/// <summary>Where a target will be: its aim point carried forward by its own velocity, less the camera's own motion (1k D7).</summary>
public static class MotionPredictor
{
    /// <summary>
    /// The point of the box the camera aims at: the middle for a vehicle or anything else, and <see cref="AutotrackFigures.PersonAim"/> of the box down from its
    /// top for a person, so the picture holds the head and body, not the feet.
    /// </summary>
    public static (double X, double Y) Aim(TargetSighting target)
    {
        ArgumentNullException.ThrowIfNull(target);
        PictureBox box = target.Box;
        double y = target.Label == DetectorLabels.Person ? box.Top + (box.Height * AutotrackFigures.PersonAim) : box.CenterY;
        return (box.CenterX, y);
    }

    /// <summary>
    /// Where the aim point will be in the picture at <paramref name="at"/>: carried by the target's velocity from its sighting, and moved against each stretch
    /// of the camera's own motion (<paramref name="own"/>) that falls between the sighting and <paramref name="at"/>.
    /// </summary>
    public static (double X, double Y) Predict(TargetSighting target, DateTimeOffset at, IReadOnlyList<ImageMotion>? own = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        (double x, double y) = Aim(target);
        double seconds = (at - target.At).TotalSeconds;
        x += target.Vx * seconds;
        y += target.Vy * seconds;
        foreach (ImageMotion motion in own ?? [])
        {
            DateTimeOffset from = motion.From > target.At ? motion.From : target.At;
            DateTimeOffset to = motion.To < at ? motion.To : at;
            double overlap = (to - from).TotalSeconds;
            if (overlap > 0)
            {
                x -= motion.Pan * overlap;
                y += motion.Tilt * overlap;
            }
        }

        return (x, y);
    }
}
