using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Host.Autotrack;

/// <summary>
/// Who started a follow: a person, by a click on Live (their id, name and the browser tab that clicked), a filter (1k D13, Task 11), or the camera's
/// Follow automatically set to Everything (<c>autotrack.follow_everything</c>), which names no filter. A person's follow is never taken
/// over; a filter's or Everything's (<see cref="ByRule"/>) moves to a person who comes into view.
/// </summary>
/// <param name="FilterName">A filter's name as it was at the start, for Live's "Following (rule: …)".</param>
public sealed record AutotrackStarter(string? UserId, string? UserName, string? FilterId, string? FilterName = null)
{
    public bool ByPerson => UserId is not null;

    /// <summary>Started by itself, by a filter or by Everything: not a person's click.</summary>
    public bool ByRule => !ByPerson;

    /// <summary>Started by the camera's Everything, with no filter.</summary>
    public bool IsEverything { get; init; }

    public static AutotrackStarter Person(string userId, string userName) => new(userId, userName, null);

    public static AutotrackStarter Filter(string filterId, string? filterName = null) => new(null, null, filterId, filterName);

    public static AutotrackStarter Everything() => new(null, null, null) { IsEverything = true };
}

/// <summary>
/// What one step of a follow asks for: the move to send (null for none), the image motion that move should cause for the AI host (null with no move), the
/// follow's state after the step, whether the lost target is due a new pick at <see cref="AutotrackFollow.RetakePoint"/>, and whether the AI host itself ended
/// the follow (its follow was stopped or given up, so it sends no more boxes).
/// </summary>
public sealed record AutotrackDecision(AutotrackCommand? Command, PtzMotion? Motion, FollowState State, bool Retake = false, bool AiEnded = false);

/// <summary>
/// One follow of one camera, the core <see cref="AutotrackService"/> runs on its loop (1k D1, D7, D9): the target's lifecycle (<see cref="FollowSession"/>) and
/// the controller, fed the AI host's boxes and the loop's ticks, with the wire turned into the domain's terms and back. No I/O: the service sends what it
/// decides. The image motion of each command goes to the AI host as picture motion: a view turning right moves what stands still to the left, so
/// <c>dx</c> is minus the pan and <c>dy</c> (down positive) is the tilt (up positive).
/// </summary>
public sealed class AutotrackFollow
{
    /// <summary>How often a lost target is looked for again by a new pick at its predicted place (a plain constant).</summary>
    public static readonly TimeSpan RetakeEvery = TimeSpan.FromSeconds(1);

    /// <summary>The AI host's reasons on a lost box (<c>TargetBox.reason</c>).</summary>
    public static class LostReasons
    {
        /// <summary>The tracker ended the track: the target is lost, and may be taken again.</summary>
        public const string Ended = "ended";

        /// <summary>Another pick took its place: one of ours, so nothing to do.</summary>
        public const string Replaced = "replaced";

        /// <summary>The follow was stopped on the AI host.</summary>
        public const string Stopped = "stopped";

        /// <summary>The request that made it was given up by its caller: the AI host follows nothing for us now.</summary>
        public const string Undone = "undone";
    }

    private readonly Dictionary<string, long> _ids = new(StringComparer.Ordinal);
    private DateTimeOffset _lastRetake = DateTimeOffset.MinValue;

    public AutotrackFollow(string cameraId, FollowReply picked, DateTimeOffset now, AutotrackTuning tuning, FollowLimits limits, AutotrackStarter starter)
    {
        ArgumentException.ThrowIfNullOrEmpty(cameraId);
        ArgumentNullException.ThrowIfNull(picked);
        ArgumentNullException.ThrowIfNull(tuning);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(starter);
        CameraId = cameraId;
        Starter = starter;
        TrackId = picked.TrackId;
        Label = picked.Label;
        SubLabel = picked.SubLabel.Length > 0 ? picked.SubLabel : null;
        TargetSighting first = Sighting(picked.TrackId, picked.Box, 0, 0, now);
        Session = new FollowSession(first, now, limits);
        Controller = new AutotrackController(tuning);
        Box = first.Box;
    }

    public string CameraId { get; }

    /// <summary>The tuning the follow moves by now: its controller's (a follow whose steps fell back to pulses is retuned, 2026-11-15).</summary>
    public AutotrackTuning Tuning => Controller.Tuning;

    public AutotrackStarter Starter { get; }

    /// <summary>The AI host's id of the track followed now; after a retake, the new track's.</summary>
    public string TrackId { get; private set; }

    /// <summary>The target's label (<c>person</c> or <c>vehicle</c>); its sub-label, where the detector gave one.</summary>
    public string Label { get; }

    public string? SubLabel { get; }

    public FollowSession Session { get; }

    public AutotrackController Controller { get; }

    /// <summary>The target's last box, matched or predicted, for the follow's state.</summary>
    public PictureBox Box { get; private set; }

    /// <summary>
    /// One box of the AI host's target stream at <paramref name="now"/>. A box of another track (one replaced by a retake), and a stopped or undone box stamped
    /// before this follow started (the follow before's, of the same track), are ignored. A lost box whose track
    /// ended starts the lost window; one whose follow was stopped or given up on the AI host ends the follow there (<see cref="AutotrackDecision.AiEnded"/>).
    /// </summary>
    public AutotrackDecision Target(TargetBox box, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(box);
        if (!string.Equals(box.TrackId, TrackId, StringComparison.Ordinal) || Session.State == FollowState.Ended)
        {
            return new AutotrackDecision(null, null, Session.State);
        }

        if (box.Lost && box.Reason is LostReasons.Stopped or LostReasons.Undone)
        {
            if (DateTimeOffset.FromUnixTimeMilliseconds(box.AtUnixMs) < Session.StartedAt)
            {
                // The last box of a follow before this one, late: the AI host keeps a track's id across follows, so a click on the object just stopped picks
                // the same id, and that follow's stop (stamped with the last frame before it) must not end this one. An ended track is never picked again
                // (track numbers are not reused), so an ended box of this id is this follow's own, however early its frame.
                return new AutotrackDecision(null, null, Session.State);
            }

            return new AutotrackDecision(null, null, Session.State, AiEnded: true);
        }

        if (box.Lost && box.Reason == LostReasons.Replaced)
        {
            return new AutotrackDecision(null, null, Session.State);
        }

        TargetSighting sighting = Sighting(box.TrackId, box.Box, box.Vx, box.Vy, DateTimeOffset.FromUnixTimeMilliseconds(box.AtUnixMs)) with { Matched = box.Matched && !box.Lost, Lost = box.Lost };
        Box = sighting.Box;
        Session.Observe(now, sighting, [], Controller.OwnMotion);
        AutotrackCommand? command = Session.State switch
        {
            // The controller acts on a fresh sighting of the target only: a predicted box says nothing new.
            FollowState.Following when sighting.Matched && Session.Target.At == sighting.At => Controller.Next(Session.Target, now),
            FollowState.Following => null,
            FollowState.Lost => Controller.Hold(now),
            _ => null,
        };
        return Decide(command, now);
    }

    /// <summary>A tick of the loop at <paramref name="now"/>, with no box: the lost window and the longest follow run on, as the AI host sends nothing once the track ended.</summary>
    public AutotrackDecision Tick(DateTimeOffset now)
    {
        if (Session.State == FollowState.Ended)
        {
            return new AutotrackDecision(null, null, Session.State);
        }

        Session.Observe(now, null, [], Controller.OwnMotion);
        AutotrackCommand? command = Session.State == FollowState.Lost ? Controller.Hold(now) : null;
        return Decide(command, now);
    }

    /// <summary>Where a new pick looks for the lost target at <paramref name="now"/>: where its path leads, in the picture as it is now.</summary>
    public (double X, double Y) RetakePoint(DateTimeOffset now)
    {
        (_, (double x, double y)) = Session.Path(now, Controller.OwnMotion);
        return (Math.Clamp(x, 0, 1), Math.Clamp(y, 0, 1));
    }

    /// <summary>Where the lost target was last seen, in the picture as it is now: a pick there takes the AI host back to it when a new pick was not taken.</summary>
    public (double X, double Y) SeenPoint(DateTimeOffset now)
    {
        ((double x, double y), _) = Session.Path(now, Controller.OwnMotion);
        return (Math.Clamp(x, 0, 1), Math.Clamp(y, 0, 1));
    }

    /// <summary>
    /// The AI host's answer to a new pick for the lost target: the track it picked is taken as the target when the session takes it (the same label, near the
    /// lost target's path, D9, and moved or begun since the target was last seen). True when taken; the AI host then streams the new track's boxes.
    /// </summary>
    public bool Offer(FollowReply reply, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(reply);
        if (reply.Refused.Length > 0 || reply.TrackId.Length == 0 || Session.State != FollowState.Lost)
        {
            return false;
        }

        if (string.Equals(reply.TrackId, TrackId, StringComparison.Ordinal))
        {
            // The same track, still alive: its next matched box ends the loss.
            return true;
        }

        TargetSighting other = Sighting(reply.TrackId, reply.Box, 0, 0, now) with
        {
            Label = reply.Label,
            Unmoved = reply.Unmoved,
            Start = reply.StartUnixMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(reply.StartUnixMs) : null,
        };
        Session.Observe(now, null, [other], Controller.OwnMotion);
        if (Session.Target.TrackId != other.TrackId)
        {
            return false;
        }

        TrackId = reply.TrackId;
        Box = other.Box;
        return true;
    }

    /// <summary>The image motion that cuts what was planned from <paramref name="at"/> on: the camera is stopped, or no longer ours.</summary>
    public static PtzMotion Cut(string cameraId, DateTimeOffset at)
    {
        long ms = at.ToUnixTimeMilliseconds();
        return new PtzMotion { CameraId = cameraId, Segments = { new PtzMotionSegment { FromUnixMs = ms, ToUnixMs = ms } } };
    }

    /// <summary>
    /// A stretch of the camera's own motion as the AI host takes it: picture motion, in fractions of the frame a second. A view turning right moves what stands
    /// still to the left (<c>dx</c> = -pan); a view turning up moves it down (<c>dy</c> = +tilt, the frame's y running down).
    /// </summary>
    public static PtzMotionSegment Segment(ImageMotion motion) => new()
    {
        FromUnixMs = motion.From.ToUnixTimeMilliseconds(),
        ToUnixMs = motion.To.ToUnixTimeMilliseconds(),
        DxPerS = (float)(0 - motion.Pan),
        DyPerS = (float)motion.Tilt,
        ScalePerS = (float)Math.Clamp(motion.Scale, -MaxScalePerS, MaxScalePerS),
    };

    /// <summary>The largest zoom rate the AI host takes in a motion segment (its <c>MotionPlan.MaxScalePerS</c>): it refuses a segment past it.</summary>
    public const double MaxScalePerS = 4;

    /// <summary>
    /// Whether autotrack can zoom the camera (1k Task 12): something turns it (it can follow), it zooms continuously, and it says how far it is zoomed (an
    /// absolute pan, tilt and zoom and a position it reports, or it is not tested yet). The Autotrack card offers <c>autotrack.zoom</c> only then
    /// (<c>offer.followZoom</c>). The zoom goes by timed continuous zooms whatever turns the camera, its steps or short timed turns alike.
    /// </summary>
    public static bool CanZoom(PtzCapabilities? capabilities, PtzStepRoute route) =>
        route != PtzStepRoute.None
        && capabilities?.Node is { ContinuousZoom: true, Absolute: true, AbsoluteZoomWidth: > 0 }
        && (capabilities.CanReportPosition || !capabilities.Tested);

    /// <summary>
    /// The zoom of a follow (1k Task 12): on where <c>autotrack.zoom</c> is and the camera can (<see cref="CanZoom"/>), at its measured zoom speed; and whether
    /// its zoom read is trusted for its speeds, whatever <c>autotrack.zoom</c> is: it has a zoom range, and its measurement saw the read move (a zoom speed);
    /// and its zoom curve, measured or the guess.
    /// </summary>
    public static AutotrackTuning Zoomed(AutotrackTuning tuning, EffectiveSettings settings, PtzCapabilities? capabilities, PtzStepRoute route)
    {
        ArgumentNullException.ThrowIfNull(tuning);
        ArgumentNullException.ThrowIfNull(settings);
        return tuning with
        {
            Zoom = settings.AutotrackZoom && CanZoom(capabilities, route),
            ZoomRate = capabilities?.Response?.ZoomRate is > 0 and var rate ? rate : AutotrackFigures.ZoomRate,
            ZoomReadTrusted = capabilities is { Response.ZoomRate: > 0, Node.AbsoluteZoomWidth: > 0 },
            Narrowing = NarrowingCurve.For(capabilities?.Response),
        };
    }

    /// <summary>
    /// The tuning of a follow on a camera (1k D6): the move mode, the dead zone and the camera's measured response. Continuous moves only where the measurement
    /// found them on both axes with a table of speeds (calibrated), whether <c>autotrack.move_mode</c> is <c>auto</c> or <c>continuous</c>; else steps. The
    /// measured speeds are on the camera's own axes: with <c>ptz.swap_axes</c> the camera's tilt moves the picture left and right, so its speeds are the
    /// picture's horizontal ones. What was not measured is <see cref="AutotrackFigures"/>'s. A camera routed to pulses (<paramref name="route"/>, 2026-11-15:
    /// its steps do not turn it, or it has none) moves its steps as pulses, planned by its speeds (<see cref="PtzPulse.Speeds"/>) and its continuous delay.
    /// </summary>
    public static AutotrackTuning TuningFor(EffectiveSettings settings, PtzCapabilities? capabilities, PtzStepRoute route = PtzStepRoute.Steps)
    {
        ArgumentNullException.ThrowIfNull(settings);
        PtzResponse? response = capabilities?.Response;
        PtzResponseSpeeds? speeds = response?.Speeds(settings.PtzViewPanShare, settings.PtzViewTiltShare);
        bool swap = settings.PtzSwapAxes;
        IReadOnlyList<SpeedStep> horizontal = speeds is null ? [] : swap ? speeds.Tilt : speeds.Pan;
        IReadOnlyList<SpeedStep> vertical = speeds is null ? [] : swap ? speeds.Pan : speeds.Tilt;
        bool continuous = settings.AutotrackMoveMode != AutotrackMoveMode.Steps && speeds is { PanContinuous: true, TiltContinuous: true };
        if (!continuous && route == PtzStepRoute.Pulses)
        {
            return PulseTuning(settings, capabilities);
        }

        AutotrackMoveKind mode = continuous ? AutotrackMoveKind.Continuous : AutotrackMoveKind.Steps;
        TimeSpan delay = (continuous ? response?.ContinuousDelay : response?.StepDelay) ?? AutotrackFigures.CommandDelay;
        return Zoomed(new AutotrackTuning
        {
            Mode = mode,
            DeadZone = settings.AutotrackDeadZone,
            Aim = settings.AutotrackAim,
            CommandDelay = delay,
            StepTime = response?.StepTime ?? AutotrackFigures.StepTime,
            PanSpeeds = continuous ? horizontal : AutotrackFigures.SpeedSteps,
            TiltSpeeds = continuous ? vertical : AutotrackFigures.SpeedSteps,
            CanMoveDiagonally = capabilities is not { Tested: true, CanMoveDiagonally: false },
        }, settings, capabilities, route);
    }

    /// <summary>The tuning of a follow whose steps are pulses: the pulse speeds, the continuous delay, the dead zone and the diagonal as for steps.</summary>
    public static AutotrackTuning PulseTuning(EffectiveSettings settings, PtzCapabilities? capabilities)
    {
        ArgumentNullException.ThrowIfNull(settings);
        PtzResponse? response = capabilities?.Response;
        (IReadOnlyList<SpeedStep> horizontal, IReadOnlyList<SpeedStep> vertical) = PtzPulse.Speeds(response, settings.PtzViewPanShare, settings.PtzViewTiltShare, settings.PtzSwapAxes);
        return Zoomed(new AutotrackTuning
        {
            Mode = AutotrackMoveKind.Pulses,
            DeadZone = settings.AutotrackDeadZone,
            Aim = settings.AutotrackAim,
            CommandDelay = response?.ContinuousDelay ?? AutotrackFigures.CommandDelay,
            StepTime = response?.StepTime ?? AutotrackFigures.StepTime,
            PanSpeeds = horizontal,
            TiltSpeeds = vertical,
            CanMoveDiagonally = capabilities is not { Tested: true, CanMoveDiagonally: false },
        }, settings, capabilities, PtzStepRoute.Pulses);
    }

    /// <summary>How long a follow on a camera may be lost and last (<c>autotrack.lost_after</c>, <c>autotrack.max_duration</c>).</summary>
    public static FollowLimits LimitsFor(EffectiveSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new FollowLimits(settings.AutotrackLostAfter, settings.AutotrackMaxDuration);
    }

    /// <summary>The labels a click may pick: people and vehicles, with their sub-labels (1k Scope).</summary>
    public static IReadOnlyList<string> Labels { get; } = [DetectorLabels.Person, DetectorLabels.Vehicle];

    private AutotrackDecision Decide(AutotrackCommand? command, DateTimeOffset now)
    {
        bool retake = Session.State == FollowState.Lost && now - _lastRetake >= RetakeEvery;
        if (retake)
        {
            _lastRetake = now;
        }

        return new AutotrackDecision(command, command is null ? null : Motion(now), Session.State, retake);
    }

    /// <summary>The motion the command just decided adds, from the moment it takes effect; a stop is a cut there.</summary>
    private PtzMotion Motion(DateTimeOffset now)
    {
        DateTimeOffset from = now + Tuning.CommandDelay;
        var motion = new PtzMotion { CameraId = CameraId };
        foreach (ImageMotion stretch in Controller.OwnMotion)
        {
            if (stretch.From >= from)
            {
                motion.Segments.Add(Segment(stretch));
            }
        }

        if (motion.Segments.Count == 0)
        {
            return Cut(CameraId, from);
        }

        return motion;
    }

    private TargetSighting Sighting(string trackId, FrameBox? box, double vx, double vy, DateTimeOffset at)
    {
        if (!_ids.TryGetValue(trackId, out long id))
        {
            id = _ids.Count + 1;
            _ids[trackId] = id;
        }

        PictureBox picture = box is null ? Box : new PictureBox(box.X1, box.Y1, Math.Max(0, box.X2 - box.X1), Math.Max(0, box.Y2 - box.Y1));
        return new TargetSighting(id, Label, picture, vx, vy, at);
    }
}
