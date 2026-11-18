using Bullseye.Control.Domain.Autotrack;

namespace Bullseye.Control.Domain.Ptz;

/// <summary>
/// How a move by an amount (a click to move, an autotrack step) reaches a camera, picked once from what it lists and what it was seen to do (owner,
/// 2026-11-15: a fallback chain, pulses last, kept easy to remove: this is the one switch point).
/// </summary>
public enum PtzStepRoute
{
    /// <summary>The camera's own relative or absolute move (<see cref="PtzStepChoice"/>).</summary>
    Steps,

    /// <summary>A timed continuous move and a stop (<see cref="PtzPulse"/>): the camera has no step that works, and turns continuously.</summary>
    Pulses,

    /// <summary>Nothing turns the camera: it lists no pan or tilt move, its test found it does not move, or neither steps nor pulses were seen to turn it.</summary>
    None,
}

/// <summary>What a camera was seen to do with one kind of move.</summary>
public enum PtzStepVerdict
{
    /// <summary>Not seen yet: the next move of the kind is checked.</summary>
    Unknown,

    /// <summary>Seen to turn the camera: not checked again until the record is cleared.</summary>
    Works,

    /// <summary>Taken by the camera and seen not to turn it.</summary>
    Ignored,
}

/// <summary>
/// What a camera was seen to do with click to move's moves (record truth, adapt at display). Kept per camera with its
/// capabilities; a camera of the same model with no record of its own starts from another's <see cref="PtzStepVerdict.Ignored"/>. "Try steps again" clears it.
/// </summary>
public sealed record PtzStepsRecord
{
    /// <summary>The camera's relative or absolute steps.</summary>
    public PtzStepVerdict Steps { get; init; }

    /// <summary>Timed continuous pulses.</summary>
    public PtzStepVerdict Pulses { get; init; }

    /// <summary>What the verdicts were seen by: <c>position</c> (the reported position) or <c>picture</c> (the live picture shifted, or did not).</summary>
    public string? SeenBy { get; init; }

    /// <summary>When the last verdict was written.</summary>
    public DateTimeOffset At { get; init; }

    /// <summary>
    /// The step that was seen to turn the camera (the retry's, when the first one did not): a click goes by it from then on, never again by the one it
    /// ignored. Null until a step worked.
    /// </summary>
    public PtzStepKind? WorkingStep { get; init; }

    /// <summary>A step not seen to turn the camera once, with nothing to confirm it in the same click: a second miss makes it <see cref="PtzStepVerdict.Ignored"/>.</summary>
    public int StepsMissed { get; init; }

    /// <summary>
    /// The step's last miss was one the camera neither answered nor was seen to turn on: the next click gives its step only the send bound before it goes on to a
    /// short turn. A step that answers clears it.
    /// </summary>
    public bool StepsSilent { get; init; }

    /// <summary>A pulse not seen to turn the camera once: a second miss makes it <see cref="PtzStepVerdict.Ignored"/> (which hides click to move and Follow).</summary>
    public int PulsesMissed { get; init; }

    /// <summary>A record "Try steps again" left: steps are tried again, and no other camera's record of the model is taken over it.</summary>
    public static PtzStepsRecord Cleared(DateTimeOffset at) => new() { At = at };
}

/// <summary>
/// A pulse: one continuous move of <paramref name="Length"/> and a stop. <paramref name="Pan"/> and <paramref name="Tilt"/> are the velocities sent (-1..1, pan
/// right and tilt up positive, the picture's axes); <paramref name="PanImageSpeed"/> and <paramref name="TiltImageSpeed"/> the picture's speed they make, signed,
/// in shares of the widest picture a second: what the pulse really turns, for autotrack's own motion.
/// </summary>
public sealed record PtzPulsePlan(double Pan, double Tilt, TimeSpan Length, double PanImageSpeed, double TiltImageSpeed);

/// <summary>
/// Click to move on a camera whose steps do not work: a step becomes a timed continuous move, its speed and length worked out from the
/// picture offset and the camera's speeds (its measured ones where the response was measured, else <see cref="AutotrackFigures.SpeedSteps"/>).
/// </summary>
public static class PtzPulse
{
    /// <summary>The shortest pulse: a tap's length (<see cref="PtzNudge.TimedMilliseconds"/>), which cameras that start slowly were seen to need.</summary>
    public static readonly TimeSpan Shortest = TimeSpan.FromMilliseconds(PtzNudge.TimedMilliseconds);

    /// <summary>The longest pulse: a far click is turned at a faster speed rather than for longer. A plain constant, not a setting.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(2);

    /// <summary>An offset smaller than this share of the picture is not turned: half a percent, as the response fit counts a move.</summary>
    public const double Least = PtzResponseFit.Moved;

    /// <summary>
    /// The pulse that brings a point <paramref name="right"/> and <paramref name="up"/> of the middle (shares of the picture, right and up positive) to it; null
    /// when there is nothing to turn. One length for both axes, set by the larger offset at the slowest speed that covers it within <see cref="Longest"/>; the
    /// other axis takes the speed nearest to what covers its offset in that time. A camera that moves on one axis at a time (<paramref name="diagonal"/> false)
    /// gets the larger axis only. The image speeds are what the speeds chosen really make, so a pulse that falls short or overshoots says so.
    /// </summary>
    public static PtzPulsePlan? Plan(double right, double up, IReadOnlyList<SpeedStep> panSpeeds, IReadOnlyList<SpeedStep> tiltSpeeds, bool diagonal = true)
    {
        ArgumentNullException.ThrowIfNull(panSpeeds);
        ArgumentNullException.ThrowIfNull(tiltSpeeds);
        if (!diagonal)
        {
            (right, up) = PtzGeometry.OneAxis(right, up);
        }

        right = Math.Abs(right) < Least ? 0 : right;
        up = Math.Abs(up) < Least ? 0 : up;
        bool panLeads = Math.Abs(right) >= Math.Abs(up);
        double lead = panLeads ? right : up;
        IReadOnlyList<SpeedStep> leadSpeeds = Usable(panLeads ? panSpeeds : tiltSpeeds);
        if (lead == 0 || leadSpeeds.Count == 0)
        {
            return null;
        }

        // The slowest speed that covers the offset within the longest pulse, else the fastest for the longest pulse.
        SpeedStep leadStep = leadSpeeds.FirstOrDefault(step => Math.Abs(lead) / step.ImageSpeed <= Longest.TotalSeconds, leadSpeeds[^1]);
        double seconds = Math.Clamp(Math.Abs(lead) / leadStep.ImageSpeed, Shortest.TotalSeconds, Longest.TotalSeconds);
        double other = panLeads ? up : right;
        IReadOnlyList<SpeedStep> otherSpeeds = Usable(panLeads ? tiltSpeeds : panSpeeds);
        SpeedStep? otherStep = other == 0 || otherSpeeds.Count == 0 ? null : Nearest(Math.Abs(other) / seconds, otherSpeeds);
        double leadVelocity = Math.Sign(lead) * leadStep.Velocity;
        double leadSpeed = Math.Sign(lead) * leadStep.ImageSpeed;
        double otherVelocity = otherStep is { } o ? Math.Sign(other) * o.Velocity : 0;
        double otherSpeed = otherStep is { } s ? Math.Sign(other) * s.ImageSpeed : 0;
        TimeSpan length = TimeSpan.FromMilliseconds(Math.Round(seconds * 1000));
        return panLeads
            ? new PtzPulsePlan(leadVelocity, otherVelocity, length, leadSpeed, otherSpeed)
            : new PtzPulsePlan(otherVelocity, leadVelocity, length, otherSpeed, leadSpeed);
    }

    /// <summary>
    /// The speeds a pulse is planned by, as the picture's axes (horizontal, vertical): the measured rates in shares of the widest picture with the view shares in use
    /// (the standard <see cref="PtzGeometry.WidePanShare"/> and <see cref="PtzGeometry.WideTiltShare"/> where the view is not calibrated), else
    /// <see cref="AutotrackFigures.SpeedSteps"/>. With <paramref name="swapAxes"/> the camera's tilt turns the picture left and right.
    /// </summary>
    public static (IReadOnlyList<SpeedStep> Horizontal, IReadOnlyList<SpeedStep> Vertical) Speeds(PtzResponse? response, double? panShare, double? tiltShare, bool swapAxes)
    {
        IReadOnlyList<SpeedStep> pan = response is { PanRates.Count: > 0 } ? PtzResponseFit.ToSpeeds(response.PanRates, panShare ?? PtzGeometry.WidePanShare, response.PanWidth) : [];
        IReadOnlyList<SpeedStep> tilt = response is { TiltRates.Count: > 0 } ? PtzResponseFit.ToSpeeds(response.TiltRates, tiltShare ?? PtzGeometry.WideTiltShare, response.TiltWidth) : [];
        pan = pan.Count > 0 ? pan : AutotrackFigures.SpeedSteps;
        tilt = tilt.Count > 0 ? tilt : AutotrackFigures.SpeedSteps;
        return swapAxes ? (tilt, pan) : (pan, tilt);
    }

    /// <summary>
    /// The route of a camera's moves by an amount. <paramref name="node"/> null (never read) and no test is "try the steps", as before. <paramref name="hasStep"/>:
    /// a relative or absolute move is usable in the camera's move mode (<see cref="PtzStepChoice"/>).
    /// </summary>
    public static PtzStepRoute Route(PtzNodeFacts? node, PtzCapabilities capabilities, PtzStepsRecord? record, bool hasStep)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        bool seenTurning = record is not null && (record.Steps == PtzStepVerdict.Works || record.Pulses == PtzStepVerdict.Works);
        if (capabilities is { Tested: true, CanMove: false } && !seenTurning)
        {
            return PtzStepRoute.None;
        }

        bool steps = (node is null || hasStep) && record?.Steps != PtzStepVerdict.Ignored;
        bool pulses = (node is null || node.ContinuousPanTilt) && record?.Pulses != PtzStepVerdict.Ignored;
        return steps ? PtzStepRoute.Steps : pulses ? PtzStepRoute.Pulses : PtzStepRoute.None;
    }

    private static IReadOnlyList<SpeedStep> Usable(IReadOnlyList<SpeedStep> steps) =>
        [.. steps.Where(step => step.ImageSpeed > 0 && step.Velocity > 0).OrderBy(step => step.ImageSpeed)];

    private static SpeedStep Nearest(double speed, IReadOnlyList<SpeedStep> steps) => steps.MinBy(step => Math.Abs(step.ImageSpeed - speed));
}
