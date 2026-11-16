using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Tracking;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Autotrack;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.Autotrack;

/// <summary>One leg of a walk: how long it lasts and how fast the box goes, in shares of the home picture per second (x right, y down).</summary>
internal readonly record struct WalkLeg(double Seconds, double Vx, double Vy);

/// <summary>Something that walks through the scene: where it starts (the box's left and top, in shares of the home picture), its size, and its legs.</summary>
internal sealed record Walker(long TrackId, string Label, double Left, double Top, double Width, double Height, IReadOnlyList<WalkLeg> Legs)
{
    /// <summary>
    /// A walking person: 1.4 m/s, about 15 m from a camera whose widest picture spans about 12 m there, is about 0.12 of the picture a second. A person
    /// there is about 0.3 of the picture tall and 0.08 wide.
    /// </summary>
    public const double WalkingSpeed = 0.12;

    /// <summary>Where the box is <paramref name="seconds"/> into the walk (left, top), in shares of the home picture; it stays where the last leg ended.</summary>
    public (double Left, double Top, double Vx, double Vy) At(double seconds)
    {
        double left = Left;
        double top = Top;
        double vx = 0;
        double vy = 0;
        double rest = seconds;
        foreach (WalkLeg leg in Legs)
        {
            double part = Math.Min(rest, leg.Seconds);
            left += leg.Vx * part;
            top += leg.Vy * part;
            rest -= part;
            if (rest <= 0)
            {
                vx = leg.Vx;
                vy = leg.Vy;
                break;
            }
        }

        return (left, top, vx, vy);
    }
}

/// <summary>The virtual camera: what it can do and how slowly it does it.</summary>
internal sealed record RigCamera
{
    /// <summary>The share of the pan range the widest picture spans (<c>ptz.view_pan_share</c>).</summary>
    public double PanShare { get; init; } = 0.2;

    /// <summary>The share of the tilt range the widest picture spans (<c>ptz.view_tilt_share</c>).</summary>
    public double TiltShare { get; init; } = 0.3;

    /// <summary>From a command to the first motion.</summary>
    public TimeSpan Delay { get; init; } = AutotrackFigures.CommandDelay;

    /// <summary>From a step sent to the camera settled.</summary>
    public TimeSpan StepTime { get; init; } = AutotrackFigures.StepTime;

    /// <summary>The speeds the camera really moves at; a velocity is snapped to the nearest.</summary>
    public IReadOnlyList<SpeedStep> Speeds { get; init; } = AutotrackFigures.SpeedSteps;

    public bool CanMoveDiagonally { get; init; } = true;

    /// <summary>The spread of the tracker's box position, in shares of the picture.</summary>
    public double BoxNoise { get; init; } = 0.004;

    /// <summary>The spread of the tracker's velocity, in shares of the picture a second.</summary>
    public double SpeedNoise { get; init; } = 0.01;

    /// <summary>From a frame to its target box at the controller.</summary>
    public TimeSpan Latency { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>How fast the zoom goes at <see cref="AutotrackFigures.ZoomVelocity"/>, in shares of the zoom range a second (1k Task 12).</summary>
    public double ZoomRate { get; init; } = AutotrackFigures.ZoomRate;

    /// <summary>
    /// The share of each commanded motion the camera really turns: below 1, a camera whose <c>ptz.view_*_share</c> is set too small, whose zoom curve is
    /// guessed, or which slows itself at zoom. The controller is not told.
    /// </summary>
    public double TurnShare { get; init; } = 1;

    /// <summary>
    /// The tracker is the AI host's: a <see cref="KalmanBox"/> whose state is shifted by the motion the controller planned (as <c>CameraPipeline</c> applies
    /// it), so its velocity holds whatever the camera turned less than planned. False: an ideal tracker that reports the scene velocity.
    /// </summary>
    public bool PlannedTracker { get; init; }

    /// <summary>The camera's real zoom curve (null: <see cref="PtzGeometry.Narrowing"/>, the guess). The controller is told only what its tuning says.</summary>
    public NarrowingCurve? Curve { get; init; }

    /// <summary>Where the zoom is when the run starts, a share of the range.</summary>
    public double StartZoom { get; init; }
}

/// <summary>What a run of the rig measured.</summary>
internal sealed record RigRun(int Frames, int InPicture, int InMiddleThird, int PanSignChanges, int DiagonalCommands, IReadOnlyList<(DateTimeOffset At, AutotrackCommand Command)> Commands, FollowSession Session)
{
    public double MiddleThirdShare => Frames == 0 ? 0 : (double)InMiddleThird / Frames;

    public double InPictureShare => Frames == 0 ? 0 : (double)InPicture / Frames;

    /// <summary>The target's real height in the picture at the end of the run, a share of the picture's height.</summary>
    public double Height { get; init; }

    /// <summary>The camera's real zoom at the end of the run, a share of its range (0 the widest).</summary>
    public double Zoom { get; init; }

    /// <summary>The camera's real zoom when the follow ended (null: it did not end).</summary>
    public double? ZoomAtEnd { get; init; }

    /// <summary>The highest the camera's real zoom went during the run.</summary>
    public double MostZoom { get; init; }

    /// <summary>The farthest the camera's real tilt went from where it started, in heights of the widest picture.</summary>
    public double MostTiltAway { get; init; }

    /// <summary>The farthest the camera's real pan went from where it started, in widths of the widest picture.</summary>
    public double MostPanAway { get; init; }
}

/// <summary>
/// The closed loop without video (Task 3): a world of walking boxes and a virtual PTZ camera, run in fake time at the detector's 5 fps. The camera has pan and
/// tilt, a picture worked out from its view shares, a command delay, snapped speeds, maybe one axis at a time, a step time, and noise on the boxes. A step is
/// applied through <see cref="PtzGeometry.Absolute"/> with the same shares, as the service will send it, so the picture here is that function's exact inverse.
/// The tracker is ideal apart from the noise: it reports the target while its box is in the picture, with the velocity of the box in the scene (compensated for
/// the camera's own motion, as Task 4's shift does). The camera zooms too (1k Task 12): zoomed in by <see cref="PtzGeometry.Narrowing"/>, the picture is that
/// much narrower and the boxes that much larger, and the controller is told the zoom as the service reads it.
/// </summary>
internal sealed class VirtualPtzRig
{
    private static readonly PtzSpan Range = new(-1, 1);
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan FrameEvery = TimeSpan.FromMilliseconds(200);

    private readonly RigCamera _camera;
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 11, 12, 10, 0, 0, TimeSpan.Zero));
    private readonly Random _random;
    private readonly List<Pending> _pending = [];

    // Where the camera points, in its own units, and what it is doing.
    private double _pan;
    private double _tilt;
    private double _panSpeed;
    private double _tiltSpeed;
    private DateTimeOffset _velocityUntil = DateTimeOffset.MaxValue;
    private (DateTimeOffset From, DateTimeOffset To, double FromPan, double FromTilt, double ToPan, double ToTilt)? _step;
    private double _zoom;
    private double _zoomSpeed;
    private DateTimeOffset _zoomUntil = DateTimeOffset.MinValue;
    private double _mostZoom;
    private double _mostTiltAway;
    private double _mostPanAway;
    private KalmanBox? _kalman;
    private DateTimeOffset _kalmanAt;

    public VirtualPtzRig(RigCamera camera, int seed = 1)
    {
        _camera = camera;
        _random = new Random(seed);
        _zoom = camera.StartZoom;
    }

    private DateTimeOffset Now => _time.GetUtcNow();

    /// <summary>The width of the picture in pan units, at the widest zoom: the camera's speeds turn it by this many units a second for each picture a second.</summary>
    private double WideWidth => _camera.PanShare * Range.Width;

    private double WideHeight => _camera.TiltShare * Range.Width;

    /// <summary>How many times narrower the picture is than at the widest zoom.</summary>
    private double Narrowing => _camera.Curve is { } curve ? curve.At(_zoom) : PtzGeometry.Narrowing(_zoom);

    /// <summary>No zoom is on its way to the camera or under way: a read now tells what the last zoom did, as the service's read after a zoom does.</summary>
    private bool ZoomSettled => Now >= _zoomUntil && !_pending.Any(pending => pending.Command is AutotrackZoom);

    /// <summary>The width of the picture in pan units now.</summary>
    private double PictureWidth => WideWidth / Narrowing;

    private double PictureHeight => WideHeight / Narrowing;

    /// <summary>
    /// Follows <paramref name="target"/> for <paramref name="seconds"/>, with <paramref name="others"/> walking about too. The camera starts pointing at the home
    /// picture. The target's track is lost to the tracker in <paramref name="hidden"/> (seconds from the start, from and to), as when it walks behind something;
    /// after it, the tracker reports it under the track <paramref name="retrack"/> when one is given, as a tracker that broke the track does.
    /// </summary>
    public RigRun Run(Walker target, double seconds, AutotrackTuning tuning, IReadOnlyList<Walker>? others = null, (double From, double To)? hidden = null, FollowLimits? limits = null, long? retrack = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(tuning);
        others ??= [];
        DateTimeOffset start = Now;
        var controller = new AutotrackController(tuning);
        FollowSession? session = null;
        var commands = new List<(DateTimeOffset, AutotrackCommand)>();
        var frames = new Queue<(DateTimeOffset At, TargetSighting? Target, List<TargetSighting> Others)>();
        int frameCount = 0;
        int inPicture = 0;
        int middle = 0;
        int signChanges = 0;
        int diagonal = 0;
        int lastPanSign = 0;
        double? zoomAtEnd = null;
        DateTimeOffset nextFrame = start;
        while (Now - start < TimeSpan.FromSeconds(seconds))
        {
            Physics();
            if (Now >= nextFrame)
            {
                double t = (Now - start).TotalSeconds;
                TargetSighting truth = Sight(target, t, noisy: false);
                (double ax, double ay) = MotionPredictor.Aim(truth);
                frameCount++;
                if (ax is >= 0 and <= 1 && ay is >= 0 and <= 1)
                {
                    inPicture++;
                }

                if (Math.Abs(ax - 0.5) <= 1.0 / 6 && Math.Abs(ay - 0.5) <= 1.0 / 6)
                {
                    middle++;
                }

                bool shows = InPicture(truth) && !(hidden is { } h && t >= h.From && t < h.To);
                List<TargetSighting> seen = [.. others.Select(other => Sight(other, t, noisy: true)).Where(InPicture)];
                Walker reported = retrack is { } id && hidden is { } gone && t >= gone.To ? target with { TrackId = id } : target;
                TargetSighting? report = shows ? Track(Sight(reported, t, noisy: true), controller.OwnMotion) : null;
                frames.Enqueue((Now, report, seen));
                nextFrame += FrameEvery;
            }

            while (frames.Count > 0 && Now - frames.Peek().At >= _camera.Latency)
            {
                (DateTimeOffset frameAt, TargetSighting? sighting, List<TargetSighting> seen) = frames.Dequeue();
                if (session is null)
                {
                    if (sighting is null)
                    {
                        continue;
                    }

                    session = new FollowSession(sighting, Now, limits ?? FollowLimits.Default);
                }
                else
                {
                    TargetSighting? mine = sighting is not null && sighting.TrackId == session.Target.TrackId ? sighting : null;
                    List<TargetSighting> rest = [.. seen, .. sighting is not null && mine is null ? [sighting] : Array.Empty<TargetSighting>()];
                    session.Observe(Now, mine, rest, controller.OwnMotion);
                }

                // The service reads the zoom after each command; the rig tells it at each decision.
                controller.ReadZoom(_zoom, ZoomSettled);
                zoomAtEnd ??= session.State == FollowState.Ended ? _zoom : null;
                AutotrackCommand? command = session.State switch
                {
                    // The controller acts on a fresh sighting of the target only.
                    FollowState.Following when session.Target.At == frameAt => controller.Next(session.Target, Now),
                    FollowState.Following => null,
                    _ => controller.Hold(Now),
                };
                if (command is null)
                {
                    continue;
                }

                commands.Add((Now, command));
                if (command is AutotrackVelocity { Pan: var pan, Tilt: var tilt })
                {
                    if (pan != 0 && tilt != 0 && !_camera.CanMoveDiagonally)
                    {
                        diagonal++;
                    }

                    int sign = Math.Sign(pan);
                    if (sign != 0)
                    {
                        signChanges += lastPanSign != 0 && sign != lastPanSign ? 1 : 0;
                        lastPanSign = sign;
                    }
                }
                else if (command is AutotrackStep { X: var x })
                {
                    int sign = Math.Sign(Math.Round(x - 0.5, 6));
                    if (sign != 0)
                    {
                        signChanges += lastPanSign != 0 && sign != lastPanSign ? 1 : 0;
                        lastPanSign = sign;
                    }
                }

                Send(command);
            }

            _time.Advance(Tick);
        }

        return new RigRun(frameCount, inPicture, middle, signChanges, diagonal, commands, session ?? throw new InvalidOperationException("The target was never seen."))
        {
            Height = Sight(target, seconds, noisy: false).Box.Height,
            Zoom = _zoom,
            ZoomAtEnd = zoomAtEnd,
            MostZoom = _mostZoom,
            MostTiltAway = _mostTiltAway,
            MostPanAway = _mostPanAway,
        };
    }

    /// <summary>
    /// The same walk followed by <see cref="AutotrackFollow"/>, the service's per-camera core, not the whole service with its camera calls (1k Task 8): each frame goes to it as the AI host's wire
    /// <see cref="TargetBox"/> (a frame without the target is a tick), and each command it decides comes back with the image motion the service sends the AI host,
    /// collected in <paramref name="motions"/> with the command. <paramref name="startWhen"/>, when given, is a filter's start (1k Task 11): the follow starts on
    /// the first box it passes, by the track's id, as <see cref="AutotrackService.StartRuleAsync"/> does; until then the camera stays at home.
    /// </summary>
    public RigRun RunThroughFollow(Walker target, double seconds, AutotrackTuning tuning, List<(AutotrackCommand Command, PtzMotion Motion)> motions, Func<TargetBox, bool>? startWhen = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(motions);
        DateTimeOffset start = Now;
        AutotrackFollow? follow = null;
        var commands = new List<(DateTimeOffset, AutotrackCommand)>();
        var frames = new Queue<(DateTimeOffset At, TargetBox? Box)>();
        int frameCount = 0;
        int inPicture = 0;
        int middle = 0;
        DateTimeOffset nextFrame = start;
        while (Now - start < TimeSpan.FromSeconds(seconds))
        {
            Physics();
            if (Now >= nextFrame)
            {
                double t = (Now - start).TotalSeconds;
                TargetSighting truth = Sight(target, t, noisy: false);
                (double ax, double ay) = MotionPredictor.Aim(truth);
                frameCount++;
                inPicture += ax is >= 0 and <= 1 && ay is >= 0 and <= 1 ? 1 : 0;
                middle += Math.Abs(ax - 0.5) <= 1.0 / 6 && Math.Abs(ay - 0.5) <= 1.0 / 6 ? 1 : 0;
                frames.Enqueue((Now, InPicture(truth) ? Wire(Sight(target, t, noisy: true)) : null));
                nextFrame += FrameEvery;
            }

            while (frames.Count > 0 && Now - frames.Peek().At >= _camera.Latency)
            {
                TargetBox? box = frames.Dequeue().Box;
                if (follow is null)
                {
                    if (box is not null && (startWhen?.Invoke(box) ?? true))
                    {
                        follow = new AutotrackFollow("rig", new FollowReply { TrackId = box.TrackId, Label = target.Label, Box = box.Box }, Now, tuning, FollowLimits.Default, AutotrackStarter.Filter("rig", "Dune"));
                    }

                    continue;
                }

                follow.Controller.ReadZoom(_zoom, ZoomSettled);
                AutotrackDecision decision = box is null ? follow.Tick(Now) : follow.Target(box, Now);
                if (decision.Command is not { } command)
                {
                    continue;
                }

                commands.Add((Now, command));
                motions.Add((command, decision.Motion!));
                Send(command);
            }

            _time.Advance(Tick);
        }

        return new RigRun(frameCount, inPicture, middle, 0, 0, commands, follow?.Session ?? throw new InvalidOperationException("The target was never seen."))
        {
            Height = Sight(target, seconds, noisy: false).Box.Height,
            Zoom = _zoom,
            MostZoom = _mostZoom,
        };
    }

    /// <summary>A sighting as the AI host sends it: the box by its corners, the time in Unix milliseconds.</summary>
    private static TargetBox Wire(TargetSighting sighting) => new()
    {
        CameraId = "rig",
        TrackId = "rig:" + sighting.TrackId.ToString(System.Globalization.CultureInfo.InvariantCulture),
        Box = new FrameBox { X1 = (float)sighting.Box.Left, Y1 = (float)sighting.Box.Top, X2 = (float)(sighting.Box.Left + sighting.Box.Width), Y2 = (float)(sighting.Box.Top + sighting.Box.Height) },
        Vx = (float)sighting.Vx,
        Vy = (float)sighting.Vy,
        AtUnixMs = sighting.At.ToUnixTimeMilliseconds(),
        Matched = true,
    };

    /// <summary>
    /// The target's sighting as the tracker reports it: with <see cref="RigCamera.PlannedTracker"/>, its velocity is the AI host's Kalman estimate, its state
    /// shifted before each frame by the motion the controller planned since the frame before (dx = -pan, dy = +tilt), whatever the camera really turned.
    /// </summary>
    private TargetSighting Track(TargetSighting sighting, IReadOnlyList<ImageMotion> planned)
    {
        if (!_camera.PlannedTracker)
        {
            return sighting;
        }

        PictureBox b = sighting.Box;
        var box = new Box((float)b.Left, (float)b.Top, (float)(b.Left + b.Width), (float)(b.Top + b.Height));
        if (_kalman is null)
        {
            _kalman = new KalmanBox(box, Now);
        }
        else
        {
            (double pan, double tilt) = MotionPredictor.OwnShift(_kalmanAt, Now, planned);
            _kalman.Shift((float)-pan, (float)tilt, 1f);
            _kalman.Predict(Now);
            _kalman.Update(box);
        }

        _kalmanAt = Now;
        (float vx, float vy) = _kalman.Velocity;
        return sighting with { Vx = vx, Vy = vy };
    }

    private static bool InPicture(TargetSighting sighting)
    {
        double x = sighting.Box.Left + (sighting.Box.Width / 2);
        double y = sighting.Box.Top + (sighting.Box.Height / 2);
        return x is >= 0 and <= 1 && y is >= 0 and <= 1;
    }

    /// <summary>The walker's box in the camera's picture now, as the tracker reports it.</summary>
    private TargetSighting Sight(Walker walker, double seconds, bool noisy)
    {
        (double left, double top, double vx, double vy) = walker.At(seconds);

        // Shares of the home picture (at the widest zoom) to the camera's units: the home picture is centred on pan 0, tilt 0.
        double scenePan = (left + (walker.Width / 2) - 0.5) * WideWidth;
        double sceneTilt = (0.5 - (top + (walker.Height / 2))) * WideHeight;

        // The exact inverse of PtzGeometry.Absolute at the zoom now: zoomed in, the picture is narrower and everything in it larger.
        double x = 0.5 + ((scenePan - _pan) / PictureWidth);
        double y = 0.5 - ((sceneTilt - _tilt) / PictureHeight);
        double width = walker.Width * Narrowing;
        double height = walker.Height * Narrowing;
        double boxNoise = noisy ? _camera.BoxNoise : 0;
        double speedNoise = noisy ? _camera.SpeedNoise : 0;
        var box = new PictureBox(x - (width / 2) + Noise(boxNoise), y - (height / 2) + Noise(boxNoise), width, height);
        return new TargetSighting(walker.TrackId, walker.Label, box, (vx * Narrowing) + Noise(speedNoise), (vy * Narrowing) + Noise(speedNoise), Now);
    }

    private double Noise(double spread)
    {
        if (spread == 0)
        {
            return 0;
        }

        // Box-Muller.
        double u1 = 1.0 - _random.NextDouble();
        double u2 = _random.NextDouble();
        return spread * Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }

    private void Send(AutotrackCommand command)
    {
        DateTimeOffset at = Now + _camera.Delay;
        switch (command)
        {
            case AutotrackStep step:
                // The camera works out the position when the command arrives, from where it points then, as the service does.
                PtzPoint? to = PtzGeometry.Absolute(step.X, step.Y, new PtzPoint(_pan, _tilt, _zoom), Range, Range, _zoom, _camera.PanShare, _camera.TiltShare);
                Assert.NotNull(to);
                double share = _camera.TurnShare;
                var turned = new PtzPoint(_pan + ((to.Value.Pan!.Value - _pan) * share), _tilt + ((to.Value.Tilt!.Value - _tilt) * share), _zoom);
                _pending.Add(new Pending(at, command, turned, Now + _camera.StepTime));
                break;
            default:
                _pending.Add(new Pending(at, command, default, at));
                break;
        }
    }

    /// <summary>Moves the camera one tick, starting what falls due.</summary>
    private void Physics()
    {
        foreach (Pending due in _pending.Where(p => p.At <= Now).OrderBy(p => p.At).ToList())
        {
            _pending.Remove(due);
            switch (due.Command)
            {
                case AutotrackStep:
                    // The step was worked out at the zoom then; the zoom does not change while autotrack steps.
                    _panSpeed = 0;
                    _tiltSpeed = 0;
                    _step = (Now, due.SettledAt > Now ? due.SettledAt : Now, _pan, _tilt, due.To.Pan!.Value, due.To.Tilt!.Value);
                    break;
                case AutotrackVelocity velocity:
                    _step = null;
                    double pan = velocity.Pan;
                    double tilt = velocity.Tilt;
                    if (!_camera.CanMoveDiagonally && pan != 0 && tilt != 0)
                    {
                        // A camera that cannot move diagonally refuses the move.
                        pan = 0;
                        tilt = 0;
                    }

                    // A velocity turns the camera by an angle a second, whatever the zoom; zoomed in, that crosses more of the picture.
                    _panSpeed = Math.Sign(pan) * Snap(Math.Abs(pan)) * WideWidth * _camera.TurnShare;
                    _tiltSpeed = Math.Sign(tilt) * Snap(Math.Abs(tilt)) * WideHeight * _camera.TurnShare;
                    _velocityUntil = Now + velocity.Timeout;
                    break;
                case AutotrackPulse { Plan: var plan }:
                    // A short timed turn: a velocity for the pulse's length.
                    _step = null;
                    _panSpeed = Math.Sign(plan.Pan) * Snap(Math.Abs(plan.Pan)) * WideWidth * _camera.TurnShare;
                    _tiltSpeed = Math.Sign(plan.Tilt) * Snap(Math.Abs(plan.Tilt)) * WideHeight * _camera.TurnShare;
                    _velocityUntil = Now + plan.Length;
                    break;
                case AutotrackZoom zoom:
                    _zoomSpeed = Math.Sign(zoom.Velocity) * _camera.ZoomRate * Math.Abs(zoom.Velocity) / AutotrackFigures.ZoomVelocity;
                    _zoomUntil = Now + zoom.Length;
                    break;
                default:
                    _step = null;
                    _panSpeed = 0;
                    _tiltSpeed = 0;
                    _zoomUntil = Now;
                    break;
            }
        }

        if (Now < _zoomUntil)
        {
            _zoom = Math.Clamp(_zoom + (_zoomSpeed * Tick.TotalSeconds), 0, 1);
            _mostZoom = Math.Max(_mostZoom, _zoom);
        }

        if (_step is { } s)
        {
            double share = s.To <= s.From ? 1 : Math.Clamp((Now - s.From) / (s.To - s.From), 0, 1);
            _pan = s.FromPan + ((s.ToPan - s.FromPan) * share);
            _tilt = s.FromTilt + ((s.ToTilt - s.FromTilt) * share);
            if (share >= 1)
            {
                _step = null;
            }
        }
        else
        {
            if (Now >= _velocityUntil)
            {
                _panSpeed = 0;
                _tiltSpeed = 0;
            }

            _pan = Range.Clamp(_pan + (_panSpeed * Tick.TotalSeconds));
            _tilt = Range.Clamp(_tilt + (_tiltSpeed * Tick.TotalSeconds));
        }

        _mostTiltAway = Math.Max(_mostTiltAway, Math.Abs(_tilt) / WideHeight);
        _mostPanAway = Math.Max(_mostPanAway, Math.Abs(_pan) / WideWidth);
    }

    /// <summary>The image speed the camera really makes for a velocity: the nearest of its own steps.</summary>
    private double Snap(double velocity)
    {
        if (velocity == 0)
        {
            return 0;
        }

        return _camera.Speeds.MinBy(step => Math.Abs(step.Velocity - velocity)).ImageSpeed;
    }

    private readonly record struct Pending(DateTimeOffset At, AutotrackCommand Command, PtzPoint To, DateTimeOffset SettledAt);
}
