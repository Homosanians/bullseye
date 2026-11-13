using Bullseye.Control.Domain.Ptz;

namespace Bullseye.Control.Domain.Autotrack;

/// <summary>
/// The stand-in figures of autotracking (1k Task 3). Task 1 (the spike on the owner's camera) has not measured them yet: until it does, these are the plan's
/// starting values, kept in this one place so the spike's figures replace them here. The camera's own measured response (Task 6) overrides the delay, the step
/// time and the speeds per camera; the settings (Task 7) override the dead zone and the limits.
/// </summary>
public static class AutotrackFigures
{
    /// <summary>From a command sent to the first motion of the picture. Stand-in until the spike's S1.</summary>
    public static readonly TimeSpan CommandDelay = TimeSpan.FromMilliseconds(600);

    /// <summary>From a step sent to the camera settled, the delay included. Stand-in until the spike's S4.</summary>
    public static readonly TimeSpan StepTime = TimeSpan.FromMilliseconds(700);

    /// <summary>
    /// The camera's speed steps on each axis: a velocity (0..1) and the image speed it makes, in shares of the picture a second at the widest zoom. Five
    /// steps, each about twice the one before, as cheap cameras snap their speeds. Stand-in until the spike's S2.
    /// </summary>
    public static readonly IReadOnlyList<SpeedStep> SpeedSteps =
    [
        new(0.2, 0.04),
        new(0.4, 0.09),
        new(0.6, 0.18),
        new(0.8, 0.35),
        new(1.0, 0.7),
    ];

    /// <summary>How far from the middle, as a share of the picture, the target may be before the camera moves (<c>autotrack.dead_zone</c>'s default, Task 7).</summary>
    public const double DeadZone = 0.15;

    /// <summary>The proportional gain of a continuous move: the image speed asked per share of the picture off the middle, a second. Stand-in until the spike's S5.</summary>
    public const double Gain = 1.0;

    /// <summary>How long a continuous move runs unless it is sent again; the controller sends it again after half of this.</summary>
    public static readonly TimeSpan ContinuousTimeout = TimeSpan.FromSeconds(1);

    /// <summary>Where on a person's box the camera aims: this share of its height down from its top.</summary>
    public const double PersonAim = 0.35;

    /// <summary>A target not matched for this long is lost: the camera stops and holds, and a new track near the prediction may be taken.</summary>
    public static readonly TimeSpan MissedForLost = TimeSpan.FromSeconds(1);

    /// <summary>How near the lost target's predicted middle, as a share of the picture, a new track must be to be taken as the target.</summary>
    public const double RetakeRadius = 0.15;

    /// <summary><c>autotrack.lost_after</c>'s default: lost this long, the follow ends and the camera goes back.</summary>
    public static readonly TimeSpan LostAfter = TimeSpan.FromSeconds(10);

    /// <summary><c>autotrack.max_duration</c>'s default; zero is no limit.</summary>
    public static readonly TimeSpan MaxDuration = TimeSpan.FromSeconds(300);
}

/// <summary>One speed of a camera's axis: the velocity sent (0..1) and the image speed it makes, in shares of the picture a second at the widest zoom.</summary>
public readonly record struct SpeedStep(double Velocity, double ImageSpeed);

/// <summary>How the controller moves the camera: the move mode once <c>auto</c> is resolved (1k D6).</summary>
public enum AutotrackMoveKind
{
    /// <summary>Moves by an amount, sent through the camera's <c>ptz.move_mode</c> (<see cref="PtzStepChoice"/>).</summary>
    Steps,

    /// <summary>Velocity moves with a timeout.</summary>
    Continuous,
}

/// <summary>
/// What the controller knows of the camera and the follow: the resolved move mode, the dead zone, and the camera's response (its command delay, step time and
/// speed steps). The service fills it from the camera's measured response and its settings; the defaults are <see cref="AutotrackFigures"/>.
/// </summary>
public sealed record AutotrackTuning
{
    public AutotrackMoveKind Mode { get; init; } = AutotrackMoveKind.Steps;

    /// <summary>A share of the picture from its middle on each axis (<c>autotrack.dead_zone</c>).</summary>
    public double DeadZone { get; init; } = AutotrackFigures.DeadZone;

    public TimeSpan CommandDelay { get; init; } = AutotrackFigures.CommandDelay;

    public TimeSpan StepTime { get; init; } = AutotrackFigures.StepTime;

    /// <summary>The pan speeds, slowest first.</summary>
    public IReadOnlyList<SpeedStep> PanSpeeds { get; init; } = AutotrackFigures.SpeedSteps;

    /// <summary>The tilt speeds, slowest first, in shares of the picture's height a second.</summary>
    public IReadOnlyList<SpeedStep> TiltSpeeds { get; init; } = AutotrackFigures.SpeedSteps;

    /// <summary>False for a camera that moves on one axis at a time (<see cref="PtzCapabilities.CanMoveDiagonally"/>).</summary>
    public bool CanMoveDiagonally { get; init; } = true;

    public double Gain { get; init; } = AutotrackFigures.Gain;
}

/// <summary>A move the controller asks for.</summary>
public abstract record AutotrackCommand;

/// <summary>
/// A move by an amount: the point of the picture (0..1 from the top left) to bring to the middle, as a click to move. The service sends it through
/// <see cref="PtzStepChoice"/> with the camera's <c>ptz.move_mode</c>.
/// </summary>
public sealed record AutotrackStep(double X, double Y) : AutotrackCommand;

/// <summary>A continuous move: pan right and tilt up positive, each one of the camera's speed steps, running for <paramref name="Timeout"/> unless sent again.</summary>
public sealed record AutotrackVelocity(double Pan, double Tilt, TimeSpan Timeout) : AutotrackCommand;

/// <summary>Stop the continuous move under way.</summary>
public sealed record AutotrackStop : AutotrackCommand
{
    public static AutotrackStop Instance { get; } = new();
}

/// <summary>
/// The controller of one follow (1k D7): turns the target's offset from the middle of the picture into moves. It aims at where the target will be when the
/// command takes effect: its last sighting carried forward by its age plus the camera's command delay, with the camera's own motion taken away.
/// <list type="bullet">
/// <item><b>Steps:</b> outside the dead zone, one step to the predicted point, the axes inside it left alone. No new step until the step time has passed, and no
/// frame taken before the camera settled is acted on: it shows the picture mid-move.</item>
/// <item><b>Continuous:</b> the image speed asked is the gain times the predicted offset plus the target's own (compensated) velocity, the derivative term:
/// the camera keeps pace with the target and closes the gap. It is clamped to the camera's range and snapped to its nearest speed step, sent with a timeout
/// and sent again before it runs out. Inside the dead zone the camera only keeps pace with a target that moves at least its slowest speed, and stops for one
/// that does not. A camera that moves one axis at a time gets the larger axis only.</item>
/// </list>
/// Pure: the caller gives the time.
/// </summary>
public sealed class AutotrackController
{
    private readonly AutotrackTuning _tuning;
    private readonly List<ImageMotion> _own = [];
    private DateTimeOffset? _lastStep;
    private (double Pan, double Tilt)? _sent;
    private DateTimeOffset _sentAt;

    public AutotrackController(AutotrackTuning tuning)
    {
        ArgumentNullException.ThrowIfNull(tuning);
        _tuning = tuning;
    }

    /// <summary>The camera's own motion the controller has commanded (continuous moves), for the prediction and for the tracker's shift.</summary>
    public IReadOnlyList<ImageMotion> OwnMotion => _own;

    /// <summary>The move for a fresh sighting of the target at <paramref name="now"/>, or null when the camera should carry on as it is.</summary>
    public AutotrackCommand? Next(TargetSighting target, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(target);
        return _tuning.Mode == AutotrackMoveKind.Steps ? NextStep(target, now) : NextVelocity(target, now);
    }

    /// <summary>The target is lost: the camera stops and holds. A stop for a continuous move under way, else nothing.</summary>
    public AutotrackCommand? Hold(DateTimeOffset now) => Moving(now) ? Stop(now) : null;

    private AutotrackStep? NextStep(TargetSighting target, DateTimeOffset now)
    {
        if (_lastStep is { } last && (now < last + _tuning.StepTime || target.At < last + _tuning.StepTime))
        {
            return null;
        }

        (double x, double y) = MotionPredictor.Predict(target, now + _tuning.CommandDelay);
        bool panOut = Math.Abs(x - 0.5) > _tuning.DeadZone;
        bool tiltOut = Math.Abs(y - 0.5) > _tuning.DeadZone;
        if (!panOut && !tiltOut)
        {
            return null;
        }

        _lastStep = now;
        return new AutotrackStep(panOut ? Math.Clamp(x, 0, 1) : 0.5, tiltOut ? Math.Clamp(y, 0, 1) : 0.5);
    }

    private AutotrackCommand? NextVelocity(TargetSighting target, DateTimeOffset now)
    {
        (double x, double y) = MotionPredictor.Predict(target, now + _tuning.CommandDelay, _own);
        double right = x - 0.5;
        double up = 0.5 - y;
        double pan = Axis(right, target.Vx, _tuning.PanSpeeds);
        double tilt = Axis(up, -target.Vy, _tuning.TiltSpeeds);
        if (!_tuning.CanMoveDiagonally)
        {
            (pan, tilt) = PtzGeometry.OneAxis(pan, tilt);
        }

        if (pan == 0 && tilt == 0)
        {
            return Hold(now);
        }

        if (_sent == (pan, tilt) && Moving(now) && now - _sentAt < AutotrackFigures.ContinuousTimeout / 2)
        {
            return null;
        }

        _sent = (pan, tilt);
        _sentAt = now;
        DateTimeOffset from = now + _tuning.CommandDelay;
        Record(new ImageMotion(from, from + AutotrackFigures.ContinuousTimeout, Math.Sign(pan) * ImageSpeed(pan, _tuning.PanSpeeds), Math.Sign(tilt) * ImageSpeed(tilt, _tuning.TiltSpeeds)), now);
        return new AutotrackVelocity(pan, tilt, AutotrackFigures.ContinuousTimeout);
    }

    /// <summary>
    /// The velocity on one axis for an <paramref name="offset"/> from the middle and the target's own <paramref name="pace"/> on it (both right or up positive).
    /// Outside the dead zone: the gain times the offset plus the pace. Inside it: the pace alone when the target moves at least as fast as the slowest step, so a
    /// walker in the middle is kept there without the camera stopping and starting; else nothing.
    /// </summary>
    private double Axis(double offset, double pace, IReadOnlyList<SpeedStep> steps)
    {
        if (Math.Abs(offset) > _tuning.DeadZone)
        {
            return Snap((_tuning.Gain * offset) + pace, steps);
        }

        return steps.Count > 0 && Math.Abs(pace) >= steps.Min(step => step.ImageSpeed) ? Snap(pace, steps) : 0;
    }

    private AutotrackStop Stop(DateTimeOffset now)
    {
        _sent = null;
        DateTimeOffset from = now + _tuning.CommandDelay;
        Record(new ImageMotion(from, from, 0, 0), now);
        return AutotrackStop.Instance;
    }

    /// <summary>A continuous move was sent and has not run out.</summary>
    private bool Moving(DateTimeOffset now) => _sent is not null && now < _sentAt + _tuning.CommandDelay + AutotrackFigures.ContinuousTimeout;

    /// <summary>Adds a stretch of own motion: the one before ends where it starts, and stretches long past are dropped.</summary>
    private void Record(ImageMotion motion, DateTimeOffset now)
    {
        for (int i = 0; i < _own.Count; i++)
        {
            if (_own[i].To > motion.From)
            {
                _own[i] = _own[i] with { To = motion.From > _own[i].From ? motion.From : _own[i].From };
            }
        }

        _own.RemoveAll(stretch => stretch.To < now - TimeSpan.FromSeconds(10) || stretch.To <= stretch.From);
        if (motion.To > motion.From)
        {
            _own.Add(motion);
        }
    }

    /// <summary>
    /// The velocity, signed, of the speed step whose image speed is nearest to <paramref name="speed"/> (shares of the picture a second): beyond the fastest it is
    /// the fastest, and below half the slowest it is none.
    /// </summary>
    private static double Snap(double speed, IReadOnlyList<SpeedStep> steps)
    {
        double size = Math.Abs(speed);
        if (steps.Count == 0 || !double.IsFinite(size) || size < steps.Min(step => step.ImageSpeed) / 2)
        {
            return 0;
        }

        return Math.Sign(speed) * steps.MinBy(step => Math.Abs(step.ImageSpeed - size)).Velocity;
    }

    /// <summary>The image speed of a velocity sent, from the camera's steps.</summary>
    private static double ImageSpeed(double velocity, IReadOnlyList<SpeedStep> steps) =>
        velocity == 0 || steps.Count == 0 ? 0 : steps.MinBy(step => Math.Abs(step.Velocity - Math.Abs(velocity))).ImageSpeed;
}
