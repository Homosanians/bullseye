using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;

namespace Bullseye.Control.Host.Ptz;

/// <summary>What click to move's moves were seen to do, as the API shows it.</summary>
/// <param name="Route">How a click and an autotrack step move the camera now: <c>steps</c>, <c>pulses</c> (approximate) or <c>none</c>.</param>
/// <param name="Steps">The camera's steps: <c>unknown</c>, <c>works</c> or <c>ignored</c>.</param>
/// <param name="Pulses">Short timed turns: <c>unknown</c>, <c>works</c> or <c>ignored</c>.</param>
/// <param name="SeenBy">What the verdicts were seen by: <c>position</c> or <c>picture</c>; null before any.</param>
/// <param name="LearnedFrom">The name of another camera of the same model whose record this one starts from; null for its own.</param>
public sealed record PtzStepsView(string Route, string Steps, string Pulses, string? SeenBy, DateTimeOffset? At, string? LearnedFrom);

/// <summary>
/// Click to move's fallback chain: the camera's own step, checked while it has not been seen to work; once more with another of its listed
/// steps when it did not turn; then timed continuous pulses (<see cref="PtzPulse"/>), the last fallback; and when those do not turn it either, nothing: click to
/// move and Follow are hidden. What was seen is kept per camera (<see cref="PtzStepsRecord"/>), and a camera of the same model with no record of its own starts
/// from another's. "Not moved" is judged by the reported position only where the position is known to change (its test found so, or it is untested), and
/// otherwise by the live picture (<see cref="PictureShift"/>); without either the box cannot see "not moved" and trusts the node as before.
/// </summary>
public sealed partial class PtzService
{
    /// <summary>The record a camera's moves are routed by: its own, else a same-model camera's "steps ignored" (data, never a vendor branch).</summary>
    private (PtzStepsRecord? Record, string? LearnedFrom) StepsRecordOf(CameraRecord camera, PtzCapabilities caps)
    {
        if (caps.Steps is { } own)
        {
            return (own, null);
        }

        if (string.IsNullOrWhiteSpace(camera.Model))
        {
            return (null, null);
        }

        foreach (CameraRecord other in cameras.List())
        {
            if (other.Id == camera.Id
                || !string.Equals(other.Manufacturer, camera.Manufacturer, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(other.Model, camera.Model, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Only a verdict that was really seen: by the picture, or by a position its test found changes (never a frozen one's "not moved").
            PtzCapabilities? theirs = store.Capabilities(other.Id);
            if (theirs?.Steps is { Steps: PtzStepVerdict.Ignored } seen && (seen.SeenBy == "picture" || theirs is { Tested: true, CanReportPosition: true }))
            {
                // Only the steps are taken over: the pulses are checked on this camera itself.
                return (new PtzStepsRecord { Steps = PtzStepVerdict.Ignored, SeenBy = seen.SeenBy, At = seen.At }, other.Name);
            }
        }

        return (null, null);
    }

    /// <summary>
    /// How a click to move and an autotrack step move the camera now, from what it lists and what it was seen to do: the one switch point of the fallback (to
    /// take pulses out, this is where they go).
    /// </summary>
    public PtzStepRoute Route(string cameraId)
    {
        CameraRecord camera = Camera(cameraId);
        return RouteOf(camera, Effective(camera, store.Capabilities(cameraId) ?? PtzCapabilities.Untested)).Route;
    }

    private (PtzStepRoute Route, PtzStepsRecord? Record, string? LearnedFrom) RouteOf(CameraRecord camera, PtzCapabilities caps)
    {
        (PtzStepsRecord? record, string? from) = StepsRecordOf(camera, caps);
        EffectiveSettings? resolved = settings?.Resolve(camera.Id).Settings;
        PtzStepSpaces? spaces = caps.Node is { } node
            ? new PtzStepSpaces(node.RelativeFov, node.RelativePanTilt, node.Absolute && (caps.CanReportPosition || !caps.Tested), resolved?.PtzViewPanShare is not null && resolved.PtzViewTiltShare is not null)
            : null;
        bool hasStep = spaces is { } listed
            && (PtzStepChoice.Choose(MoveMode(camera.Id), listed) != PtzStepKind.Unsupported || record?.WorkingStep is { } worked && Listed(listed, worked));
        return (PtzPulse.Route(caps.Node, caps, record, hasStep), record, from);
    }

    /// <summary>
    /// The capabilities click to move is routed by: a test's "does not move" does not take it away (a test can fail on a camera whose
    /// controls work), only what a click was seen to do; Follow keeps the test's verdict (2026-11-15).
    /// </summary>
    private static PtzCapabilities ClickCaps(PtzCapabilities caps) => caps with { CanMove = true };

    private PtzStepsView StepsView(CameraRecord camera, PtzCapabilities caps)
    {
        (PtzStepRoute route, PtzStepsRecord? record, string? from) = RouteOf(camera, caps);
        return new PtzStepsView(
            route.ToString().ToLowerInvariant(),
            (record?.Steps ?? PtzStepVerdict.Unknown).ToString().ToLowerInvariant(),
            (record?.Pulses ?? PtzStepVerdict.Unknown).ToString().ToLowerInvariant(),
            record?.SeenBy,
            record is null || (record.Steps == PtzStepVerdict.Unknown && record.Pulses == PtzStepVerdict.Unknown) ? null : record.At,
            from);
    }

    /// <summary>
    /// "Try steps again": the camera's record is cleared, and it takes no other camera's of its model either, so its next click tries its steps. A click's
    /// chain still running does not write over it (<see cref="Keep"/>).
    /// </summary>
    public async Task<PtzCapabilitiesView> ResetStepsAsync(string cameraId, CancellationToken cancellationToken)
    {
        _ = Camera(cameraId);
        _stepResets.AddOrUpdate(cameraId, 1, (_, was) => was + 1);
        store.SaveSteps(cameraId, PtzStepsRecord.Cleared(time.GetUtcNow()));
        return await CapabilitiesAsync(cameraId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>How many times each camera's record was cleared by "Try steps again": a chain begun before the last one writes nothing.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> _stepResets = new(StringComparer.Ordinal);

    private long ResetsOf(string cameraId) => _stepResets.TryGetValue(cameraId, out long count) ? count : 0;

    /// <summary>Whether the camera's node lists the step <paramref name="kind"/>.</summary>
    private static bool Listed(PtzStepSpaces spaces, PtzStepKind kind) => kind switch
    {
        PtzStepKind.Fov => spaces.Fov,
        PtzStepKind.Relative => spaces.Relative,
        PtzStepKind.Absolute => spaces.Absolute,
        _ => false,
    };

    /// <summary>
    /// A "not moved" counts only from the picture or from a position known to change (the test found so): a position that stayed on an untested camera may
    /// be frozen (2026-11-15), so it is no verdict.
    /// </summary>
    private static bool? Credible(bool? turned, string by, PtzCapabilities caps) =>
        turned == false && by == "position" && !(caps.Tested && caps.CanReportPosition) ? null : turned;

    /// <summary>The steps of the camera's node in the auto order, for the retry: the one chosen first, then the others it lists.</summary>
    private static IEnumerable<PtzStepKind> OtherSteps(PtzStepSpaces spaces, PtzStepKind first)
    {
        foreach (PtzStepKind kind in new[] { PtzStepKind.Fov, PtzStepKind.Relative, PtzStepKind.Absolute })
        {
            if (Listed(spaces, kind) && kind != first)
            {
                yield return kind;
            }
        }
    }

    /// <summary>
    /// The chain itself, inside the caller's script (<paramref name="script"/> is told each move). <paramref name="always"/> checks every move whatever the
    /// record says, and starts from the steps: the self-test's check.
    /// </summary>
    private async Task<PtzActionResult> ClickChainAsync(CameraRecord camera, PtzCapabilities caps, IPtz ptz, double x, double y, double? zoomStep, bool always, Action moved, CancellationToken cancellationToken)
    {
        string id = camera.Id;
        PtzNode node = ptz.Node;
        (PtzStepsRecord? record, _) = StepsRecordOf(camera, caps);
        PtzStepSpaces spaces = StepSpaces(id, node, caps);
        PtzStepKind first = PtzStepChoice.Choose(MoveMode(id), spaces);
        if (first == PtzStepKind.Unsupported && always)
        {
            // The self-test checks what the camera lists, whatever the move mode chosen.
            first = PtzStepChoice.Choose(PtzMoveMode.Auto, spaces);
        }

        PtzStepRoute route = always
            ? first != PtzStepKind.Unsupported ? PtzStepRoute.Steps : node.ContinuousPan is not null ? PtzStepRoute.Pulses : PtzStepRoute.None
            : PtzPulse.Route(NodeFacts(node), ClickCaps(caps), record, first != PtzStepKind.Unsupported);
        if (route == PtzStepRoute.None)
        {
            throw CannotTurn(record);
        }

        long begun = ResetsOf(id);
        PtzStepsRecord seen = record ?? new PtzStepsRecord();
        if (route == PtzStepRoute.Steps)
        {
            // The step seen to work goes first; the one it was retried after is never sent again unchecked.
            PtzStepKind kind = !always && seen.Steps == PtzStepVerdict.Works && seen.WorkingStep is { } worked && Listed(spaces, worked) ? worked : first;
            bool check = always || seen.Steps != PtzStepVerdict.Works || (seen.WorkingStep is { } known && known != kind);
            double expected = Math.Max(Math.Abs(x - 0.5), Math.Abs(0.5 - y));
            MoveCheck? before = check ? await BeginCheckAsync(id, ptz, caps, cancellationToken).ConfigureAwait(false) : null;
            PtzActionResult result = await RealStepAsync(camera, caps, ptz, kind, x, y, zoomStep, moved, cancellationToken).ConfigureAwait(false);
            if (before is null)
            {
                return result;
            }

            (bool? turned, string by) = await TurnedAsync(id, ptz, before, StepWait(caps), expected, cancellationToken).ConfigureAwait(false);
            turned = Credible(turned, by, caps);
            if (turned is null)
            {
                // Without a position that changes and without a picture that can tell, the box cannot see "not moved": the node is trusted, as before.
                return result;
            }

            if (turned == true)
            {
                if (seen.Steps != PtzStepVerdict.Works || seen.WorkingStep != kind)
                {
                    Keep(id, seen with { Steps = PtzStepVerdict.Works, WorkingStep = kind, StepsMissed = 0, SeenBy = by }, begun, "steps", by, "turned");
                }

                return result;
            }

            // Once more, with another step the camera lists (the field-of-view space, the generic one, an absolute move): a camera may honour one and not
            // another. Both missing is the confirmation; a single step missing once waits for the next click to confirm it.
            bool confirmed = seen.StepsMissed >= 1;
            foreach (PtzStepKind other in OtherSteps(spaces, kind).Take(1))
            {
                MoveCheck again = await BeginCheckAsync(id, ptz, caps, cancellationToken).ConfigureAwait(false);
                PtzActionResult retried;
                try
                {
                    retried = await RealStepAsync(camera, caps, ptz, other, x, y, zoomStep, moved, cancellationToken).ConfigureAwait(false);
                }
                catch (PtzProblemException refused) when (refused.Status == StatusCodes.Status422UnprocessableEntity)
                {
                    break;
                }

                (bool? turnedAgain, string againBy) = await TurnedAsync(id, ptz, again, StepWait(caps), expected, cancellationToken).ConfigureAwait(false);
                turnedAgain = Credible(turnedAgain, againBy, caps);
                if (turnedAgain == true)
                {
                    Keep(id, seen with { Steps = PtzStepVerdict.Works, WorkingStep = other, StepsMissed = 0, SeenBy = againBy }, begun, "steps", againBy, "turned");
                    return retried;
                }

                if (turnedAgain is null)
                {
                    return retried;
                }

                confirmed = true;
            }

            if (!confirmed)
            {
                Keep(id, seen with { StepsMissed = seen.StepsMissed + 1, SeenBy = by }, begun, "steps", by, "missed once");
                return result;
            }

            seen = seen with { Steps = PtzStepVerdict.Ignored, WorkingStep = null, StepsMissed = 0, SeenBy = by };
            Keep(id, seen, begun, "steps", by, "ignored");
            if (node.ContinuousPan is null)
            {
                return new PtzActionResult(true, false, "The camera took the move but did not turn, and it has no other move to try.", Method: result.Method);
            }
        }

        PtzPulsePlan? plan = PulsePlan(id, caps, x, y);
        if (plan is null)
        {
            return new PtzActionResult(true, true, "The point is the middle of the picture already.", Method: "pulse");
        }

        const string Approximate = "The camera turned for a moment toward the point: its steps do not turn it, so how far it goes is approximate.";
        bool checkPulse = always || seen.Pulses != PtzStepVerdict.Works;
        MoveCheck? start = checkPulse ? await BeginCheckAsync(id, ptz, caps, cancellationToken).ConfigureAwait(false) : null;
        await SendPulseAsync(id, ptz, plan, cancellationToken).ConfigureAwait(false);
        moved();
        if (start is not null)
        {
            double expected = Math.Max(Math.Abs(plan.PanImageSpeed), Math.Abs(plan.TiltImageSpeed)) * plan.Length.TotalSeconds;
            (bool? turned, string by) = await TurnedAsync(id, ptz, start, caps.Response?.ContinuousDelay ?? AutotrackFigures.CommandDelay, expected, cancellationToken).ConfigureAwait(false);

            // "Nothing turns it" takes click to move and Follow away, so it needs strong evidence, twice: the picture, or a position the test found changes.
            turned = Credible(turned, by, caps);
            if (turned == false && seen.PulsesMissed < 1)
            {
                Keep(id, seen with { PulsesMissed = seen.PulsesMissed + 1, SeenBy = by }, begun, "pulse", by, "missed once");
                return new PtzActionResult(true, false, Approximate, Method: "pulse");
            }

            if (turned == false)
            {
                Keep(id, seen with { Pulses = PtzStepVerdict.Ignored, PulsesMissed = 0, SeenBy = by }, begun, "pulse", by, "ignored");
                return new PtzActionResult(true, false, "The camera took the move but did not turn, by its steps or by short turns, so click to move and Follow are off for it.", Method: "pulse");
            }

            if (turned == true && seen.Pulses != PtzStepVerdict.Works)
            {
                Keep(id, seen with { Pulses = PtzStepVerdict.Works, PulsesMissed = 0, SeenBy = by }, begun, "pulse", by, "turned");
            }
        }

        return new PtzActionResult(true, false, Approximate, Method: "pulse");
    }

    /// <summary>
    /// Writes what a chain saw, unless "Try steps again" cleared the record after it began (<paramref name="begun"/> is the count of resets then): the
    /// person's reset wins over a click's verdict still on its way.
    /// </summary>
    private void Keep(string cameraId, PtzStepsRecord record, long begun, string kind, string by, string verdict)
    {
        if (ResetsOf(cameraId) != begun)
        {
            return;
        }

        store.SaveSteps(cameraId, record with { At = time.GetUtcNow() });
        ControlLog.PtzStepChecked(_logger, cameraId, kind, by, verdict);
    }

    private static PtzProblemException CannotTurn(PtzStepsRecord? record) => record?.Pulses == PtzStepVerdict.Ignored
        ? PtzProblemException.Unsupported("This camera can't turn on a click", "It took its steps and short turns and did not turn. Try steps again in its PTZ settings once the camera is fixed.")
        : PtzProblemException.Unsupported("This camera can't turn on a click", "It has no pan or tilt move that works.");

    /// <summary>How long a step is given before it is looked at: the measured step time, else the standard one.</summary>
    private static TimeSpan StepWait(PtzCapabilities caps) => caps.Response?.StepTime ?? AutotrackFigures.StepTime;

    /// <summary>The camera's step of <paramref name="kind"/> to the point, inside the caller's script.</summary>
    private async Task<PtzActionResult> RealStepAsync(CameraRecord camera, PtzCapabilities caps, IPtz ptz, PtzStepKind kind, double x, double y, double? zoomStep, Action moved, CancellationToken cancellationToken)
    {
        string cameraId = camera.Id;
        if (kind == PtzStepKind.Absolute)
        {
            return await AbsoluteStepCoreAsync(cameraId, ptz, x, y, moved, cancellationToken).ConfigureAwait(false);
        }

        PtzNode node = ptz.Node;
        double? zoomLevel = await ZoomLevelAsync(cameraId, ptz, caps, cancellationToken).ConfigureAwait(false);
        PtzRelativeSpaces spaces = kind == PtzStepKind.Fov ? Spaces(node) : Spaces(node) with { FovPan = null, FovTilt = null, FovZoom = null };
        PtzCenterPlan plan = PtzGeometry.Center(x, y, zoomStep, spaces, zoomLevel, ZoomCurve(cameraId))
            ?? throw PtzProblemException.Unsupported("This camera can't center on a point", "It has no relative move for pan and tilt.");
        (double centerPan, double centerTilt) = AxesOf(cameraId).Apply(plan.Pan, plan.Tilt);
        ControlLog.PtzStepSent(_logger, cameraId, "relative", centerPan, centerTilt, plan.Zoom, plan.Fov ? PtzMessages.PanTiltFovSpace : node.RelativePanTiltSpace ?? PtzMessages.PanTiltTranslationGeneric);
        await CallAsync(cameraId, PtzOperation.Center, token => ptz.RelativeMoveAsync(new PtzRelativeMove(centerPan, centerTilt, plan.Zoom, plan.Fov), token), cancellationToken).ConfigureAwait(false);
        moved();
        string how = plan.Fov
            ? "The move used the camera's field-of-view space."
            : plan.ZoomAssumed
                ? "The move is a calibrated share of the camera's range, taking the camera as zoomed out; how far it goes varies by camera."
                : "The move is a calibrated share of the camera's range, scaled by the zoom; how far it goes varies by camera.";
        if (plan.ZoomIgnored)
        {
            how += " This camera has no relative zoom, so the zoom step was left out.";
        }

        return new PtzActionResult(true, false, how, Method: plan.Method);
    }

    /// <summary>The pulse that brings the point (0..1 from the top left) to the middle, by the camera's speeds (<see cref="PtzPulse.Speeds"/>).</summary>
    private PtzPulsePlan? PulsePlan(string cameraId, PtzCapabilities caps, double x, double y)
    {
        EffectiveSettings? resolved = settings?.Resolve(cameraId).Settings;
        (IReadOnlyList<SpeedStep> horizontal, IReadOnlyList<SpeedStep> vertical) = PtzPulse.Speeds(caps.Response, resolved?.PtzViewPanShare, resolved?.PtzViewTiltShare, resolved?.PtzSwapAxes == true);
        bool diagonal = !(caps.Tested && !caps.CanMoveDiagonally);
        return PtzPulse.Plan(x - 0.5, 0.5 - y, horizontal, vertical, diagonal);
    }

    /// <summary>
    /// One pulse inside the caller's script: the continuous move (the person's axis corrections applied, as for every move), the pulse's length, and a stop.
    /// A script stopped under it (a person's move, a stop) ends it there: their command takes the camera, and the camera's own timeout bounds the move.
    /// </summary>
    private async Task SendPulseAsync(string cameraId, IPtz ptz, PtzPulsePlan plan, CancellationToken cancellationToken)
    {
        PtzNode node = ptz.Node;
        (double pan, double tilt) = AxesOf(cameraId).Apply(plan.Pan, plan.Tilt);
        double sentPan = Scale(pan, node.ContinuousPan);
        double sentTilt = Scale(tilt, node.ContinuousTilt ?? node.ContinuousPan);
        ControlLog.PtzPulseSent(_logger, cameraId, sentPan, sentTilt, (long)plan.Length.TotalMilliseconds);
        await CallAsync(cameraId, PtzOperation.Center, call => ptz.ContinuousMoveAsync(sentPan, sentTilt, 0, plan.Length, call), cancellationToken).ConfigureAwait(false);
        try
        {
            await options.Pause(plan.Length, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Stopped however the pause ended (a person's move or stop took the camera, the caller gave up): still inside the script, so the next
            // command starts after it; bounded on its own, as the camera loop's stops are.
            using var bound = new CancellationTokenSource(options.StopSendTimeout, time);
            try
            {
                await CallAsync(cameraId, PtzOperation.Stop, call => ptz.StopAsync(true, false, call), bound.Token).ConfigureAwait(false);
            }
            catch (PtzProblemException) when (cancellationToken.IsCancellationRequested)
            {
                // The camera's own timeout ends the pulse; the cancellation is what the caller hears.
            }
        }
    }

    /// <summary>
    /// An autotrack step as a pulse (the follow's route is <see cref="PtzStepRoute.Pulses"/>): the controller planned it, and its own motion is that plan, so it
    /// is sent as planned, through a script at the holder's priority. Not checked: the route was picked from what was seen.
    /// </summary>
    public async Task<PtzActionResult> PulseAsync(string cameraId, PtzHolder holder, PtzPulsePlan plan, int priority, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        CameraRecord camera = Camera(cameraId);
        await LeaseAsync(cameraId, holder, priority, cancellationToken).ConfigureAwait(false);
        IPtz opened = await OpenAsync(camera, PtzOperation.Center, cancellationToken).ConfigureAwait(false);
        if (opened.Node.ContinuousPan is null)
        {
            throw PtzProblemException.Unsupported("This camera doesn't pan or tilt on request", "It takes no continuous move.");
        }

        using PtzScriptHandle script = await ScriptAsync(cameraId, cancellationToken, yieldsToMoves: true).ConfigureAwait(false);
        IPtz ptz = await OpenAsync(camera, PtzOperation.Center, script.Token).ConfigureAwait(false);
        await SendPulseAsync(cameraId, ptz, plan, script.Token).ConfigureAwait(false);
        script.Moved();
        return new PtzActionResult(true, false, "The camera turned for a moment.", Method: "pulse");
    }

    /// <summary>
    /// An autotrack zoom (1k Task 12): a continuous zoom at <paramref name="velocity"/> (-1..1 of the camera's zoom range, in positive) for
    /// <paramref name="length"/>, then the zoom stops, through a script at the holder's priority as a pulse is. Timed here, not by the camera's own timeout, which
    /// some cameras round to whole seconds. A person's command stops the script and takes the camera. <paramref name="started"/> runs once the camera took the
    /// zoom, before its time runs: autotrack tells the AI host the zoom's motion then, and never for a zoom the camera refused. A stop the camera does not take
    /// after the zoom's time is no failure: the zoom happened, and the camera's own timeout ends it.
    /// </summary>
    public async Task<PtzActionResult> ZoomForAsync(string cameraId, PtzHolder holder, double velocity, TimeSpan length, int priority, CancellationToken cancellationToken, Func<Task>? started = null)
    {
        CameraRecord camera = Camera(cameraId);
        await LeaseAsync(cameraId, holder, priority, cancellationToken).ConfigureAwait(false);
        IPtz opened = await OpenAsync(camera, PtzOperation.Zoom, cancellationToken).ConfigureAwait(false);
        if (opened.Node.ContinuousZoom is not { } range)
        {
            throw PtzProblemException.Unsupported("This camera doesn't zoom on request", "It takes no continuous zoom.");
        }

        using PtzScriptHandle script = await ScriptAsync(cameraId, cancellationToken, yieldsToMoves: true).ConfigureAwait(false);
        IPtz ptz = await OpenAsync(camera, PtzOperation.Zoom, script.Token).ConfigureAwait(false);
        double sent = Scale(velocity, range);
        await CallAsync(cameraId, PtzOperation.Zoom, call => ptz.ContinuousMoveAsync(0, 0, sent, length, call), script.Token).ConfigureAwait(false);
        script.Moved();
        try
        {
            if (started is not null)
            {
                await started().ConfigureAwait(false);
            }

            await options.Pause(length, script.Token).ConfigureAwait(false);
        }
        finally
        {
            // Stopped however the pause ended, inside the script, bounded on its own: the zoom only, as nothing else was moving.
            using var bound = new CancellationTokenSource(options.StopSendTimeout, time);
            try
            {
                await CallAsync(cameraId, PtzOperation.Stop, call => ptz.StopAsync(false, true, call), bound.Token).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is PtzProblemException or OperationCanceledException)
            {
                // The camera's own timeout ends the zoom: what the caller hears is the zoom (done, or cut by the cancellation), not the stop.
                ControlLog.PtzStopFailed(_logger, cameraId, failure is PtzProblemException problem ? problem.Type : "no answer in time");
            }
        }

        return new PtzActionResult(true, false, "The camera zoomed for a moment.", Method: "zoom");
    }

    /// <summary>Where the camera was before a move, by its position where that is known to change, and by its picture where the AI host has one.</summary>
    private sealed record MoveCheck(PtzPoint? Position, PictureSample? Picture);

    /// <summary>
    /// The reported position counts only where it is known to change: the test found so, or the camera is untested (a position that is
    /// frozen says nothing of whether the camera turned).
    /// </summary>
    private static bool PositionCounts(PtzCapabilities caps) => !caps.Tested || caps.CanReportPosition;

    private async Task<MoveCheck> BeginCheckAsync(string cameraId, IPtz ptz, PtzCapabilities caps, CancellationToken cancellationToken)
    {
        PtzPoint? position = null;
        if (PositionCounts(caps) && await TryStatusAsync(cameraId, ptz, cancellationToken).ConfigureAwait(false) is { Position: { } at })
        {
            position = Point(at);
        }

        return new MoveCheck(position, await PictureAsync(cameraId, cancellationToken).ConfigureAwait(false));
    }

    private async Task<PictureSample?> PictureAsync(string cameraId, CancellationToken cancellationToken)
    {
        if (pictures is null)
        {
            return null;
        }

        try
        {
            return await pictures.PictureAsync(cameraId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether the camera turned since <paramref name="before"/>, and what saw it: the position, read until it changes or holds still after at least
    /// <paramref name="wait"/>; where it did not change (or is not counted), the picture, taken after the wait. Null when neither can tell.
    /// </summary>
    private async Task<(bool? Turned, string By)> TurnedAsync(string cameraId, IPtz ptz, MoveCheck before, TimeSpan wait, double expectedShare, CancellationToken cancellationToken)
    {
        // Real time: the picture comes from real frames, whatever clock the box runs its timers on.
        long begun = System.Diagnostics.Stopwatch.GetTimestamp();
        bool? byPosition = null;
        if (before.Position is { } start)
        {
            // Read until it is somewhere else, every poll of the verify reads (about 3.6 s on a real box): a camera that starts late still shows. All of them
            // where it was is "not moved", which costs those seconds only while the camera's record is unknown.
            for (int attempt = 0; attempt < options.VerifyAttempts; attempt++)
            {
                PtzStatus? status = await TryStatusAsync(cameraId, ptz, cancellationToken).ConfigureAwait(false);
                if (status?.Position is not { } position)
                {
                    byPosition = null;
                    break;
                }

                if (!PtzGeometry.Within(Point(position), start, StillWithin, StillWithin))
                {
                    byPosition = true;
                    break;
                }

                byPosition = false;
                await options.Pause(options.VerifyPoll, cancellationToken).ConfigureAwait(false);
            }

            if (byPosition == true)
            {
                return (true, "position");
            }
        }

        if (before.Picture is { } earlier && await PictureVerdictAsync(cameraId, earlier, wait - System.Diagnostics.Stopwatch.GetElapsedTime(begun), cancellationToken, expectedShare).ConfigureAwait(false) is { } turned)
        {
            return (turned, "picture");
        }

        return (byPosition, "position");
    }

    /// <summary>
    /// Whether the live picture turned since <paramref name="earlier"/>, after <paramref name="wait"/> more (real time: the picture comes from real frames);
    /// null when no newer picture came or the two cannot be compared.
    /// </summary>
    /// <summary>How many polls a picture fresh enough is waited for (about three seconds on a real box).</summary>
    private const int PictureTries = 10;

    private async Task<bool?> PictureVerdictAsync(string cameraId, PictureSample earlier, TimeSpan wait, CancellationToken cancellationToken, double? expectedShare = null)
    {
        // Only a frame decoded once the move had time to show counts: the frames' times are on the box's corrected clock, the wall clock here (the box's
        // timers may run on another in a test), and a live picture comes a decode late, so an older frame would say "not moved" of a camera that turned.
        DateTimeOffset notBefore = DateTimeOffset.UtcNow + (wait > TimeSpan.Zero ? wait : TimeSpan.Zero);
        if (wait > TimeSpan.Zero)
        {
            await options.Pause(wait, cancellationToken).ConfigureAwait(false);
        }

        // A few tries, a poll apart; none fresh enough is no verdict, and the camera is trusted as before.
        for (int attempt = 0; attempt < PictureTries; attempt++)
        {
            if (await PictureAsync(cameraId, cancellationToken).ConfigureAwait(false) is { } later && later.At > earlier.At && later.At >= notBefore)
            {
                return PictureShift.Moved(earlier, later, expectedShare);
            }

            await options.Pause(options.VerifyPoll, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }
}
