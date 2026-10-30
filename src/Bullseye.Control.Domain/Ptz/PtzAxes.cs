namespace Bullseye.Control.Domain.Ptz;

/// <summary>
/// How a camera's controls go the wrong way (Task 89): its pan and tilt are swapped (up and down move it left and right), or its pan or its tilt
/// is inverted. A person's setting per camera (<c>ptz.swap_axes</c>, <c>ptz.invert_pan</c>, <c>ptz.invert_tilt</c>), never a rule about a make
/// or a model.
/// </summary>
public readonly record struct PtzAxes(bool Swap, bool InvertPan, bool InvertTilt)
{
    /// <summary>No correction: the camera goes the way it is told.</summary>
    public static PtzAxes None => default;

    public bool IsNone => !Swap && !InvertPan && !InvertTilt;

    /// <summary>
    /// What to send for what the person asked: pan right and tilt up are positive. The inversions come first and are the person's own directions ("left and
    /// right trade places", "up and down trade places"), whatever the swap; the swap comes last (what was asked for up is sent as pan).
    /// </summary>
    public (double Pan, double Tilt) Apply(double pan, double tilt)
    {
        // 0 - x, not -x: an axis at rest stays 0 and never becomes -0, which a camera is sent as "-0".
        double turnedPan = InvertPan ? 0 - pan : pan;
        double turnedTilt = InvertTilt ? 0 - tilt : tilt;
        return Swap ? (turnedTilt, turnedPan) : (turnedPan, turnedTilt);
    }

    /// <summary>
    /// True when the camera's own pan (<paramref name="pan"/> true) or tilt is fed by the person's left and right, false when by up and down: with the axes
    /// swapped, the camera's pan moves the picture up and down.
    /// </summary>
    public bool FedByLeftRight(bool pan) => pan != Swap;

    /// <summary>
    /// The way the camera's own pan or tilt turns for a person's direction on the axis of the picture that feeds it (<see cref="FedByLeftRight"/>): true is
    /// right or up as the person sees it, and the result true is toward the camera's maximum. The same inversion as <see cref="Apply"/>, so a calibration step
    /// that turns "left" goes left on the screen whatever the swap and the inversions. It is its own inverse: given the camera's way it gives the person's.
    /// </summary>
    public bool CameraWay(bool pan, bool personPositive)
    {
        bool inverted = FedByLeftRight(pan) ? InvertPan : InvertTilt;
        return personPositive != inverted;
    }
}

/// <summary>What a nudge (a tap of a pad button) is sent as.</summary>
public enum PtzNudgeKind
{
    /// <summary>A relative move of a small step.</summary>
    Relative,

    /// <summary>A continuous move for a short time, ended by a stop.</summary>
    Timed,

    /// <summary>The camera can do neither.</summary>
    Unsupported,
}

/// <summary>
/// A tap of a pad button: a relative move of a small step where the camera has one for what is asked, otherwise a continuous move for
/// <see cref="TimedMilliseconds"/> and a stop (Task 89).
/// </summary>
public static class PtzNudge
{
    /// <summary>The share of the picture a nudge moves by (a tenth of its width or height).</summary>
    public const double Step = 0.1;

    /// <summary>How long a continuous nudge moves, and the shortest move a tap makes (PTZ round 2: a quarter second was lost on cameras that take that long to start).</summary>
    public const int TimedMilliseconds = 400;

    /// <summary>The share of the camera's speed a continuous nudge moves at: a short, gentle nudge, never a quarter second at full speed.</summary>
    public const double TimedSpeed = 0.4;

    /// <summary>
    /// How to send a nudge of <paramref name="pan"/>, <paramref name="tilt"/> and <paramref name="zoom"/> (-1..1 each, as asked). A camera that moves
    /// continuously for what is asked takes the timed move: the same request as a held button, which every such camera takes the same way (the PTZ tap
    /// brief, 2026-10-27: a relative step in the field-of-view space a Dahua advertises sent it far left). A camera without one takes a relative move
    /// where it has a relative pan and tilt (and a relative zoom, when a zoom is asked), and is otherwise unsupported. The move mode plays no part: it
    /// decides click to move only.
    /// </summary>
    public static PtzNudgeKind Choose(bool relativePanTilt, bool relativeZoom, bool continuousPanTilt, bool continuousZoom, double pan, double tilt, double zoom)
    {
        bool panTilt = pan != 0 || tilt != 0;
        bool wantsZoom = zoom != 0;
        if (!panTilt && !wantsZoom)
        {
            return PtzNudgeKind.Unsupported;
        }

        if ((!panTilt || continuousPanTilt) && (!wantsZoom || continuousZoom))
        {
            return PtzNudgeKind.Timed;
        }

        return relativePanTilt && (!wantsZoom || relativeZoom) ? PtzNudgeKind.Relative : PtzNudgeKind.Unsupported;
    }
}
