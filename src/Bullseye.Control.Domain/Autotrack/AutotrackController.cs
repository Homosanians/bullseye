using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;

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

    /// <summary>
    /// The longest continuous move (2026-11-23): one move, sized to its turn and the target's pace (no shorter than <see cref="PtzPulse.Shortest"/>), then
    /// nothing until it is over and the camera still. 2.5 s, so a camera whose fastest speed is a little above a walker's pace still keeps up over one move
    /// (review of PR 413); before, a 1 s move was sent again every half second.
    /// </summary>
    public static readonly TimeSpan ContinuousTimeout = TimeSpan.FromSeconds(2.5);

    /// <summary>Where on a person's box the camera aims: this share of its height down from its top.</summary>
    public const double PersonAim = 0.35;

    /// <summary>
    /// <c>autotrack.aim</c> <c>edges</c> (<see cref="EdgeFraming"/>): the safe area's margin in from each edge of the picture, as a share of the dead zone
    /// (0.075 of the picture at the default dead zone). No setting of its own (derived from the dead zone).
    /// </summary>
    public const double EdgeMarginShare = 0.5;

    /// <summary>
    /// The inner band of the safe area, a further share of the dead zone in from its margin: a move brings an edge back to it, and a continuous move stops
    /// only once the edge is inside it, so an edge on the margin does not make the camera hunt.
    /// </summary>
    public const double EdgeReleaseShare = 0.25;

    /// <summary>A box edge this near the edge of the picture is cut off there: the object goes on past it, and the edge is not its own.</summary>
    public const double EdgeTouch = 0.01;

    /// <summary>Framing by the edges: the least zoom in worth sending when the box's place in the safe area allows only a little; below it, none.</summary>
    public const double EdgeZoomLeast = 1.1;

    /// <summary>
    /// How far ahead a lost target is carried by its last velocity; past this it is held where it would be then. A target is looked for anywhere between where it
    /// was last seen and that point, so a walker who stopped behind cover is found where it stopped, and one who walked on is found ahead.
    /// </summary>
    public static readonly TimeSpan LostLead = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How far back the controller looks to tell a moving target from a standing one: inside the dead zone the camera keeps pace only when the target's box has
    /// really moved over this long (the camera's own motion taken away), not on a velocity estimate alone, which is noisy on a person standing still.
    /// </summary>
    public static readonly TimeSpan SteadyWindow = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The least wait after a step's step time before the controller acts on a sighting: a camera a little slower than its figures is still moving then, and a
    /// box from a frame mid-move is no measure of where the target is (2026-11-16, the drift fix). A larger step waits longer (<see cref="SettlePerStep"/>).
    /// </summary>
    public static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// How the settle grows with the step: <see cref="SettlePerStep"/> of the step time for each <see cref="SettleStep"/> of the picture the step turns (its
    /// larger axis), when that is more than <see cref="Settle"/>. The camera's response measurement times one step time for both axes; a tilt's own timing
    /// is not measured yet.
    /// </summary>
    public const double SettlePerStep = 0.25;

    /// <inheritdoc cref="SettlePerStep"/>
    public const double SettleStep = 0.25;

    /// <summary>
    /// The safety cap of one follow in steps and pulses (2026-11-16): the camera's planned turn from where the follow began goes no further than this many
    /// pictures at the widest zoom (heights on tilt, widths on pan) one way, unless the sighting's own box shows the target out that way. With head and body
    /// or centre aims a step only ever goes where the box is, so the cap's exception always holds and their safety rests on aiming with no lead and acting
    /// only on settled frames; the cap binds where the aim is not the box's point (edges framing toward a cut-off end). No setting of its own: nothing in the
    /// catalog fits.
    /// </summary>
    public const double MostViewsAway = 1.0;

    /// <summary>
    /// The guard (2026-11-21): the least speed, in shares of the picture a second, the box as seen must move further out at over the window
    /// (<see cref="SteadyWindow"/>) before the camera is held from stopping on it. The logged escape crept out about 0.023 a second; this is two thirds of
    /// that, so it arms with room to spare, and a box drifting slower is left to the aim. The same at every dead zone: the creep and the jitter are in the
    /// picture, not in the dead zone. No setting of its own: nothing in the catalog fits.
    /// </summary>
    public const double EscapeSpeed = 0.015;

    /// <summary>
    /// The guard: the least the box as seen must move further out over the window, as a share of the picture, whatever its speed: a little above the
    /// detector's jitter between two sightings (about 0.008), so a short window's noise never reads as moving out. Over the shortest window the guard
    /// reads (0.6 of <see cref="SteadyWindow"/>) it asks about 0.017 a second, still under a 0.02 a second creep.
    /// </summary>
    public const double BoxJitter = 0.01;

    /// <summary>A target not matched for this long is lost: the camera stops and holds, and a new track near the prediction may be taken.</summary>
    public static readonly TimeSpan MissedForLost = TimeSpan.FromSeconds(1);

    /// <summary>How near the lost target's predicted middle, as a share of the picture, a new track must be to be taken as the target.</summary>
    public const double RetakeRadius = 0.15;

    /// <summary><c>autotrack.lost_after</c>'s default: lost this long, the follow ends and the camera goes back.</summary>
    public static readonly TimeSpan LostAfter = TimeSpan.FromSeconds(10);

    /// <summary><c>autotrack.max_duration</c>'s default; zero is no limit.</summary>
    public static readonly TimeSpan MaxDuration = TimeSpan.FromSeconds(300);

    /// <summary><c>autotrack.cooldown</c>'s default: after a follow ends, the wait before a filter may start the next one (1k D13).</summary>
    public static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The height a person is zoomed to, as shares of the picture's height (<c>autotrack.zoom</c>, 1k Task 12): smaller is zoomed into,
    /// larger zoomed out of, and inside the band the zoom is left alone. Stand-in until the spike.
    /// </summary>
    public const double PersonHeightLow = 0.25;

    /// <inheritdoc cref="PersonHeightLow"/>
    public const double PersonHeightHigh = 0.5;

    /// <summary>The same band for a vehicle, which is wider than it is tall. Stand-in until the spike.</summary>
    public const double VehicleHeightLow = 0.2;

    /// <inheritdoc cref="VehicleHeightLow"/>
    public const double VehicleHeightHigh = 0.4;

    /// <summary>The zoom speed autotrack sends, as a share of the camera's continuous zoom range (the response measurement times the zoom at it).</summary>
    public const double ZoomVelocity = 0.5;

    /// <summary>How fast the zoom goes at <see cref="ZoomVelocity"/>, in shares of the zoom range a second, where it was not measured. Stand-in until the spike.</summary>
    public const double ZoomRate = 0.25;

    /// <summary>The most one zoom toward the band changes the picture's size, either way: the tracker and the aim catch up between zooms.</summary>
    public const double ZoomMostPerStep = 2;

    /// <summary>The shortest zoom sent, and the longest toward the band; a longer way is gone in several.</summary>
    public static readonly TimeSpan ZoomShortest = TimeSpan.FromMilliseconds(200);

    /// <inheritdoc cref="ZoomShortest"/>
    public static readonly TimeSpan ZoomLongest = TimeSpan.FromSeconds(1);

    /// <summary>
    /// After a zoom, how long no zoom the other way is sent (the lost target's zoom out apart): a wrong zoom speed then overshoots the band once and settles,
    /// never swings in and out.
    /// </summary>
    public static readonly TimeSpan ZoomReverseHold = TimeSpan.FromSeconds(4);

    /// <summary>The slowest and the fastest zoom speed a read-back may correct the speed to, in shares of the range a second.</summary>
    public const double ZoomRateLeast = 0.02;

    /// <inheritdoc cref="ZoomRateLeast"/>
    public const double ZoomRateMost = 4;

    /// <summary>The longest zoom out of a lost target: the whole range at <see cref="ZoomRate"/>.</summary>
    public static readonly TimeSpan ZoomOutLongest = TimeSpan.FromSeconds(4);

    /// <summary>A zoom change smaller than this share of the range is not sent: at the end of the range nothing is planned that the camera cannot do.</summary>
    public const double ZoomLeast = 0.01;

    /// <summary>
    /// How long an end of the range learnt from the camera's reads holds that way of the axis back (<see cref="PtzRangeWatch"/>): after it the camera is sent
    /// that way again, and a real end is learnt again from its next stop, so one wrong reading never takes an axis away for a whole follow (2026-11-22,
    /// Dune). A plain constant.
    /// </summary>
    public static readonly TimeSpan EndHoldLasts = TimeSpan.FromSeconds(5);

    /// <summary>The height band of a label: a person's, else a vehicle's.</summary>
    public static (double Low, double High) HeightBand(string label) =>
        label == DetectorLabels.Person ? (PersonHeightLow, PersonHeightHigh) : (VehicleHeightLow, VehicleHeightHigh);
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

    /// <summary>
    /// Steps as timed continuous pulses (<see cref="PtzPulse"/>, 2026-11-15): the camera's own steps do not turn it, or it has none. The last fallback, kept
    /// apart so it can be taken out.
    /// </summary>
    Pulses,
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

    /// <summary>Which point of the target's box the camera aims at (<c>autotrack.aim</c>); head and body unless set.</summary>
    public AutotrackAim Aim { get; init; } = AutotrackAim.HeadBody;

    public TimeSpan CommandDelay { get; init; } = AutotrackFigures.CommandDelay;

    public TimeSpan StepTime { get; init; } = AutotrackFigures.StepTime;

    /// <summary>The pan speeds, slowest first.</summary>
    public IReadOnlyList<SpeedStep> PanSpeeds { get; init; } = AutotrackFigures.SpeedSteps;

    /// <summary>The tilt speeds, slowest first, in shares of the picture's height a second.</summary>
    public IReadOnlyList<SpeedStep> TiltSpeeds { get; init; } = AutotrackFigures.SpeedSteps;

    /// <summary>False for a camera that moves on one axis at a time (<see cref="PtzCapabilities.CanMoveDiagonally"/>).</summary>
    public bool CanMoveDiagonally { get; init; } = true;

    public double Gain { get; init; } = AutotrackFigures.Gain;

    /// <summary>
    /// Zoom to keep the target's size (<c>autotrack.zoom</c>, 1k Task 12): on only where the setting is and the camera zooms continuously and says how far it is
    /// zoomed. The zoom goes by timed continuous zooms, whatever the camera's steps are (steps, pulses or continuous moves).
    /// </summary>
    public bool Zoom { get; init; }

    /// <summary>How fast the zoom goes at <see cref="AutotrackFigures.ZoomVelocity"/>, in shares of the zoom range a second (measured, else the stand-in).</summary>
    public double ZoomRate { get; init; } = AutotrackFigures.ZoomRate;

    /// <summary>
    /// The camera's zoom read follows its real zoom: it has a zoom range, and its response measurement saw the read move during a timed zoom (a measured
    /// <see cref="PtzResponse.ZoomRate"/>). Its speeds then follow the zoom whether or not <see cref="Zoom"/> is on (<see cref="AutotrackController"/>).
    /// </summary>
    public bool ZoomReadTrusted { get; init; }

    /// <summary>
    /// How much narrower the picture is at each zoom level: the camera's curve where its response measurement found one (<see cref="PtzResponse.ZoomNarrowing"/>),
    /// else the guess. The speeds at zoom and the zoom's sizes go by it.
    /// </summary>
    public NarrowingCurve Narrowing { get; init; } = NarrowingCurve.Guess;
}

/// <summary>
/// The directions of the picture the camera cannot turn any further: it sits at the end of its range there, as its reported position shows (1k Task 8). A
/// move that way would turn nothing, so the controller neither sends it nor counts it as the camera's own motion: a phantom motion would shift every box in
/// the tracker and throw the lost target's search off.
/// </summary>
public readonly record struct AxisBlocks(bool Right, bool Left, bool Up, bool Down)
{
    public static AxisBlocks None => default;

    /// <summary>True when the camera cannot turn the way of <paramref name="pan"/> (right positive).</summary>
    public bool Pan(double pan) => (pan > 0 && Right) || (pan < 0 && Left);

    /// <summary>True when the camera cannot turn the way of <paramref name="tilt"/> (up positive).</summary>
    public bool Tilt(double tilt) => (tilt > 0 && Up) || (tilt < 0 && Down);

    /// <summary>How near an end of its range, as a share of the range, a camera's axis counts as at that end (a plain constant).</summary>
    public const double EndMargin = 0.005;

    /// <summary>
    /// The directions of the picture blocked by where the camera reports it points (<paramref name="now"/>) on its absolute ranges. An axis is held at an end
    /// when it sits within <see cref="EndMargin"/> of it and has not moved since the read before (<paramref name="before"/>, null for none): a pan that turns all
    /// the way round passes its seam instead, so it changes between reads. The person's axis corrections (<paramref name="axes"/>) turn the camera's axes into
    /// the picture's: with the axes swapped, the camera's pan moves the picture up and down.
    /// </summary>
    public static AxisBlocks At(PtzPoint now, PtzPoint? before, PtzSpan pan, PtzSpan tilt, PtzAxes axes)
    {
        return Of(End(now.Pan, before?.Pan, pan), End(now.Tilt, before?.Tilt, tilt), axes);
    }

    /// <summary>The directions of the picture blocked by the camera's pan and tilt held at an end (1 its top, -1 its bottom, 0 none), through the person's axis corrections.</summary>
    public static AxisBlocks Of(int panEnd, int tiltEnd, PtzAxes axes)
    {
        if (panEnd == 0 && tiltEnd == 0)
        {
            return None;
        }

        bool Blocked(double right, double up)
        {
            (double cameraPan, double cameraTilt) = axes.Apply(right, up);
            return (cameraPan != 0 && Math.Sign(cameraPan) == panEnd) || (cameraTilt != 0 && Math.Sign(cameraTilt) == tiltEnd);
        }

        return new AxisBlocks(Blocked(1, 0), Blocked(-1, 0), Blocked(0, 1), Blocked(0, -1));
    }

    /// <summary>1 at the top of the range, -1 at its bottom, 0 elsewhere or when the axis moved since the read before.</summary>
    public static int End(double? at, double? before, PtzSpan span)
    {
        if (at is not { } value || span.Width <= 0)
        {
            return 0;
        }

        double margin = span.Width * EndMargin;
        if (before is { } then && Math.Abs(value - then) > margin)
        {
            return 0;
        }

        return value >= span.Max - margin ? 1 : value <= span.Min + margin ? -1 : 0;
    }
}

/// <summary>
/// How far the camera can still turn each way of the picture before the end of its range, in shares of the widest picture (1k Task 8): the motion planned for
/// a move is never more than this, as the camera stops at the end whatever it was sent. Unknown is no limit.
/// </summary>
public readonly record struct AxisRoom(double Right, double Left, double Up, double Down)
{
    public static AxisRoom None { get; } = new(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity);

    /// <summary>The room the way of <paramref name="pan"/> (right positive).</summary>
    public double Pan(double pan) => pan >= 0 ? Right : Left;

    /// <summary>The room the way of <paramref name="tilt"/> (up positive).</summary>
    public double Tilt(double tilt) => tilt >= 0 ? Up : Down;

    /// <summary>
    /// The room from where the camera points (<paramref name="now"/>) on its absolute ranges. A camera axis spans <paramref name="panShare"/> (or
    /// <paramref name="tiltShare"/>) of its range across the widest picture (<c>ptz.view_*_share</c>); the person's axis corrections (<paramref name="axes"/>)
    /// say which picture way each camera axis turns. Only an axis whose range is known to end (<paramref name="panEnds"/>, <paramref name="tiltEnds"/>: a read
    /// showed it held at an end) has room: a pan that turns all the way round goes on past its seam. Zoomed in, the picture is narrower and the room in it
    /// larger: the widest picture's is the smaller, safe figure.
    /// </summary>
    public static AxisRoom At(PtzPoint now, PtzSpan pan, PtzSpan tilt, double panShare, double tiltShare, PtzAxes axes, bool panEnds, bool tiltEnds)
    {
        double Room(double right, double up)
        {
            (double cameraPan, double cameraTilt) = axes.Apply(right, up);
            if (cameraPan != 0)
            {
                return !panEnds || now.Pan is not { } at || pan.Width <= 0 || panShare <= 0
                    ? double.PositiveInfinity
                    : Math.Max(0, cameraPan > 0 ? pan.Max - at : at - pan.Min) / (panShare * pan.Width);
            }

            return !tiltEnds || now.Tilt is not { } atTilt || tilt.Width <= 0 || tiltShare <= 0
                ? double.PositiveInfinity
                : Math.Max(0, cameraTilt > 0 ? tilt.Max - atTilt : atTilt - tilt.Min) / (tiltShare * tilt.Width);
        }

        return new AxisRoom(Room(1, 0), Room(-1, 0), Room(0, 1), Room(0, -1));
    }
}

/// <summary>
/// When a read of the camera's position was taken: <paramref name="Sent"/> the command it follows went out, <paramref name="Read"/> the position came back,
/// and <paramref name="Delay"/> the camera's command delay (from a command to its first motion).
/// </summary>
public readonly record struct PtzReadTimes(DateTimeOffset Sent, DateTimeOffset Read, TimeSpan Delay);

/// <summary>An end of the range a read just learnt: the camera's axis (<c>pan</c> or <c>tilt</c>), its end (1 the top, -1 the bottom) and the position read.</summary>
public sealed record PtzEndLearnt(string Axis, int End, double At);

/// <summary>
/// What the camera's reported positions say of the ends of its range (1k Task 8), read after each command: the directions it is held at an end
/// (<see cref="Blocked"/>), and how far it can still turn each way (<see cref="Room"/>). An axis has room only once a read showed it held at one of its ends:
/// until then it may be a pan that turns all the way round, which passes its seam instead, and must not be held back near it.
/// </summary>
/// <remarks>
/// 2026-11-22 (Dune, pan never moved): an end is learnt only from a real stop. The axis was asked that way, without a break, for longer than the command
/// delay, and two reads taken after it, a delay apart, show it still at the end. A read right after a command shows the camera before it has started, which
/// is no stop. A pan seen crossing its seam turns all the way round (<see cref="PanWraps"/>) and never has an end. A held end lets go after
/// <see cref="AutotrackFigures.EndHoldLasts"/>, so a wrong one cannot take an axis away for the rest of the follow.
/// </remarks>
public sealed class PtzRangeWatch
{
    /// <summary>How near each end, as a share of the range, a read counts as at the seam for <see cref="Crossed"/>.</summary>
    private const double SeamShare = 0.1;

    private PtzPoint? _last;
    private PtzAxes _axes = PtzAxes.None;
    private (PtzSpan Pan, PtzSpan Tilt) _spans;
    private (double Pan, double Tilt) _shares;
    private readonly AxisWatch _pan = new();
    private readonly AxisWatch _tilt = new();

    public AxisBlocks Blocked { get; private set; }

    public AxisRoom Room { get; private set; } = AxisRoom.None;

    /// <summary>The camera's pan was seen crossing its seam (an earlier follow's reads count too, <see cref="KnowPanWraps"/>): it turns all the way round.</summary>
    public bool PanWraps { get; private set; }

    /// <summary>The camera's pan is known to turn all the way round (seen by an earlier follow): no pan end is learnt. Called before the follow's first read.</summary>
    public void KnowPanWraps()
    {
        PanWraps = true;
        _pan.Forget();
        Blocked = AxisBlocks.Of(_pan.Held, _tilt.Held, _axes);
    }

    /// <summary>Lets go of a held end that has held for <see cref="AutotrackFigures.EndHoldLasts"/>; the caller checks before each decision, as a held axis sends no command and so no read.</summary>
    public void Expire(DateTimeOffset now)
    {
        if (_pan.Expire(now) | _tilt.Expire(now))
        {
            Blocked = AxisBlocks.Of(_pan.Held, _tilt.Held, _axes);
            if (_last is { } last)
            {
                Room = AxisRoom.At(last, _spans.Pan, _spans.Tilt, _shares.Pan, _shares.Tilt, _axes, _pan.Ends, _tilt.Ends);
            }
        }
    }

    /// <summary>The way of the picture a command asked the camera to turn (right and up positive, 0 for an axis left alone): a step's offset, a pulse's or a continuous move's speeds, nothing for a stop.</summary>
    public static (double Right, double Up) Asked(AutotrackCommand? command) => command switch
    {
        AutotrackStep step => (step.X - 0.5, 0.5 - step.Y),
        AutotrackPulse pulse => (pulse.Plan.Pan, pulse.Plan.Tilt),
        AutotrackVelocity velocity => (velocity.Pan, velocity.Tilt),
        _ => (0, 0),
    };

    /// <summary>
    /// One read: where the camera points on its ranges, with the person's axis corrections, the view shares in use (<c>ptz.view_*_share</c>), the way the
    /// command just sent asked it to turn (<paramref name="asked"/>, the picture's right and up) and when it was sent and read (<paramref name="times"/>).
    /// The end this read learnt, for the log, or null.
    /// </summary>
    /// <remarks>
    /// An axis is taken as held at an end only when it was asked that way and did not go: an axis left alone does not change either, and a pan resting at its
    /// seam during tilt-only steps is no end. Once held, it stays held while it stays at that end, whatever the commands after ask of the other axis, until
    /// <see cref="Expire"/> lets it go.
    /// </remarks>
    public PtzEndLearnt? Read(PtzPoint now, PtzSpan pan, PtzSpan tilt, PtzAxes axes, double panShare, double tiltShare, (double Right, double Up) asked, PtzReadTimes times)
    {
        _axes = axes;
        _spans = (pan, tilt);
        _shares = (panShare, tiltShare);
        (double cameraPan, double cameraTilt) = axes.Apply(asked.Right, asked.Up);
        if (!PanWraps && Crossed(_last?.Pan, now.Pan, pan))
        {
            PanWraps = true;
            _pan.Forget();
        }

        int panLearnt = PanWraps ? 0 : _pan.Read(now.Pan, pan, cameraPan, times);
        int tiltLearnt = _tilt.Read(now.Tilt, tilt, cameraTilt, times);
        _pan.Expire(times.Read);
        _tilt.Expire(times.Read);
        Blocked = AxisBlocks.Of(_pan.Held, _tilt.Held, axes);
        Room = AxisRoom.At(now, pan, tilt, panShare, tiltShare, axes, _pan.Ends, _tilt.Ends);
        _last = now;
        return panLearnt != 0 ? new PtzEndLearnt("pan", panLearnt, now.Pan!.Value)
            : tiltLearnt != 0 ? new PtzEndLearnt("tilt", tiltLearnt, now.Tilt!.Value)
            : null;
    }

    /// <summary>
    /// The pan went from near one end of the generic -1..1 space to near the other between two reads: it passed its seam, which only a pan that turns all the
    /// way round does (ONVIF says nothing of an endless pan, so the reads tell).
    /// </summary>
    private static bool Crossed(double? before, double? now, PtzSpan span)
    {
        if (before is not { } from || now is not { } to || Math.Abs(span.Min + 1) > 1e-6 || Math.Abs(span.Max - 1) > 1e-6)
        {
            return false;
        }

        double near = span.Width * SeamShare;
        return (from >= span.Max - near && to <= span.Min + near) || (from <= span.Min + near && to >= span.Max - near);
    }

    /// <summary>One axis of the camera: the run of commands asking it one way, the read it is watched from, and the end it is held at.</summary>
    private sealed class AxisWatch
    {
        private int _sign;
        private DateTimeOffset _since;
        private double? _anchor;
        private DateTimeOffset _anchorAt;
        private DateTimeOffset _heldAt;

        /// <summary>A read showed this axis has ends: its room near them is what is left.</summary>
        public bool Ends { get; private set; }

        /// <summary>The end it is held at: 1 its top, -1 its bottom, 0 none.</summary>
        public int Held { get; private set; }

        public void Forget()
        {
            Ends = false;
            Held = 0;
            _anchor = null;
        }

        /// <summary>Lets go of an end held for <see cref="AutotrackFigures.EndHoldLasts"/>; true when it did.</summary>
        public bool Expire(DateTimeOffset now)
        {
            if (Held == 0 || now - _heldAt < AutotrackFigures.EndHoldLasts)
            {
                return false;
            }

            // Let go, its room with it: a wrong end would otherwise clamp every step that way to nothing, and an endless pan near its seam would never cross
            // it to show it wraps. A new run of commands that way, a delay long and still at the end, is what learns it again.
            Held = 0;
            Ends = false;
            _sign = 0;
            _anchor = null;
            return true;
        }

        /// <summary>One read of the axis at <paramref name="at"/>, asked <paramref name="asked"/> (the camera's own way); the end it learnt now, or 0.</summary>
        public int Read(double? at, PtzSpan span, double asked, PtzReadTimes times)
        {
            int sign = Math.Sign(asked);
            if (sign != _sign)
            {
                // A new run of commands: the camera was not asked this way before it was sent.
                _sign = sign;
                _since = times.Sent;
                _anchor = null;
            }

            int end = AxisBlocks.End(at, null, span);
            if (Held != 0 && end != Held)
            {
                // It left the end it was held at.
                Held = 0;
            }

            if (sign == 0 || end != sign || at is not { } value)
            {
                _anchor = null;
                return 0;
            }

            if (times.Read < _since + times.Delay)
            {
                // Asked that way for less than the delay: the camera may not have started yet.
                return 0;
            }

            if (_anchor is not { } anchor || Math.Abs(value - anchor) > span.Width * AxisBlocks.EndMargin)
            {
                _anchor = value;
                _anchorAt = times.Read;
                return 0;
            }

            if (times.Read - _anchorAt < times.Delay)
            {
                return 0;
            }

            // Asked this way throughout, a delay and more past its start, and still at the end: a real stop.
            Ends = true;
            int learnt = Held == sign ? 0 : sign;
            Held = sign;
            _heldAt = times.Read;
            _anchor = null;
            return learnt;
        }
    }
}

/// <summary>A move the controller asks for.</summary>
public abstract record AutotrackCommand;

/// <summary>
/// Why the controller sent a move, for the log (2026-11-16): the mode, the point aimed at and the target's box (shares of the picture), the target's velocity
/// used (right and up positive, shares a second; zero in steps and pulses, which lead by none), the image motion planned (shares of the picture, right and up
/// positive), and whether the safety cap held an axis back (<see cref="AutotrackFigures.MostViewsAway"/>).
/// </summary>
public sealed record AutotrackPlan(
    AutotrackMoveKind Mode, double AimX, double AimY, PictureBox Box, double PaceRight, double PaceUp, double PlannedRight, double PlannedUp, bool Capped);

/// <summary>
/// A move by an amount: the point of the picture (0..1 from the top left) to bring to the middle, as a click to move. The service sends it through
/// <see cref="PtzStepChoice"/> with the camera's <c>ptz.move_mode</c>.
/// </summary>
public sealed record AutotrackStep(double X, double Y) : AutotrackCommand;

/// <summary>A step as a pulse (<see cref="AutotrackMoveKind.Pulses"/>): the plan sent as it is, so the camera's own motion recorded is the pulse as it runs.</summary>
public sealed record AutotrackPulse(PtzPulsePlan Plan) : AutotrackCommand;

/// <summary>A continuous move: pan right and tilt up positive, each one of the camera's speed steps, running for <paramref name="Timeout"/> unless sent again.</summary>
public sealed record AutotrackVelocity(double Pan, double Tilt, TimeSpan Timeout) : AutotrackCommand;

/// <summary>
/// A timed zoom (1k Task 12): <paramref name="Velocity"/> a share of the camera's continuous zoom range (in positive), for <paramref name="Length"/>, then
/// the zoom stops. Sent only while the camera is otherwise still.
/// </summary>
public sealed record AutotrackZoom(double Velocity, TimeSpan Length) : AutotrackCommand;

/// <summary>Stop the continuous move under way.</summary>
public sealed record AutotrackStop : AutotrackCommand
{
    public static AutotrackStop Instance { get; } = new();
}

/// <summary>
/// The controller of one follow (1k D7): turns the target's offset from the middle of the picture into moves. It aims at where the target will be when the
/// command takes effect: its last sighting carried forward by its age plus the camera's command delay, with the camera's own motion taken away.
/// <list type="bullet">
/// <item><b>Steps</b> (and pulses): outside the dead zone, one step to the box's aim point as seen, with no lead by the tracker's velocity (2026-11-16: the
/// AI host shifts its boxes by the motion planned, so on a camera that turns less than planned that velocity is a phantom against the turn), the axes inside
/// it left alone. No new step until the step time has passed, and no frame taken before the camera settled (<see cref="AutotrackFigures.Settle"/> after it,
/// longer for a large step) is acted on: it shows the picture mid-move. One follow's steps go no further than
/// <see cref="AutotrackFigures.MostViewsAway"/> pictures from where it began unless the box is seen out that way.</item>
/// <item><b>Continuous:</b> the image speed asked is the gain times the predicted offset plus the target's own (compensated) velocity, the derivative term:
/// the camera keeps pace with the target and closes the gap. It is clamped to the camera's range and snapped to its nearest speed step, and sent as one
/// timed move sized to its turn and the target's pace (another recorder's predicted displacement, <see cref="Plan"/>; <see cref="AutotrackFigures.ContinuousTimeout"/>
/// at most). Settle before the next move (2026-11-23, Dune: velocity commands 0.65 to 1.2 s apart reversed each other on boxes 1.8 s old shifted by the
/// turn planned, not the turn made): nothing more is sent until the move is over and the camera still, no box from a frame taken before then is aimed on
/// (so no box is shifted for a turn), and the target's pace, the lead, is read only from frames taken since, once they span most of
/// <see cref="AutotrackFigures.SteadyWindow"/> (before the follow's first move, the tracker's own, as the camera has not turned). Inside the dead zone the
/// camera only keeps pace with a target that moves at least its slowest speed. A camera that moves one axis at a time gets the larger axis only.</item>
/// <item><b>Zoom</b> (<see cref="AutotrackTuning.Zoom"/>, 1k Task 12): only while the target is inside the dead zone and the camera is otherwise still, a timed
/// zoom brings the target's height into its band (<see cref="AutotrackFigures.HeightBand"/>); a lost target is zoomed out of fully, before the camera goes
/// back.</item>
/// <item><b>Speeds at zoom:</b> zoomed in, the camera's speeds turn the picture faster by the narrowing (<see cref="AutotrackTuning.Narrowing"/>), with zoom on
/// or off, where the zoom read is trusted and the curve was measured (<see cref="Scaled"/>).</item>
/// <item><b>The guard</b> (2026-11-21), every mode: a box seen out (the aim's own test) and moving out is never stopped on, stepped short of or zoomed on,
/// whatever the aim predicts (the aim carries the box by the motion planned, which a camera turning far slower than its speeds never makes). A continuous
/// move chases the seen box only once the frames compared show the turn toward it; on older frames it creeps (2026-11-22).</item>
/// </list>
/// Pure: the caller gives the time.
/// </summary>
public sealed class AutotrackController
{
    private AutotrackTuning _tuning;
    private readonly List<ImageMotion> _own = [];
    private readonly Queue<TargetSighting> _recent = new();

    /// <summary>When the last move is over: its step time for a step, the end of its turn for a pulse or a continuous move.</summary>
    private DateTimeOffset? _stepDone;

    /// <summary>How long after <see cref="_stepDone"/> a sighting is still taken as mid-move (<see cref="AutotrackFigures.Settle"/>, longer for a large step).</summary>
    private TimeSpan _settle;

    /// <summary>How far steps and pulses sent the camera since the follow began, in pictures at the widest zoom (right and up positive).</summary>
    private (double Pan, double Tilt) _turned;

    private (double Pan, double Tilt)? _sent;
    private DateTimeOffset _sentAt;

    /// <summary>When the camera is still after the last stop: the stop takes the command delay to reach it.</summary>
    private DateTimeOffset? _stillFrom;

    /// <summary>What the controller knows of the zoom (1k Task 12), kept and put back with the rest on <see cref="Revert"/>.</summary>
    private ZoomState _zoom;

    /// <summary>The matched sightings of the last <see cref="AutotrackFigures.SteadyWindow"/>, as seen: whether the box is moving out (<see cref="_escaping"/>).</summary>
    private readonly Queue<TargetSighting> _seen = new();

    /// <summary>On each axis, the box as seen is out and moving out (<see cref="Escaping"/>): the camera does not stop that way, whatever the aim says.</summary>
    private (bool Pan, bool Tilt) _escaping;

    /// <summary>The point the guard turns toward on an escaping axis: the seen box's aim point, or framing by the edges, the seen box's framing point.</summary>
    private (double X, double Y) _seenPoint;

    /// <summary>
    /// On each axis the guard is armed on, whether the camera was planned to turn toward the box between the frames it compared. Continuous moves chase the
    /// seen box only then. Before it (frames older than the turn's first effect, as with a long pipeline) the aim, the box carried by the motion planned since
    /// its frame, decides, and where it asks for nothing the camera creeps toward the box at the slowest speed instead of stopping (2026-11-22, Dune: the
    /// chase on 1.7 s old frames ran the camera past the person and swung it back).
    /// </summary>
    private (bool Pan, bool Tilt) _turnSeen;

    public AutotrackController(AutotrackTuning tuning)
    {
        ArgumentNullException.ThrowIfNull(tuning);
        _tuning = tuning;
        _zoom = new ZoomState { Rate = tuning.ZoomRate };
    }

    /// <summary>
    /// The zoom's state: the last zoom's end, direction and what it should reach (for the read-back), the speed the zooms are timed by (corrected by the
    /// read-backs), whether the camera's zoom read has been seen to change, and whether it was seen not to follow a zoom.
    /// </summary>
    private record struct ZoomState(
        DateTimeOffset? Done,
        int Sign,
        (double From, double Expected, TimeSpan Length)? Pending,
        double Rate,
        double? LastRead,
        bool Seen,
        bool Frozen);

    /// <summary>The tuning the controller moves by.</summary>
    public AutotrackTuning Tuning => _tuning;

    /// <summary>
    /// Another tuning from the next command on, its own motion kept: a follow whose first step fell back to pulses (the camera's steps were seen not to turn
    /// it) goes on with pulses.
    /// </summary>
    public void Retune(AutotrackTuning tuning)
    {
        ArgumentNullException.ThrowIfNull(tuning);
        _tuning = tuning;
    }

    /// <summary>The camera's own motion the controller has commanded (steps and continuous moves), for the prediction, the lost target's search and the tracker's shift.</summary>
    public IReadOnlyList<ImageMotion> OwnMotion => _own;

    /// <summary>The directions the camera cannot turn now (the end of its range); the caller sets them from the camera's reported position.</summary>
    public AxisBlocks Blocked { get; set; }

    /// <summary>How far the camera can still turn each way; a step goes no further and the motion planned for a move is no more (set from its reported position).</summary>
    public AxisRoom Room { get; set; } = AxisRoom.None;

    /// <summary>
    /// How far the camera is zoomed, a share of its zoom range (0 the widest), or null where it does not say: set from the camera's reported position
    /// (<see cref="ReadZoom"/>), and moved by what a zoom the controller sends should do until the next read.
    /// </summary>
    public double? ZoomLevel { get; set; }

    /// <summary>The zoom speed the zooms are timed by now, in shares of the range a second: the tuning's, corrected by what the reads showed a zoom did.</summary>
    public double ZoomRate => _zoom.Rate;

    /// <summary>
    /// A read of how far the camera is zoomed (null: the read said nothing of the zoom, which changes nothing). <paramref name="settled"/>: taken once the zoom
    /// last sent is over, so it tells what that zoom did: the zoom speed is corrected from it (away from the ends of the range, where the camera stops by
    /// itself), and a zoom that left the read unchanged marks the read as not following the zoom, after which nothing is zoomed. The speeds are scaled by the
    /// zoom only where its read is trusted (<see cref="Scaled"/>).
    /// </summary>
    public void ReadZoom(double? level, bool settled)
    {
        if (level is not { } read)
        {
            return;
        }

        if (_zoom.LastRead is { } before && Math.Abs(read - before) > AutotrackFigures.ZoomLeast / 2)
        {
            _zoom.Seen = true;
        }

        _zoom.LastRead = read;
        if (settled && _zoom.Pending is { } pending)
        {
            _zoom.Pending = null;
            double moved = read - pending.From;
            bool atEnd = read <= AutotrackFigures.ZoomLeast || read >= 1 - AutotrackFigures.ZoomLeast;
            if (!atEnd && Math.Abs(moved) < AutotrackFigures.ZoomLeast / 2)
            {
                _zoom.Frozen = true;
            }
            else if (!atEnd && Math.Sign(moved) == Math.Sign(pending.Expected) && pending.Length > TimeSpan.Zero)
            {
                _zoom.Rate = Math.Clamp(Math.Abs(moved) / pending.Length.TotalSeconds, AutotrackFigures.ZoomRateLeast, AutotrackFigures.ZoomRateMost);
            }
        }

        ZoomLevel = read;
    }

    /// <summary>
    /// The zoom under way was cut short at <paramref name="at"/> (a person's command or our own stopped it): its own motion ends there, and nothing is
    /// learnt from it. The caller reads the zoom again.
    /// </summary>
    public void CutZoom(DateTimeOffset at)
    {
        for (int i = 0; i < _own.Count; i++)
        {
            if (_own[i].Scale != 0 && _own[i].To > at)
            {
                _own[i] = _own[i] with { To = at > _own[i].From ? at : _own[i].From };
            }
        }

        _own.RemoveAll(stretch => stretch.To <= stretch.From);
        _zoom.Pending = null;
        _zoom.Done = at;
    }

    /// <summary>Why the last move was sent (the aim, the box, the velocity used, the motion planned), for the log; null when the last call sent no pan or tilt.</summary>
    public AutotrackPlan? LastPlan { get; private set; }

    /// <summary>
    /// How far steps and pulses sent the camera from where the follow began, in pictures at the widest zoom, pan right and tilt up positive: an angle, the sum of
    /// each step's planned turn taken back to the widest zoom by the measured curve (unmeasured, as the picture's shares). Planned, not measured: a camera that
    /// turns less than planned is sent no further than this, which is what the safety cap needs.
    /// </summary>
    public (double Pan, double Tilt) Turned => _turned;

    /// <summary>
    /// The guard (2026-11-21), in every mode: on each axis, whether the box as seen (no lead, no carry by the motion planned) is out and has moved further out
    /// since the oldest sighting of the last <see cref="AutotrackFigures.SteadyWindow"/>, by at least <see cref="AutotrackFigures.BoxJitter"/> and at
    /// <see cref="AutotrackFigures.EscapeSpeed"/> at least. Out is the aim's own test on the seen box: head and body or centre, its point outside the dead zone;
    /// edges, an edge outside the safe area (<see cref="EdgeFraming"/>), measured by that edge (by the other one where it is cut off at the picture's end).
    /// The camera is then neither stopped that way nor zoomed, and turns toward the seen point (<see cref="_seenPoint"/>), whatever the aim predicts. Only
    /// matched sightings, of the same track, spanning most of the window (as <see cref="Moved"/> asks), count. A predicted (coasted) box is the tracker's,
    /// shifted by the motion planned: it is skipped and the last reading kept, so one missed frame does not drop the guard. A lost target (and
    /// <see cref="Hold"/>, and another track) clears the window: a track found again is not compared with where it was before.
    /// </summary>
    private (bool Pan, bool Tilt) Escaping(TargetSighting target)
    {
        if (target.Matched)
        {
            _turnSeen = (false, false);
        }

        if (target.Lost)
        {
            _seen.Clear();
            return (false, false);
        }

        if (!target.Matched)
        {
            return _escaping;
        }

        if (_seen.Count > 0 && _seen.Peek().TrackId != target.TrackId)
        {
            _seen.Clear();
        }

        _seen.Enqueue(target);
        while (target.At - _seen.Peek().At > AutotrackFigures.SteadyWindow)
        {
            _seen.Dequeue();
        }

        DropUnsettled(_seen);

        TargetSighting then = _seen.Peek();
        double span = (target.At - then.At).TotalSeconds;
        if (span < AutotrackFigures.SteadyWindow.TotalSeconds * 0.6)
        {
            return (false, false);
        }

        bool Arms(double outward) => outward >= AutotrackFigures.BoxJitter && outward / span >= AutotrackFigures.EscapeSpeed;

        // Whether the camera was planned to turn toward the box between the two frames: only then does the box moving out show the turn falling short.
        (double ownPan, double ownTilt) = MotionPredictor.OwnShift(then.At, target.At, _own);
        bool PanTurning(double right) => right != 0 && Math.Sign(ownPan) == Math.Sign(right);
        bool TiltTurning(double down) => down != 0 && Math.Sign(-ownTilt) == Math.Sign(down);
        if (_tuning.Aim == AutotrackAim.Edges)
        {
            PictureBox box = target.Box;
            AimPoint seen = EdgeFraming.Aim(target, (box.Left, box.Top, box.Left + box.Width, box.Top + box.Height), _tuning.DeadZone);
            _seenPoint = (seen.X, seen.Y);
            bool panOut = seen.PanOut && Arms(EdgeOutward(then.Box.Left, then.Box.Width, box.Left, box.Width, seen.X - 0.5));
            bool tiltOut = seen.TiltOut && Arms(EdgeOutward(then.Box.Top, then.Box.Height, box.Top, box.Height, seen.Y - 0.5));
            _turnSeen = (panOut && PanTurning(seen.X - 0.5), tiltOut && TiltTurning(seen.Y - 0.5));
            return (panOut, tiltOut);
        }

        (double x0, double y0) = MotionPredictor.Aim(then, _tuning.Aim);
        (double x1, double y1) = MotionPredictor.Aim(target, _tuning.Aim);
        _seenPoint = (x1, y1);
        double right = x1 - 0.5;
        double down = y1 - 0.5;
        bool pan = Math.Abs(right) > _tuning.DeadZone && Arms(Math.Sign(right) * (x1 - x0));
        bool tilt = Math.Abs(down) > _tuning.DeadZone && Arms(Math.Sign(down) * (y1 - y0));
        _turnSeen = (pan && PanTurning(right), tilt && TiltTurning(down));
        return (pan, tilt);
    }

    /// <summary>
    /// How far a box's edge on the side of <paramref name="shift"/> (positive toward the high end: the right or the bottom) moved that way, from a box starting
    /// at <paramref name="low0"/> of size <paramref name="size0"/> to one at <paramref name="low1"/> of <paramref name="size1"/>; an edge cut off at the
    /// picture's end does not move, so the other edge is measured instead.
    /// </summary>
    private static double EdgeOutward(double low0, double size0, double low1, double size1, double shift)
    {
        double high0 = low0 + size0;
        double high1 = low1 + size1;
        bool highCut = high1 >= 1 - AutotrackFigures.EdgeTouch;
        bool lowCut = low1 <= AutotrackFigures.EdgeTouch;
        return shift > 0
            ? (highCut ? low1 - low0 : high1 - high0)
            : (lowCut ? high0 - high1 : low0 - low1);
    }

    /// <summary>
    /// A velocity on an axis the box is escaping on (<see cref="Escaping"/>): kept when it turns toward the box as seen (<paramref name="seen"/>, its offset);
    /// else the move the seen offset asks, and no less than the slowest speed that way.
    /// </summary>
    private double Toward(double velocity, double seen, double pace, double? moved, IReadOnlyList<SpeedStep> steps)
    {
        if (Math.Sign(velocity) == Math.Sign(seen) || steps.Count == 0)
        {
            return velocity;
        }

        double asked = Axis(seen, true, pace, moved, steps);
        return Math.Sign(asked) == Math.Sign(seen) ? asked : Math.Sign(seen) * steps.MinBy(step => step.ImageSpeed).Velocity;
    }

    /// <summary>
    /// A velocity on an axis the box is escaping on in frames older than the turn toward it (<see cref="_turnSeen"/>): the aim's, when it asks for a move,
    /// even one away from the box as seen; else the slowest speed toward the box, so the camera is not stopped on a box moving out before its turn could
    /// show. Keeping an aim that points away from the box while the frames are stale is on purpose: the aim has the turn already sent taken away, the stale
    /// box has not, and turning toward it is the Dune swing (2026-11-22).
    /// </summary>
    private static double Creep(double velocity, double seen, IReadOnlyList<SpeedStep> steps) =>
        velocity != 0 || steps.Count == 0 ? velocity : Math.Sign(seen) * steps.MinBy(step => step.ImageSpeed).Velocity;

    /// <summary>The move for a fresh sighting of the target at <paramref name="now"/>, or null when the camera should carry on as it is.</summary>
    public AutotrackCommand? Next(TargetSighting target, DateTimeOffset now)
    {
        Save();
        LastPlan = null;
        ArgumentNullException.ThrowIfNull(target);
        if (_tuning.Mode == AutotrackMoveKind.Continuous && !Settled(now, target.At))
        {
            // Settle before the next move (2026-11-23, Dune): while a move runs, and for a box from a frame taken before it was over and the camera
            // still, nothing is sent. The request is dropped, not kept: the first box from after the move decides on its own.
            return null;
        }

        _escaping = Escaping(target);
        if (!target.Matched)
        {
            // A box the tracker only predicted says nothing new of the target (2026-11-22, Dune: a tilt 1 on one): the camera carries on as it is. The
            // follow passes only matched boxes; this is the controller's own defence.
            return null;
        }

        if (_freshFrom is { } fresh && target.At < fresh)
        {
            // A box from before a late or failed command's answer, less one command delay (AnsweredLate): the camera may have moved on it since.
            return null;
        }

        return _tuning.Mode == AutotrackMoveKind.Continuous ? NextVelocity(target, now) : NextStep(target, now);
    }

    /// <summary>
    /// The last command failed or was answered late, at <paramref name="answered"/> (later than one command delay after it was decided): the next decision
    /// is made on no box taken earlier than one command delay before the answer (2026-11-22, Dune: a tilt down the camera did not answer went out 2.5 s
    /// late, and the decision after it would have stood on a box as old). The PR 379 guard (frames older than the turn) acts only on an axis the box is
    /// escaping on; the logged tilt came from the aim, so this gate stands on its own, as a step's settle does (<see cref="NextStep"/>). A continuous move
    /// just sent and answered late runs its delay and length from the answer, and the next move waits for that end (2026-11-23).
    /// </summary>
    public void AnsweredLate(DateTimeOffset answered)
    {
        DateTimeOffset fresh = answered - _tuning.CommandDelay;
        _freshFrom = _freshFrom is { } earlier && earlier > fresh ? earlier : fresh;
        if (_tuning.Mode == AutotrackMoveKind.Continuous && _saved is not null && _sent is not null && _stepDone is { } done)
        {
            // The continuous move just sent was taken late: it runs its delay and length from the answer, and the next waits for that.
            DateTimeOffset end = answered + (done - _sentAt);
            _stepDone = end > done ? end : done;
        }
    }

    private DateTimeOffset? _freshFrom;

    /// <summary>
    /// The target is lost: the camera stops and holds. A stop for a continuous move under way; then, with zoom on, a zoom out to the widest (in one or more
    /// zooms), so the lost target is looked for in the widest picture and the camera goes back zoomed out; else nothing.
    /// </summary>
    public AutotrackCommand? Hold(DateTimeOffset now)
    {
        Save();
        LastPlan = null;
        _seen.Clear();
        _escaping = (false, false);
        if (Moving(now))
        {
            return Stop(now);
        }

        if (!_tuning.Zoom || ZoomLevel is not { } level || !Still(now, now) || level < AutotrackFigures.ZoomLeast)
        {
            return null;
        }

        if (!_zoom.Seen)
        {
            // The zoom read was never seen to change, so it is not counted on: the whole range out, and no growth planned that may not be.
            _zoom = _zoom with { Done = now + _tuning.CommandDelay + AutotrackFigures.ZoomOutLongest, Sign = -1, Pending = null };
            ZoomLevel = 0;
            return new AutotrackZoom(-AutotrackFigures.ZoomVelocity, AutotrackFigures.ZoomOutLongest);
        }

        return ZoomTo(level, 0, AutotrackFigures.ZoomOutLongest, now);
    }

    /// <summary>
    /// The camera is otherwise still at <paramref name="now"/>, and a sighting at <paramref name="seen"/> shows it still: no step or zoom under way, and the
    /// last stop has reached it.
    /// </summary>
    private bool Still(DateTimeOffset now, DateTimeOffset seen) =>
        !Zooming(now, seen)
        && (_stepDone is not { } stepped || (now >= stepped && seen >= stepped))
        && (_stillFrom is not { } still || (now >= still && seen >= still));

    /// <summary>
    /// Every mode's settle: the last move is over at <paramref name="now"/> (a step's step time, a pulse's or a continuous move's end), and a sighting taken at
    /// <paramref name="seen"/> was taken once the camera was still again, the settle after it (<see cref="_settle"/>). A box from before shows the picture
    /// mid-move, or older than the move: it is no measure of where the target is now.
    /// </summary>
    private bool Settled(DateTimeOffset now, DateTimeOffset seen) => _stepDone is not { } done || (now >= done && seen >= done + _settle);

    /// <summary>In continuous mode, the earliest frame the windows of sightings (<see cref="_seen"/>, <see cref="_recent"/>) keep: the camera still since.</summary>
    private DateTimeOffset StillSince =>
        _tuning.Mode == AutotrackMoveKind.Continuous && _stepDone is { } done ? done + _settle : DateTimeOffset.MinValue;

    /// <summary>Drops the sightings taken before the camera was last still (<see cref="StillSince"/>): a pace or a guard read across a move reads the turn.</summary>
    private void DropUnsettled(Queue<TargetSighting> window)
    {
        DateTimeOffset since = StillSince;
        while (window.Count > 1 && window.Peek().At < since)
        {
            window.Dequeue();
        }
    }

    /// <summary>
    /// The command the last <see cref="Next"/> or <see cref="Hold"/> asked for never reached the camera: the controller forgets it, its own motion included, as if
    /// it had not been asked (a refused step is no step to wait for, and no motion to take away from the target).
    /// </summary>
    public void Revert()
    {
        if (_saved is not { } saved)
        {
            return;
        }

        _own.Clear();
        _own.AddRange(saved.Own);
        _stepDone = saved.StepDone;
        _sent = saved.Sent;
        _sentAt = saved.SentAt;
        _stillFrom = saved.StillFrom;
        _zoom = saved.Zoom;
        ZoomLevel = saved.ZoomLevel;
        _settle = saved.Settle;
        _turned = saved.Turned;
        LastPlan = null;
        _saved = null;
    }

    private (ImageMotion[] Own, DateTimeOffset? StepDone, (double Pan, double Tilt)? Sent, DateTimeOffset SentAt, DateTimeOffset? StillFrom, ZoomState Zoom, double? ZoomLevel, TimeSpan Settle, (double Pan, double Tilt) Turned)? _saved;

    private void Save() => _saved = ([.. _own], _stepDone, _sent, _sentAt, _stillFrom, _zoom, ZoomLevel, _settle, _turned);

    /// <summary>A zoom is under way, or the sighting was taken before it was over (it shows the picture mid-zoom).</summary>
    /// <summary>When the zoom the controller last asked for is over (its delay counted), or null with none asked.</summary>
    public DateTimeOffset? ZoomDone => _zoom.Done;

    private bool Zooming(DateTimeOffset now, DateTimeOffset seen) => _zoom.Done is { } done && (now < done || seen < done);

    private AutotrackCommand? NextStep(TargetSighting target, DateTimeOffset now)
    {
        // A sighting from before the camera settled shows the picture mid-move: nothing is sent on it.
        if (!Settled(now, target.At) || Zooming(now, target.At))
        {
            return null;
        }

        AimPoint aim = AimAt(target, now);
        (double x, double y) = (aim.X, aim.Y);
        // The guard: a box seen out and moving out is stepped to as seen, whatever the aim says.
        (double seenX, double seenY) = _seenPoint;
        x = _escaping.Pan && !(aim.PanOut && Math.Sign(x - 0.5) == Math.Sign(seenX - 0.5)) ? seenX : x;
        y = _escaping.Tilt && !(aim.TiltOut && Math.Sign(y - 0.5) == Math.Sign(seenY - 0.5)) ? seenY : y;
        bool panOut = (aim.PanOut || _escaping.Pan) && !Blocked.Pan(x - 0.5);
        bool tiltOut = (aim.TiltOut || _escaping.Tilt) && !Blocked.Tilt(0.5 - y);
        double wide = Widening();
        bool panCapped = panOut && Capped(_turned.Pan, (x - 0.5) / wide, target, pan: true);
        bool tiltCapped = tiltOut && Capped(_turned.Tilt, (0.5 - y) / wide, target, pan: false);
        panOut &= !panCapped;
        tiltOut &= !tiltCapped;
        if (!panOut && !tiltOut)
        {
            return Size(target, aim, now);
        }

        var step = new AutotrackStep(panOut ? Math.Clamp(x, 0, 1) : 0.5, tiltOut ? Math.Clamp(y, 0, 1) : 0.5);
        double stepRight = step.X - 0.5;
        double stepUp = 0.5 - step.Y;
        _turned = (_turned.Pan + (stepRight / wide), _turned.Tilt + (stepUp / wide));
        _settle = SettleFor(Math.Max(Math.Abs(stepRight), Math.Abs(stepUp)));
        LastPlan = new AutotrackPlan(_tuning.Mode, x, y, target.Box, 0, 0, stepRight, stepUp, panCapped || tiltCapped);
        if (_tuning.Mode == AutotrackMoveKind.Pulses)
        {
            return NextPulse(step, now);
        }

        _stepDone = now + _tuning.StepTime;

        // The step is sent whole (the camera stops at the end of its range by itself); the motion planned for it is no more than the room left there.
        double right = step.X - 0.5;
        double up = 0.5 - step.Y;
        right = Math.Sign(right) * Math.Min(Math.Abs(right), Room.Pan(right));
        up = Math.Sign(up) * Math.Min(Math.Abs(up), Room.Tilt(up));

        // The picture moves by the step between the first motion and the camera settled.
        DateTimeOffset from = now + _tuning.CommandDelay;
        DateTimeOffset to = now + _tuning.StepTime > from + MinStepMotion ? now + _tuning.StepTime : from + MinStepMotion;
        double seconds = (to - from).TotalSeconds;
        Record(new ImageMotion(from, to, right / seconds, up / seconds), now);
        return step;
    }

    /// <summary>
    /// The step as a pulse: planned by the tuning's speeds (<see cref="PtzPulse.Plan"/>), its motion what the plan turns from the command delay on for the
    /// pulse's length (no more than the room left at the end of the range), and the next step not before the turn is over.
    /// </summary>
    private AutotrackPulse? NextPulse(AutotrackStep step, DateTimeOffset now)
    {
        PtzPulsePlan? plan = PtzPulse.Plan(step.X - 0.5, 0.5 - step.Y, Scaled(_tuning.PanSpeeds), Scaled(_tuning.TiltSpeeds), _tuning.CanMoveDiagonally);
        if (plan is null)
        {
            return null;
        }

        DateTimeOffset from = now + _tuning.CommandDelay;
        DateTimeOffset to = from + plan.Length;
        double seconds = plan.Length.TotalSeconds;
        double panSpeed = Math.Sign(plan.PanImageSpeed) * Math.Min(Math.Abs(plan.PanImageSpeed), Room.Pan(plan.PanImageSpeed) / seconds);
        double tiltSpeed = Math.Sign(plan.TiltImageSpeed) * Math.Min(Math.Abs(plan.TiltImageSpeed), Room.Tilt(plan.TiltImageSpeed) / seconds);
        Record(new ImageMotion(from, to, panSpeed, tiltSpeed), now);
        _stepDone = to;
        return new AutotrackPulse(plan);
    }

    private AutotrackCommand? NextVelocity(TargetSighting target, DateTimeOffset now)
    {
        if (Zooming(now, target.At))
        {
            return null;
        }

        target = Paced(target);
        (double? movedRight, double? movedUp) = Moved(target);
        if (movedRight is null && (_stepDone is not null || CutOff(target.Box)))
        {
            // After a move, the next waits for still frames over most of the window (2026-11-23): the target's pace, and so the lead, is read from them,
            // never from frames taken during the turn. A box cut off at an end of the picture waits for them before the first move too: the tracker's
            // velocity is its middle's, which moves with what of it shows (Paced).
            return null;
        }

        bool first = _stepDone is null && movedRight is null;
        if (first)
        {
            // The follow's first move leads by the tracker's own velocity (the camera has not turned), but not by one no walker makes: a velocity past half
            // the fastest speed on an axis is taken as spurious and led by not at all (review of PR 413: one at the fastest sent 2.5 s at full speed, 0.77
            // of the picture, past a parked car and back).
            double Plausible(double pace, IReadOnlyList<SpeedStep> steps) =>
                steps.Count > 0 && Math.Abs(pace) <= steps.Max(step => step.ImageSpeed) / 2 ? pace : 0;
            target = target with { Vx = Plausible(target.Vx, Scaled(_tuning.PanSpeeds)), Vy = Plausible(target.Vy, Scaled(_tuning.TiltSpeeds)) };
        }

        AimPoint aim = AimAt(target, now, (movedRight, movedUp));
        double right = aim.X - 0.5;
        double up = 0.5 - aim.Y;
        IReadOnlyList<SpeedStep> panSpeeds = Scaled(_tuning.PanSpeeds);
        IReadOnlyList<SpeedStep> tiltSpeeds = Scaled(_tuning.TiltSpeeds);
        double pan = Axis(right, aim.PanOut, target.Vx, movedRight, panSpeeds);
        double tilt = Axis(up, aim.TiltOut, -target.Vy, movedUp, tiltSpeeds);
        (double seenX, double seenY) = _seenPoint;
        pan = !_escaping.Pan ? pan : _turnSeen.Pan ? Toward(pan, seenX - 0.5, target.Vx, movedRight, panSpeeds) : Creep(pan, seenX - 0.5, panSpeeds);
        tilt = !_escaping.Tilt ? tilt : _turnSeen.Tilt ? Toward(tilt, 0.5 - seenY, -target.Vy, movedUp, tiltSpeeds) : Creep(tilt, 0.5 - seenY, tiltSpeeds);
        pan = Blocked.Pan(pan) ? 0 : pan;
        tilt = Blocked.Tilt(tilt) ? 0 : tilt;
        if (!_tuning.CanMoveDiagonally)
        {
            (pan, tilt) = PtzGeometry.OneAxis(pan, tilt);
        }

        if (pan == 0 && tilt == 0)
        {
            // No stop: a decision is only made once the last move is over and the camera still (Next), so there is nothing under way to stop.
            return Size(target, aim, now);
        }

        // The turn each axis needs (another recorder's predicted displacement): the aim, led to when the move starts, plus its walk during the move itself (Plan),
        // plus half its walk until the next move can take effect: the settle, the still frames the next decision waits for, and the frame's age and the
        // command delay again. The target then ends the move as far behind the middle as it walks ahead of it before the next one lands.
        TimeSpan age = now - target.At;
        double rest = (SettleFor(Math.Max(Math.Abs(right), Math.Abs(up))) + StillWait + (age > TimeSpan.Zero ? age : TimeSpan.Zero) + _tuning.CommandDelay).TotalSeconds / 2;
        double needPan = Need(pan, right + (target.Vx * rest), _escaping.Pan ? seenX - 0.5 : right);
        double needTilt = Need(tilt, up - (target.Vy * rest), _escaping.Tilt ? 0.5 - seenY : up);
        // The first move is no longer than the steady window: its pace is the tracker's, not yet the still frames'.
        TimeSpan longest = first ? AutotrackFigures.SteadyWindow : AutotrackFigures.ContinuousTimeout;
        (pan, tilt, TimeSpan length) = Plan((pan, needPan, target.Vx, panSpeeds), (tilt, needTilt, -target.Vy, tiltSpeeds), longest);
        _sent = (pan, tilt);
        _sentAt = now;
        DateTimeOffset from = now + _tuning.CommandDelay;
        double panSpeed = ImageSpeed(pan, panSpeeds);
        double tiltSpeed = ImageSpeed(tilt, tiltSpeeds);
        double seconds = length.TotalSeconds;

        // The picture turns no further than the camera can: near the end of its range the speed planned is what that room allows over the move.
        panSpeed = Math.Min(panSpeed, Room.Pan(pan) / seconds);
        tiltSpeed = Math.Min(tiltSpeed, Room.Tilt(tilt) / seconds);
        Record(new ImageMotion(from, from + length, Math.Sign(pan) * panSpeed, Math.Sign(tilt) * tiltSpeed), now);

        // One move, then nothing until it is over and the camera still (2026-11-23): its delay and its length, then a settle that grows with the turn.
        _stepDone = from + length;
        _settle = SettleFor(Math.Max(panSpeed, tiltSpeed) * seconds);
        LastPlan = new AutotrackPlan(_tuning.Mode, aim.X, aim.Y, target.Box, target.Vx, -target.Vy, Math.Sign(pan) * panSpeed * seconds, Math.Sign(tilt) * tiltSpeed * seconds, false);
        return new AutotrackVelocity(pan, tilt, length);
    }

    /// <summary>The box reaches an end of the picture (within <see cref="AutotrackFigures.EdgeTouch"/>): what of the object shows is cut off there.</summary>
    private static bool CutOff(PictureBox box) =>
        box.Left <= AutotrackFigures.EdgeTouch || box.Top <= AutotrackFigures.EdgeTouch
        || box.Left + box.Width >= 1 - AutotrackFigures.EdgeTouch || box.Top + box.Height >= 1 - AutotrackFigures.EdgeTouch;

    /// <summary>After a continuous move, how long the still frames the next decision reads the pace from must span (as <see cref="Moved"/> asks).</summary>
    private static TimeSpan StillWait => AutotrackFigures.SteadyWindow * 0.6;

    /// <summary>
    /// The turn a move of <paramref name="velocity"/> on an axis is to make, signed (right or up positive): the aim's (<paramref name="aimed"/>, led over the
    /// rest of the cycle) where the move goes its way, else the box as seen (<paramref name="seen"/>, the guard's way); none for an axis left alone or one
    /// that goes neither way.
    /// </summary>
    private static double Need(double velocity, double aimed, double seen) =>
        velocity == 0 ? 0 : Math.Sign(velocity) == Math.Sign(aimed) ? aimed : Math.Sign(velocity) == Math.Sign(seen) ? seen : 0;

    /// <summary>
    /// One continuous move for both axes (review of PR 413, another recorder's predicted displacement): each axis is given <c>(Need, Pace)</c>, the turn it needs and
    /// the target's own pace on it (still frames only), and its move must cover the need plus the target's walk during the move, so at speed s the move lasts
    /// L = |need| / (s - pace) (the pace taken the way of the need). The axis's speed is its asked one, or the next faster one while that would take longer
    /// than <see cref="AutotrackFigures.SteadyWindow"/> (or never catches up), so a move stays short where the camera can; no move lasts longer than
    /// <see cref="AutotrackFigures.ContinuousTimeout"/>. The move lasts as long as
    /// the axis that needs longest (no shorter than <see cref="PtzPulse.Shortest"/>), and each axis then takes the speed nearest to what covers its own turn
    /// in that time. A short correction is a short move, so a camera turning fast (zoomed in) does not overshoot it.
    /// </summary>
    private static (double Pan, double Tilt, TimeSpan Length) Plan(
        (double Velocity, double Need, double Pace, IReadOnlyList<SpeedStep> Steps) pan,
        (double Velocity, double Need, double Pace, IReadOnlyList<SpeedStep> Steps) tilt,
        TimeSpan longest)
    {
        double cap = longest.TotalSeconds;

        // A faster speed is taken while the move would last longer than the steady window: a short move reacts sooner to a target that turns or stops.
        double preferred = AutotrackFigures.SteadyWindow.TotalSeconds;
        static double Toward(double need, double pace) => need == 0 ? 0 : Math.Sign(need) * pace;
        static double Seconds(double need, double toward, double speed) => speed > toward ? Math.Abs(need) / (speed - toward) : double.PositiveInfinity;

        double Longest((double Velocity, double Need, double Pace, IReadOnlyList<SpeedStep> Steps) axis)
        {
            if (axis.Velocity == 0 || axis.Steps.Count == 0)
            {
                return 0;
            }

            double toward = Toward(axis.Need, axis.Pace);
            double asked = ImageSpeed(axis.Velocity, axis.Steps);
            double seconds = Seconds(axis.Need, toward, asked);
            foreach (SpeedStep step in axis.Steps.Where(step => step.ImageSpeed > asked).OrderBy(step => step.ImageSpeed))
            {
                if (seconds <= preferred)
                {
                    break;
                }

                seconds = Seconds(axis.Need, toward, step.ImageSpeed);
            }

            return Math.Min(seconds, cap);
        }

        double length = Math.Clamp(Math.Max(Longest(pan), Longest(tilt)), PtzPulse.Shortest.TotalSeconds, cap);

        double Velocity((double Velocity, double Need, double Pace, IReadOnlyList<SpeedStep> Steps) axis)
        {
            if (axis.Velocity == 0 || axis.Steps.Count == 0)
            {
                return axis.Velocity;
            }

            double wanted = (Math.Abs(axis.Need) / length) + Toward(axis.Need, axis.Pace);
            return Math.Sign(axis.Velocity) * axis.Steps.MinBy(step => Math.Abs(step.ImageSpeed - wanted)).Velocity;
        }

        return (Velocity(pan), Velocity(tilt), TimeSpan.FromMilliseconds(Math.Round(length * 1000)));
    }

    /// <summary>
    /// The sighting with the velocity the camera may lead and keep pace by, on each axis (2026-11-22, Dune: a box labelled car shrank about a still middle,
    /// the tracker read 0.146 a second up out of it, and the aim led by it sent tilt 1 past an object that had not moved). The tracker's velocity is its box
    /// middle's, so a change of the box's size moves it as much as the object does:
    /// <list type="bullet">
    /// <item>A box cut off at one end of the picture on the axis (within <see cref="AutotrackFigures.EdgeTouch"/>, in any matched sighting of the window):
    /// the cut edge moves with what of the object shows, so the pace is what the other edge did over the window (<see cref="AutotrackFigures.SteadyWindow"/>);
    /// cut off at both ends, none.</item>
    /// <item>Else the pace is what the box's middle did over the window (first sighting to last, so the frame rate does not matter). A walker coming nearer or
    /// going away, or one whose width swings with its stride, keeps its pace; a box changing size about a still middle has none.</item>
    /// </list>
    /// Review of PR 413: the pace is the box's own over the still frames, not the tracker's, which may neither shrink nor veto it; a move within the jitter of
    /// two sightings (twice <see cref="AutotrackFigures.BoxJitter"/>) is none. Until 2026-11-23 the tracker's velocity was held to the box's (taken whole, the
    /// edge read a camera's turn beyond its plan; with only still frames in the window there is no turn to read).
    /// Settle before the next move (2026-11-23): the window holds only frames taken since the camera was last still (<see cref="DropUnsettled"/>), and until
    /// they span most of it there is no pace at all. The tracker's velocity was read across the turn as well (the AI host shifts its boxes by the turn
    /// planned), so a box that stood still since keeps none of it, whatever its size did.
    /// </summary>
    private TargetSighting Paced(TargetSighting target)
    {
        TargetSighting[] window = _seen.Count > 0 && _seen.Last() == target ? [.. _seen] : [target];
        double vx = AxisPace(window, target.Vx, box => (box.Left, box.Width), pan: true);
        double vy = AxisPace(window, target.Vy, box => (box.Top, box.Height), pan: false);
        return vx == target.Vx && vy == target.Vy ? target : target with { Vx = vx, Vy = vy };
    }

    /// <summary>
    /// One axis of <see cref="Paced"/>: the box's pace on it over the still frames (right or down positive); <paramref name="reported"/>, the tracker's, only
    /// before the follow's first move while the frames are too few.
    /// </summary>
    private double AxisPace(TargetSighting[] window, double reported, Func<PictureBox, (double Low, double Size)> axis, bool pan)
    {
        TargetSighting then = window[0];
        TargetSighting last = window[^1];
        bool lowCut = window.Any(sighting => axis(sighting.Box).Low <= AutotrackFigures.EdgeTouch);
        bool highCut = window.Any(sighting => axis(sighting.Box).Low + axis(sighting.Box).Size >= 1 - AutotrackFigures.EdgeTouch);
        double seconds = (last.At - then.At).TotalSeconds;
        (double low0, double size0) = axis(then.Box);
        (double low1, double size1) = axis(last.Box);
        if ((lowCut && highCut) || seconds < AutotrackFigures.SteadyWindow.TotalSeconds * 0.6)
        {
            // Too few frames behind it (2026-11-23). After a move the tracker's velocity was read across the turn, so nothing is led by (the next decision
            // waits for the still frames). Before this follow's first move the camera has stood still for all of the tracker's frames, so its velocity is
            // clean and the first move leads by it, unless the box is cut off at an end of the picture, where its middle moves with what shows.
            return _stepDone is null && !lowCut && !highCut ? reported : 0;
        }

        // The edge that shows of a box cut off at one end; else the middle: a box growing or shrinking as its object walks keeps its pace where its middle
        // moves with it, one changing size about a still middle has none, and a velocity the tracker kept from a turn is held to what the box did since.
        double point0 = lowCut ? low0 + size0 : highCut ? low0 : low0 + (size0 / 2);
        double point1 = lowCut ? low1 + size1 : highCut ? low1 : low1 + (size1 / 2);

        // Carried from the oldest sighting to the last by the camera's own motion, as a still point of the scene would be.
        (double carriedX, double carriedY) = MotionPredictor.Carry(pan ? point0 : 0.5, pan ? 0.5 : point0, then.At, last.At, _own);
        // The box's own pace over the still frames, not the tracker's: its velocity was read across the turn as well (the AI host shifts its boxes by the
        // turn planned), so it may neither shrink nor veto what the still frames show (review of PR 413). A move within the jitter of two sightings of an
        // edge (twice BoxJitter, one each way) is no pace.
        double moved = point1 - (pan ? carriedX : carriedY);
        return Math.Abs(moved) <= 2 * AutotrackFigures.BoxJitter ? 0 : moved / seconds;
    }

    /// <summary>
    /// Where the camera aims for a sighting (<c>autotrack.aim</c>): the target carried to when a command sent now takes effect. Head and body or centre: that
    /// point, out on an axis more than the dead zone off the middle. Edges: the predicted box framed by <see cref="EdgeFraming"/>, an axis the camera is turning
    /// on now held to the smaller band.
    /// </summary>
    /// <remarks>
    /// The lead (2026-11-22, Dune) keeps the point within the box as sighted, widened on each side only by how far the box was seen to move that way
    /// (<paramref name="moved"/>, <see cref="Moved"/>) over the lead: a walker keeps its lead over the pipeline's delay, and a velocity the box's own place does
    /// not show (a box changing size about a still middle, one sighting) never takes the aim off the target.
    /// </remarks>
    private AimPoint AimAt(TargetSighting target, DateTimeOffset now, (double? Right, double? Up) moved = default)
    {
        if (_tuning.Mode != AutotrackMoveKind.Continuous)
        {
            // Steps and pulses never lead by the tracker's velocity (2026-11-16): the AI host shifts its boxes by the motion planned, so on a camera that
            // turns less than planned a parked car reads as moving against the turn, and a step led by it ran the camera to the end of its range.
            target = target with { Vx = 0, Vy = 0 };
        }

        // Led to when the command takes effect; a continuous move's own length, and the rest of its cycle, are led by in its plan (Plan), once.
        DateTimeOffset at = now + _tuning.CommandDelay;
        if (_tuning.Aim == AutotrackAim.Edges)
        {
            // The way the view shifts in the picture: a pan right toward its right, a tilt up toward its top.
            (double Pan, double Tilt) turning = Moving(now) && _sent is { } sent ? sent : (0, 0);
            return EdgeFraming.Aim(
                target, MotionPredictor.PredictBox(target, at, _own, Reach(target, at, moved)), _tuning.DeadZone, Math.Sign(turning.Pan), -Math.Sign(turning.Tilt));
        }

        (double x, double y) = MotionPredictor.Predict(target, at, _own, aim: _tuning.Aim, within: Reach(target, at, moved));
        return new AimPoint(x, y, Math.Abs(x - 0.5) > _tuning.DeadZone, Math.Abs(y - 0.5) > _tuning.DeadZone);
    }

    /// <summary>
    /// The box a led aim stays in (<see cref="AimAt"/>): the box as sighted, widened toward each way it was seen to move (<paramref name="moved"/>, right and up
    /// positive) by that speed over the lead to <paramref name="at"/>.
    /// </summary>
    private static PictureBox Reach(TargetSighting target, DateTimeOffset at, (double? Right, double? Up) moved)
    {
        double seconds = Math.Max(0, (at - target.At).TotalSeconds);
        double right = (moved.Right ?? 0) * seconds;
        double up = (moved.Up ?? 0) * seconds;
        PictureBox box = target.Box;
        double left = box.Left + Math.Min(0, right);
        double top = box.Top - Math.Max(0, up);
        return new PictureBox(left, top, box.Width + Math.Abs(right), box.Height + Math.Abs(up));
    }

    /// <summary>
    /// The velocity on one axis for an <paramref name="offset"/> from the middle and the target's own <paramref name="pace"/> on it (both right or up positive).
    /// Out (<paramref name="isOut"/>: outside the dead zone, or an edge outside the safe area): the gain times the offset plus the pace. Inside: the pace alone when the target is clearly walking, so a walker in the middle is
    /// kept there without the camera stopping and starting; else nothing. Clearly walking: the pace is at least the slowest step, and the box really moved that
    /// way over <see cref="AutotrackFigures.SteadyWindow"/> (<paramref name="moved"/>, a speed) at least half as fast. A person standing still has a noisy pace
    /// but a box that stays put, so the camera does not creep.
    /// </summary>
    private double Axis(double offset, bool isOut, double pace, double? moved, IReadOnlyList<SpeedStep> steps)
    {
        if (isOut)
        {
            double velocity = Snap((_tuning.Gain * offset) + pace, steps);

            // An edge out by less than the slowest speed covers is still out: framing by the edges turns at the slowest speed until it is in.
            return velocity == 0 && _tuning.Aim == AutotrackAim.Edges && offset != 0 && steps.Count > 0
                ? Math.Sign(offset) * steps.MinBy(step => step.ImageSpeed).Velocity
                : velocity;
        }

        if (steps.Count == 0 || moved is not { } speed)
        {
            return 0;
        }

        double slowest = steps.Min(step => step.ImageSpeed);
        bool walking = Math.Abs(pace) >= slowest && Math.Sign(speed) == Math.Sign(pace) && Math.Abs(speed) >= slowest / 2;
        return walking ? Snap(pace, steps) : 0;
    }

    /// <summary>
    /// How fast the target's aim point really moved in the scene over the last <see cref="AutotrackFigures.SteadyWindow"/> (right and up positive, shares of the
    /// picture a second), the camera's own motion taken away; null until the same track has been seen for most of that window.
    /// </summary>
    private (double? Right, double? Up) Moved(TargetSighting target)
    {
        if (_recent.Count > 0 && _recent.Peek().TrackId != target.TrackId)
        {
            _recent.Clear();
        }

        _recent.Enqueue(target);
        while (_recent.Count > 1 && target.At - _recent.Peek().At > AutotrackFigures.SteadyWindow)
        {
            _recent.Dequeue();
        }

        DropUnsettled(_recent);

        TargetSighting then = _recent.Peek();
        double seconds = (target.At - then.At).TotalSeconds;
        if (seconds < AutotrackFigures.SteadyWindow.TotalSeconds * 0.6)
        {
            return (null, null);
        }

        (double x0, double y0) = MotionPredictor.Aim(then, _tuning.Aim);
        (double x1, double y1) = MotionPredictor.Aim(target, _tuning.Aim);
        (double carriedX, double carriedY) = MotionPredictor.Carry(x0, y0, then.At, target.At, _own);
        return ((x1 - carriedX) / seconds, -(y1 - carriedY) / seconds);
    }

    /// <summary>
    /// The zoom that brings the target's height into its band (1k Task 12), or null: zoom is off, the zoom is not known, the predicted <paramref name="aim"/> is
    /// out on an axis (the camera at the end of its range leaves an offset it cannot take away), or the height is in the band already. The caller has checked
    /// that the camera is otherwise still.
    /// </summary>
    private AutotrackZoom? Size(TargetSighting target, AimPoint aim, DateTimeOffset now)
    {
        if (!_tuning.Zoom || _zoom.Frozen || ZoomLevel is not { } level || !Still(now, target.At) || !aim.Inside || _escaping.Pan || _escaping.Tilt)
        {
            return null;
        }

        (double low, double high) = AutotrackFigures.HeightBand(target.Label);
        double height = target.Box.Height;
        if (height <= 0 || (height >= low && height <= high))
        {
            return null;
        }

        double factor = Math.Clamp((low + high) / 2 / height, 1 / AutotrackFigures.ZoomMostPerStep, AutotrackFigures.ZoomMostPerStep);
        if (factor > 1 && _tuning.Aim == AutotrackAim.Edges && aim.Box is { } box)
        {
            // Framing by the edges leaves the box anywhere in the safe area: a zoom in, about the middle, goes only as far as keeps it there.
            double most = EdgeFraming.MostZoom(box, _tuning.DeadZone);
            if (most < AutotrackFigures.EdgeZoomLeast)
            {
                return null;
            }

            factor = Math.Min(factor, most);
        }

        NarrowingCurve curve = _tuning.Narrowing;
        double wanted = Math.Clamp(curve.At(level) * factor, curve.At(0), curve.Most);
        double to = curve.LevelFor(wanted);
        if (Math.Sign(to - level) != Math.Sign(factor - 1))
        {
            // A zoom the other way from the one asked (a bigger target by zooming out): whatever the curve says, nothing is sent.
            return null;
        }
        if (_zoom.Done is { } done && Math.Sign(to - level) != _zoom.Sign && now < done + AutotrackFigures.ZoomReverseHold)
        {
            // Not back the other way so soon: an overshoot from a wrong zoom speed settles instead of swinging.
            return null;
        }

        return ZoomTo(level, to, AutotrackFigures.ZoomLongest, now);
    }

    /// <summary>
    /// A timed zoom from <paramref name="level"/> toward <paramref name="to"/> (shares of the zoom range), no longer than <paramref name="longest"/>, with the
    /// picture's growth it should cause recorded as own motion; null for a change too small to send (at the end of the range, nothing is planned).
    /// </summary>
    private AutotrackZoom? ZoomTo(double level, double to, TimeSpan longest, DateTimeOffset now)
    {
        double change = Math.Clamp(to, 0, 1) - level;
        double rate = _zoom.Rate;
        if (Math.Abs(change) < AutotrackFigures.ZoomLeast || rate <= 0)
        {
            return null;
        }

        double seconds = Math.Clamp(Math.Abs(change) / rate, AutotrackFigures.ZoomShortest.TotalSeconds, longest.TotalSeconds);
        double reached = Math.Clamp(level + (Math.Sign(change) * rate * seconds), 0, 1);
        DateTimeOffset from = now + _tuning.CommandDelay;
        TimeSpan length = TimeSpan.FromSeconds(seconds);
        double scale = Math.Log(_tuning.Narrowing.At(reached) / _tuning.Narrowing.At(level)) / seconds;
        Record(new ImageMotion(from, from + length, 0, 0, scale), now);
        ZoomLevel = reached;
        _zoom = _zoom with { Done = from + length, Sign = Math.Sign(change), Pending = (level, reached - level, length) };
        return new AutotrackZoom(Math.Sign(change) * AutotrackFigures.ZoomVelocity, length);
    }

    /// <summary>
    /// The camera's speeds as they turn the picture now: zoomed in, the same turn crosses more of a narrower picture (the speeds are measured at the widest
    /// zoom), by <see cref="AutotrackTuning.Narrowing"/> of the zoom read, whether <see cref="AutotrackTuning.Zoom"/> is on or off. Only where the read is trusted,
    /// as a read that never moves may be a camera that reports a fixed figure:
    /// <list type="bullet">
    /// <item>the camera's response measurement saw the read move during a timed zoom (<see cref="AutotrackTuning.ZoomReadTrusted"/>, kept with its
    /// capabilities, so from the first move of every follow), or the read was seen to change during this follow;</item>
    /// <item>and no zoom sent in this follow left the read unchanged (the read was seen not to follow the zoom);</item>
    /// <item>and the camera's zoom curve was measured (<see cref="NarrowingCurve.Measured"/>): never by <see cref="PtzGeometry.ZoomGain"/>'s guess.</item>
    /// </list>
    /// Else, and for a camera with no zoom (no zoom range, so no read), the widest zoom's speeds as they are.
    /// </summary>
    private IReadOnlyList<SpeedStep> Scaled(IReadOnlyList<SpeedStep> steps)
    {
        double narrowing = Widening();
        return narrowing == 1 ? steps : [.. steps.Select(step => step with { ImageSpeed = step.ImageSpeed * narrowing })];
    }

    /// <summary>
    /// How many times narrower the picture is now than at the widest zoom, by the camera's measured curve where the zoom read is trusted (<see cref="Scaled"/>);
    /// else 1. The guess (1 + 7 x level) fits no camera well: a speed scaled by it over-claims the turn, and the over-claim reads as the target moving
    /// (2026-11-16).
    /// </summary>
    private double Widening()
    {
        bool trusted = (_tuning.ZoomReadTrusted || _zoom.Seen) && !_zoom.Frozen && _tuning.Narrowing.Measured;
        return trusted ? _tuning.Narrowing.At(ZoomLevel) / _tuning.Narrowing.At(0) : 1;
    }

    /// <summary>The settle after a step that turns <paramref name="size"/> of the picture on its larger axis: <see cref="AutotrackFigures.Settle"/> at least.</summary>
    private TimeSpan SettleFor(double size)
    {
        TimeSpan grown = _tuning.StepTime * (AutotrackFigures.SettlePerStep * size / AutotrackFigures.SettleStep);
        return grown > AutotrackFigures.Settle ? grown : AutotrackFigures.Settle;
    }

    /// <summary>
    /// The safety cap (<see cref="AutotrackFigures.MostViewsAway"/>): a step of <paramref name="move"/> (pictures at the widest zoom, right or up positive) on an
    /// axis already sent <paramref name="turned"/> from where the follow began is held back when it ends further than the cap that way, unless the sighting's
    /// own box (as the detector saw it, no lead, no carry) shows the target out that way: the camera goes. Out is its aim point outside the dead zone; framing
    /// by the edges, also its edge that way outside the safe area, but not an edge cut off at the end of the picture, whose end is not seen.
    /// </summary>
    private bool Capped(double turned, double move, TargetSighting target, bool pan)
    {
        if (move == 0 || Math.Sign(move) * (turned + move) <= AutotrackFigures.MostViewsAway)
        {
            return false;
        }

        (double x, double y) = MotionPredictor.Aim(target, _tuning.Aim);
        double seen = pan ? x - 0.5 : 0.5 - y;
        if (Math.Sign(seen) == Math.Sign(move) && Math.Abs(seen) > _tuning.DeadZone)
        {
            return false;
        }

        if (_tuning.Aim != AutotrackAim.Edges)
        {
            return true;
        }

        // The box's edge the way of the move, as a distance from the middle that way; within EdgeTouch of the picture's end it is cut off there.
        PictureBox box = target.Box;
        double edge = pan
            ? (move > 0 ? box.Left + box.Width - 0.5 : 0.5 - box.Left)
            : (move > 0 ? 0.5 - box.Top : box.Top + box.Height - 0.5);
        bool cut = edge >= 0.5 - AutotrackFigures.EdgeTouch;
        return cut || edge <= 0.5 - EdgeFraming.Margin(_tuning.DeadZone);
    }

    /// <summary>The shortest a step's motion is taken to last, for a camera whose step time is no longer than its delay.</summary>
    private static readonly TimeSpan MinStepMotion = TimeSpan.FromMilliseconds(50);

    private AutotrackStop Stop(DateTimeOffset now)
    {
        _sent = null;
        DateTimeOffset from = now + _tuning.CommandDelay;
        _stillFrom = from;
        Record(new ImageMotion(from, from, 0, 0), now);
        return AutotrackStop.Instance;
    }

    /// <summary>A continuous move was sent and has not run out (its delay and its length, <see cref="_stepDone"/>).</summary>
    private bool Moving(DateTimeOffset now) => _sent is not null && _stepDone is { } done && now < done;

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
