using System.Collections.Concurrent;
using System.Text.Json;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;

namespace Bullseye.Control.Host.Ptz;

/// <summary>An axis of the camera, as the calibration measures it.</summary>
public enum PtzCalibrationAxis
{
    Pan,
    Tilt,
}

/// <summary>
/// The way a calibration step turns the camera, as the person sees it on the axis of the picture that feeds the camera's axis (<see cref="PtzAxes.FedByLeftRight"/>):
/// positive is right or up, negative left or down.
/// </summary>
public enum PtzCalibrationDirection
{
    Positive,
    Negative,
}

/// <summary>
/// What a calibration starts from: the shares the absolute move uses now (<c>ptz.view_pan_share</c>, <c>ptz.view_tilt_share</c>, or the rough ones), whether
/// the camera's own setting gives each, and whether its axes are swapped (<c>ptz.swap_axes</c>: its pan then moves the picture up and down).
/// </summary>
public sealed record PtzCalibrationStart(double PanShare, double TiltShare, bool PanCalibrated, bool TiltCalibrated, bool SwapAxes = false);

/// <summary>
/// A calibration step made: the way it turned, as the person sees it (<see cref="PtzCalibrationDirection"/>), and the share of the turn asked that the camera
/// made (<paramref name="Reached"/>: 1 when it went the whole way, less when the range or the camera stopped it short).
/// </summary>
public sealed record PtzCalibrationStepResult(PtzCalibrationDirection Direction, double Reached);

/// <summary>A calibration click measured: the share kept as the camera's setting, and the share this click measured (they differ when it was averaged).</summary>
public sealed record PtzCalibrationPointResult(double Share, double Measured);

/// <summary>
/// The PTZ view calibration (a two-click calibration in the camera's PTZ settings). The absolute move mode works out where to send the
/// camera from the share of its pan and tilt range the widest picture spans; the rough shares miss on many cameras. Bullseye turns the camera by a known amount on one
/// axis, the person clicks where the old middle of the picture went, and the share measured is kept as the camera's setting. One session a camera, held under a
/// lease of <see cref="PtzOptions.CalibrationLease"/>: when it runs out and nobody else has the camera, the camera is put back at the start and the session ends.
/// </summary>
public sealed partial class PtzService
{
    private readonly ConcurrentDictionary<string, CalibrationSession> _calibrations = new(StringComparer.Ordinal);

    /// <summary>A timer a camera with a calibration session, due when its calibration lease runs out.</summary>
    private readonly ConcurrentDictionary<string, ITimer> _calibrationTimers = new(StringComparer.Ordinal);

    /// <summary>The cameras a calibration step is moving now: a click meanwhile would measure a move not yet made.</summary>
    private readonly ConcurrentDictionary<string, byte> _calibrationSteps = new(StringComparer.Ordinal);

    /// <summary>
    /// Starts (or starts again) a calibration: takes the camera, reads where it points and its zoom, and remembers them. A start again by the same holder while
    /// the camera is still theirs, or its lease ran out and the session is not yet forgotten (<see cref="Forgotten"/>), keeps the first start position, so the camera
    /// still goes back where it was.
    /// </summary>
    public async Task<PtzCalibrationStart> StartCalibrationAsync(string cameraId, PtzHolder holder, CancellationToken cancellationToken)
    {
        CameraRecord camera = Camera(cameraId);
        // A start again keeps the first start position while the camera is still this holder's, or nobody's (its lease ran out while the person looked).
        PtzLease? before = leases.Current(cameraId);
        bool held = before is null || before.Holder == holder;
        DateTimeOffset now = time.GetUtcNow();
        await CalibrationLeaseAsync(cameraId, holder, cancellationToken).ConfigureAwait(false);
        if (!(held && _calibrations.TryGetValue(cameraId, out CalibrationSession? session) && session.Holder == holder && (before is not null || !Forgotten(session, now))))
        {
            using PtzScriptHandle script = await ScriptAsync(cameraId, cancellationToken, yieldsToMoves: true).ConfigureAwait(false);
            cancellationToken = script.Token;
            IPtz ptz = await OpenAsync(camera, PtzOperation.Center, cancellationToken).ConfigureAwait(false);
            PtzNode node = ptz.Node;
            if (node.AbsolutePan is not { } panRange || node.AbsoluteTilt is not { } tiltRange)
            {
                throw PtzProblemException.Unsupported("This camera can't be calibrated", "It has no absolute pan and tilt range, which the calibration measures against.");
            }

            PtzStatus? status = await SettleAsync(cameraId, ptz, cancellationToken).ConfigureAwait(false);
            if (status?.Position is not { Pan: not null, Tilt: not null } position)
            {
                throw PtzProblemException.Unsupported("This camera can't be calibrated", "It does not say where it points, so there is nothing to measure from.");
            }

            session = new CalibrationSession(holder, Point(position), AbsoluteZoomLevel(node, position), new PtzSpan(panRange.Min, panRange.Max), new PtzSpan(tiltRange.Min, tiltRange.Max)) { Touched = now };
        }
        else
        {
            session = session with { Axis = null, Sent = 0, Touched = now };
        }

        _calibrations[cameraId] = session;
        (double panShare, double tiltShare) = ViewShares(cameraId);
        EffectiveSettings? resolved = settings?.Resolve(cameraId).Settings;
        return new PtzCalibrationStart(panShare, tiltShare, resolved?.PtzViewPanShare is not null, resolved?.PtzViewTiltShare is not null, AxesOf(cameraId).Swap);
    }

    /// <summary>
    /// Turns the camera from the start position on one axis only, by an absolute move: by the share in use now, the old middle of the picture lands a quarter of
    /// the picture away, times <paramref name="scale"/> (0.1 to 1.5), the way <paramref name="direction"/> says as the person sees it (through the camera's swap and
    /// inversions, as a click to move), or toward the end of the range with more room when it is null. A direction whose end of the range clamps the turn to under
    /// <see cref="PtzGeometry.CalibrationNoRoom"/> of it is 422 <c>ptz-calibration-no-room</c>, before anything moves. Waits for the camera to settle. The amount kept
    /// is the move the camera reports it made on that axis; for a camera that does not report one, the amount sent after clamping.
    /// </summary>
    public async Task<PtzCalibrationStepResult> StepCalibrationAsync(
        string cameraId, PtzHolder holder, PtzCalibrationAxis axis, double scale, PtzCalibrationDirection? direction, CancellationToken cancellationToken)
    {
        CameraRecord camera = Camera(cameraId);
        CalibrationSession session = HeldCalibration(cameraId, holder);
        if (!_calibrationSteps.TryAdd(cameraId, 0))
        {
            throw StillMoving("A step is still moving the camera. Wait for it to stop.");
        }

        try
        {
            await CalibrationLeaseAsync(cameraId, holder, cancellationToken).ConfigureAwait(false);
            using PtzScriptHandle script = await ScriptAsync(cameraId, cancellationToken, yieldsToMoves: true).ConfigureAwait(false);
            cancellationToken = script.Token;
            IPtz ptz = await OpenAsync(camera, PtzOperation.Center, cancellationToken).ConfigureAwait(false);
            (double panShare, double tiltShare) = ViewShares(cameraId);
            bool pan = axis == PtzCalibrationAxis.Pan;
            double startPan = session.Start.Pan!.Value;
            double startTilt = session.Start.Tilt!.Value;
            PtzAxes axes = AxesOf(cameraId);
            bool? positive = direction is { } way ? axes.CameraWay(pan, way == PtzCalibrationDirection.Positive) : null;
            PtzCalibrationStep step = pan
                ? PtzGeometry.CalibrationStepOf(startPan, session.Pan, panShare, scale, session.ZoomLevel, positive, ZoomCurve(cameraId))
                : PtzGeometry.CalibrationStepOf(startTilt, session.Tilt, tiltShare, scale, session.ZoomLevel, positive, ZoomCurve(cameraId));
            if (direction is not null && PtzGeometry.LacksRoom(step))
            {
                throw new PtzProblemException(
                    StatusCodes.Status422UnprocessableEntity,
                    Problems.PtzCalibrationNoRoom,
                    "No room to turn this way",
                    "The camera is at the end of its turn this way. Turn the other way.");
            }

            if (step.Sent == 0)
            {
                throw PtzProblemException.Unsupported("This camera can't be calibrated on that axis", "Its range on that axis leaves no room to move.");
            }

            var target = new PtzPoint(pan ? step.Target : startPan, pan ? startTilt : step.Target, null);
            string axisName = AxisName(axis);
            ControlLog.PtzCalibrationStepSent(_logger, cameraId, axisName, step.Target, step.Sent);

            // Kept before the move is sent: a move that fails half way still has the camera put back when the calibration ends.
            CalibrationSession sent = session with { Axis = axis, Sent = step.Sent, Moved = true, Touched = time.GetUtcNow() };
            _calibrations[cameraId] = sent;
            await CallAsync(cameraId, PtzOperation.Center, call => ptz.AbsoluteMoveAsync(new PtzPosition(target.Pan, target.Tilt, null), call), cancellationToken).ConfigureAwait(false);
            script.Moved();
            PtzStatus? settled = await SettleAsync(cameraId, ptz, cancellationToken, target).ConfigureAwait(false);

            // The move the camera made, not the one it was told: a camera that stops short or overshoots is measured by where it went.
            double? reportedAt = pan ? settled?.Position?.Pan : settled?.Position?.Tilt;
            double reached = reportedAt is { } at ? at - (pan ? startPan : startTilt) : step.Sent;
            ControlLog.PtzCalibrationStepReached(_logger, cameraId, axisName, step.Sent, reached, reportedAt is not null);
            _calibrations.TryUpdate(cameraId, sent with { Sent = reached }, sent);

            // The way it turned as the person sees it (CameraWay is its own inverse), and how much of the turn asked the camera made.
            var turned = axes.CameraWay(pan, step.Asked > 0) ? PtzCalibrationDirection.Positive : PtzCalibrationDirection.Negative;
            return new PtzCalibrationStepResult(turned, Math.Round(Math.Clamp(reached / step.Asked, 0, 2), 4));
        }
        finally
        {
            _calibrationSteps.TryRemove(cameraId, out _);
        }
    }

    /// <summary>
    /// Measures the share from where the old middle of the picture went (<paramref name="x"/>, <paramref name="y"/>: 0..1 from the top left, as a
    /// click to move; the person's click, or the page's measurement from the picture), keeps it as the camera's setting through the settings store, and puts the camera back at the start. <paramref name="saved"/> is told the
    /// setting's path as soon as it is kept, before the camera is moved back, so that a failed move back does not hide the change. A click that measures nothing
    /// (an inverted axis, a click at the middle, a share out of range) keeps nothing and leaves the camera where the step put it, so the person can click again.
    /// <paramref name="averageWith"/>: the share the same axis measured turned the other way (the fine measurement turns both ways), kept as the
    /// mean of the two, which cancels an axis that turns unevenly.
    /// </summary>
    public async Task<PtzCalibrationPointResult> PointCalibrationAsync(
        string cameraId, PtzHolder holder, PtzCalibrationAxis axis, double x, double y, double? averageWith, Action<string>? saved, CancellationToken cancellationToken)
    {
        CameraRecord camera = Camera(cameraId);
        CalibrationSession session = HeldCalibration(cameraId, holder);
        if (_calibrationSteps.ContainsKey(cameraId))
        {
            throw StillMoving("A step is still moving the camera. Click when it has stopped.");
        }

        await CalibrationLeaseAsync(cameraId, holder, cancellationToken).ConfigureAwait(false);
        if (session.Axis != axis)
        {
            throw NotStarted($"Move the camera on {AxisName(axis)} first, then click where the old middle of the picture went.");
        }

        // The same corrections as a click to move (AbsoluteStepAsync), so that the share measured is the one a click then uses.
        PtzAxes axes = AxesOf(cameraId);
        (double right, double up) = axes.Apply(x - 0.5, 0.5 - y);
        bool pan = axis == PtzCalibrationAxis.Pan;
        PtzCalibrationReading reading = PtzGeometry.CalibratedShare(session.Sent, pan ? session.Pan.Width : session.Tilt.Width, pan ? right : up, session.ZoomLevel, ZoomCurve(cameraId));
        switch (reading.Fault)
        {
            case PtzCalibrationFault.Inverted:
                throw Inverted(axis, axes);
            case PtzCalibrationFault.Unclear:
                throw new PtzProblemException(
                    StatusCodes.Status422UnprocessableEntity,
                    Problems.PtzCalibrationUnclear,
                    "That click measured nothing",
                    "Click exactly where the old middle of the picture is now. A click at the middle of the picture, or one that gives a share out of range, can't be used. Nothing was kept.");
            default:
                break;
        }

        double one = Math.Round(reading.Share!.Value, 4);
        double share = averageWith is { } other ? Math.Round((one + other) / 2, 4) : one;
        string path = pan ? SettingPaths.PtzViewPanShare : SettingPaths.PtzViewTiltShare;
        SettingsStore store = settings ?? throw new InvalidOperationException("The PTZ calibration needs the settings store.");
        SettingsSaveResult result = store.UpdateCamera(cameraId, new Dictionary<string, JsonElement> { [path] = JsonSerializer.SerializeToElement(share) });
        if (!result.IsSaved)
        {
            throw PtzProblemException.Invalid(path, (result.Problems.Count > 0 ? result.Problems[0].Problem.Message : null) ?? "The share could not be kept. Try again.");
        }

        string measured = AxisName(axis);
        ControlLog.PtzCalibrated(_logger, cameraId, measured, share);
        saved?.Invoke(path);
        await ReturnToCalibrationStartAsync(camera, session, cancellationToken).ConfigureAwait(false);

        // An end that ran meanwhile let the camera go: it is not taken again.
        if (_calibrations.TryUpdate(cameraId, session with { Axis = null, Sent = 0, Moved = false, Touched = time.GetUtcNow() }, session))
        {
            await CalibrationLeaseAsync(cameraId, holder, cancellationToken).ConfigureAwait(false);
        }

        return new PtzCalibrationPointResult(share, one);
    }

    /// <summary>
    /// Ends the calibration: puts the camera back at the start if a step moved it, then ends the session and lets the camera go. The move back is not tied to the
    /// request (a page that closes does not cut it short) and is bounded by <see cref="PtzOptions.CallLimit"/>. When it fails the session and the lease stay, so an
    /// end again can still put the camera back, and the failure is answered. Nothing to end is no failure.
    /// </summary>
    public async Task EndCalibrationAsync(string cameraId, PtzHolder holder)
    {
        if (!_calibrations.TryGetValue(cameraId, out CalibrationSession? session) || session.Holder != holder)
        {
            return;
        }

        // While the camera is still this holder's, or nobody's (a lease that ran out while the person looked): someone who took it meanwhile is never moved back.
        PtzLease? current = leases.Current(cameraId);
        if (session.Moved && (current is null ? !Forgotten(session, time.GetUtcNow()) : current.Holder == holder))
        {
            CameraRecord camera = Camera(cameraId);
            using var bounded = new CancellationTokenSource(options.OpenLimit, time);
            await LeaseAsync(cameraId, holder, PtzLeases.ManualPriority, bounded.Token, turning: false).ConfigureAwait(false);
            await ReturnToCalibrationStartAsync(camera, session, bounded.Token).ConfigureAwait(false);
        }

        DropCalibration(cameraId, session);
        leases.Release(cameraId, holder);
    }

    /// <summary>The problem for an inverted axis, naming the setting that feeds it and whether to turn it on or, when it is on already, off.</summary>
    private static PtzProblemException Inverted(PtzCalibrationAxis axis, PtzAxes axes)
    {
        // The inversions are the person's own directions and the swap comes after them (PtzAxes.Apply): with the axes swapped, the camera's pan is fed by up and down.
        bool leftRight = (axis == PtzCalibrationAxis.Pan) != axes.Swap;
        string setting = leftRight ? SettingPaths.PtzInvertPan : SettingPaths.PtzInvertTilt;
        string label = leftRight ? "Invert left and right" : "Invert up and down";
        bool on = leftRight ? axes.InvertPan : axes.InvertTilt;
        string advice = on
            ? $"\"{label}\" is on for this camera and should not be. Turn it off in its PTZ settings, then calibrate again."
            : $"This camera's {AxisName(axis)} is inverted. Turn on \"{label}\" in its PTZ settings, then calibrate again.";
        return new PtzProblemException(
            StatusCodes.Status422UnprocessableEntity,
            Problems.PtzCalibrationInverted,
            "The camera turned the other way",
            $"The old middle of the picture moved the same way as the camera. {advice} Nothing was kept.",
            new Dictionary<string, object?> { ["setting"] = setting, ["turnOn"] = !on });
    }

    /// <summary>
    /// The session of <paramref name="holder"/> on the camera while its lease is still theirs. A lease that ran out is 409 not started (the session stays until
    /// its timer puts the camera back, so that an end meanwhile still can); one that someone else took ends the session, and answers as any PTZ call does when
    /// the camera is held (409 <c>ptz-busy</c>).
    /// </summary>
    private CalibrationSession HeldCalibration(string cameraId, PtzHolder holder)
    {
        if (!_calibrations.TryGetValue(cameraId, out CalibrationSession? session) || session.Holder != holder)
        {
            throw NotStarted("No calibration of yours runs on this camera. Start it again.");
        }

        PtzLease? current = leases.Current(cameraId);
        if (current is null)
        {
            throw NotStarted("The calibration stopped: no command came for a while, so the camera was let go. Start it again.");
        }

        if (current.Holder == holder)
        {
            return session;
        }

        DropCalibration(cameraId, session);
        throw Busy(current, holder);
    }

    /// <summary>Takes or renews the calibration's lease, and sets its timer for when the lease would run out.</summary>
    private async Task CalibrationLeaseAsync(string cameraId, PtzHolder holder, CancellationToken cancellationToken)
    {
        PtzLease lease = await LeaseAsync(cameraId, holder, PtzLeases.ManualPriority, cancellationToken, options.CalibrationLease).ConfigureAwait(false);
        ArmCalibration(cameraId, lease.ExpiresAt - time.GetUtcNow());
    }

    private void ArmCalibration(string cameraId, TimeSpan due)
    {
        // A tick after the lease's end, so that the lease is gone when the timer looks.
        TimeSpan when = (due > TimeSpan.Zero ? due : TimeSpan.Zero) + options.TickInterval;
        _calibrationTimers.GetOrAdd(cameraId, id => time.CreateTimer(_ => _ = CalibrationLeaseEndedAsync(id), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan))
            .Change(when, Timeout.InfiniteTimeSpan);
    }

    private void DropCalibration(string cameraId, CalibrationSession session)
    {
        if (_calibrations.TryRemove(new KeyValuePair<string, CalibrationSession>(cameraId, session)) && _calibrationTimers.TryRemove(cameraId, out ITimer? timer))
        {
            timer.Dispose();
        }
    }

    /// <summary>
    /// The calibration's lease may have run out (the person left without an end). Still held by them, by a command since: wait for its new end. Held by someone
    /// else: the session ends and the camera is theirs. Held by nobody: the camera is put back at the start, under the box's own lease, which gives way to anyone
    /// who takes the camera meanwhile; then the session ends.
    /// </summary>
    private async Task CalibrationLeaseEndedAsync(string cameraId)
    {
        if (Volatile.Read(ref _closed) != 0 || !_calibrations.TryGetValue(cameraId, out CalibrationSession? session))
        {
            return;
        }

        PtzLease? current = leases.Current(cameraId);
        if (current is not null && current.Holder == session.Holder)
        {
            ArmCalibration(cameraId, current.ExpiresAt - time.GetUtcNow());
            return;
        }

        if (current is not null || !session.Moved)
        {
            DropCalibration(cameraId, session);
            return;
        }

        PtzHolder box = PtzHolder.System("calibration-return");
        try
        {
            using var bounded = new CancellationTokenSource(options.OpenLimit, time);
            await LeaseAsync(cameraId, box, PtzLeases.SystemPriority, bounded.Token).ConfigureAwait(false);
            await ReturnToCalibrationStartAsync(Camera(cameraId), session, bounded.Token).ConfigureAwait(false);
            ControlLog.PtzCalibrationReturned(_logger, cameraId, "put back");
        }
        catch (Exception failure) when (failure is PtzProblemException or PtzSupersededException or PtzActorDeadException or OperationCanceledException or ObjectDisposedException)
        {
            ControlLog.PtzCalibrationReturned(_logger, cameraId, "not put back: " + (failure is PtzProblemException problem ? problem.Type : "someone took the camera or it did not answer"));
        }
        finally
        {
            leases.Release(cameraId, box);
            DropCalibration(cameraId, session);
        }
    }

    private async Task ReturnToCalibrationStartAsync(CameraRecord camera, CalibrationSession session, CancellationToken cancellationToken)
    {
        using PtzScriptHandle script = await ScriptAsync(camera.Id, cancellationToken, yieldsToMoves: true).ConfigureAwait(false);
        cancellationToken = script.Token;
        IPtz ptz = await OpenAsync(camera, PtzOperation.Center, cancellationToken).ConfigureAwait(false);
        var start = new PtzPoint(session.Start.Pan, session.Start.Tilt, null);
        await CallAsync(camera.Id, PtzOperation.Center, call => ptz.AbsoluteMoveAsync(new PtzPosition(start.Pan, start.Tilt, null), call), cancellationToken).ConfigureAwait(false);
        script.Moved();
        await SettleAsync(camera.Id, ptz, cancellationToken, start).ConfigureAwait(false);
    }

    /// <summary>
    /// The shares of the absolute ranges the camera's widest picture spans, as the absolute move mode uses them: the camera's calibration
    /// (<c>ptz.view_pan_share</c>, <c>ptz.view_tilt_share</c>), else the rough <see cref="PtzGeometry.WidePanShare"/> and <see cref="PtzGeometry.WideTiltShare"/>.
    /// </summary>
    private (double Pan, double Tilt) ViewShares(string cameraId)
    {
        EffectiveSettings? resolved = settings?.Resolve(cameraId).Settings;
        return (resolved?.PtzViewPanShare ?? PtzGeometry.WidePanShare, resolved?.PtzViewTiltShare ?? PtzGeometry.WideTiltShare);
    }

    /// <summary>The camera's zoom curve: measured by its response measurement, else the guess.</summary>
    private NarrowingCurve ZoomCurve(string cameraId) => NarrowingCurve.For(store.Capabilities(cameraId)?.Response);

    /// <summary>The zoom as a share of the camera's absolute zoom range, from a position it reported; null when it gives no zoom or range.</summary>
    private static double? AbsoluteZoomLevel(PtzNode node, PtzPosition position) =>
        position.Zoom is { } zoom && node.AbsoluteZoom is { Width: > 0 } zoomRange ? (zoom - zoomRange.Min) / zoomRange.Width : null;

    private static string AxisName(PtzCalibrationAxis axis) => axis == PtzCalibrationAxis.Pan ? "pan" : "tilt";

    private static PtzProblemException NotStarted(string detail) =>
        new(StatusCodes.Status409Conflict, Problems.PtzCalibrationNotStarted, "No calibration is running", detail);

    /// <summary>A step is still turning the camera: the session goes on, which `moving` tells the page (not the words).</summary>
    private static PtzProblemException StillMoving(string detail) =>
        new(StatusCodes.Status409Conflict, Problems.PtzCalibrationNotStarted, "The camera is still moving", detail, new Dictionary<string, object?> { ["moving"] = true });

    /// <summary>
    /// One camera's calibration: who runs it, where the camera pointed at the start and its zoom, its absolute ranges, and the axis a step has the camera turned
    /// on now with the amount it moved.
    /// </summary>
    private sealed record CalibrationSession(PtzHolder Holder, PtzPoint Start, double? ZoomLevel, PtzSpan Pan, PtzSpan Tilt)
    {
        public PtzCalibrationAxis? Axis { get; init; }

        public double Sent { get; init; }

        public bool Moved { get; init; }

        /// <summary>When the session last started, stepped or measured.</summary>
        public DateTimeOffset Touched { get; init; }
    }

    /// <summary>
    /// A session whose lease ran out longer ago than a camera's idle PTZ session lives (<see cref="PtzOptions.SessionIdle"/>) is forgotten: its start position is
    /// old news, so a start does not go back to it and an end does not move the camera.
    /// </summary>
    private bool Forgotten(CalibrationSession session, DateTimeOffset now) => now - session.Touched > options.SessionIdle;
}
