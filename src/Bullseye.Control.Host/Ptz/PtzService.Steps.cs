using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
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
    /// What a click's chain has done so far, for the end of its <see cref="PtzOptions.ClickBudget"/>: the time left (real time, as its checks), the record it
    /// began from and the stage whose move was sent and not yet judged.
    /// </summary>
    private sealed class ClickRun(TimeSpan budget, PtzHolder? holder)
    {
        /// <summary>Who clicked: a click of someone who took the camera from them is not held back by this one. Null for the self-test.</summary>
        public PtzHolder? Holder { get; } = holder;

        /// <summary>A newer click waits to see whether this one's step is answered in time.</summary>
        public volatile bool NewerWaiting;

        private readonly long _started = System.Diagnostics.Stopwatch.GetTimestamp();

        public TimeSpan Left => budget - System.Diagnostics.Stopwatch.GetElapsedTime(_started);

        /// <summary>Whether <paramref name="need"/> is left: a later stage that would not fit is left to the next click rather than cut.</summary>
        public bool Fits(TimeSpan need) => Left >= need;

        /// <summary>
        /// "landing" while a checked step is sent and not answered yet, "steps" while one that landed waits for its verdict, "pulse" while a pulse does; null
        /// otherwise (before anything was sent).
        /// </summary>
        public string? Pending { get; set; }

        public PtzStepsRecord Seen { get; set; } = new();

        public string? Method { get; set; }

        /// <summary>Whether a move went to the camera: a chain cut after one says the camera took it.</summary>
        public bool Moved { get; set; }

        /// <summary>What saw this click's step not turn (picture or position), for a miss kept when the click ends; null before that.</summary>
        public string? SeenBy { get; set; }

        /// <summary>The step this click sent that the camera has not answered within the send bound; null otherwise.</summary>
        public SentMove? Unanswered { get; set; }

        /// <summary>This click's step was given up on: not answered and not seen to turn. A short turn seen to work then settles it (<see cref="SilentVerdict"/>).</summary>
        public bool Silent { get; set; }

        /// <summary>How long this click's last step took to answer, when it answered within the send bound; null otherwise.</summary>
        public TimeSpan? SendTook { get; set; }
    }

    /// <summary>A move sent inside a script: its call, and the way to give it up, which cancels the request and so closes its connection.</summary>
    private sealed class SentMove(Task sending, CancellationTokenSource cap)
    {
        private readonly long _began = System.Diagnostics.Stopwatch.GetTimestamp();

        public Task Sending => sending;

        public TimeSpan Age => System.Diagnostics.Stopwatch.GetElapsedTime(_began);

        public void Abandon()
        {
            try
            {
                cap.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Its call is over.
            }
        }
    }

    /// <summary>The click running on each camera: while its step is unanswered, another click does not take over from it (<see cref="WaitForRunningClickAsync"/>).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ClickRun> _runningClicks = new(StringComparer.Ordinal);

    /// <summary>A step answered in time while a newer click waits on it: the newer click takes over, as it always has on a camera that answers.</summary>
    private static void YieldToNewerClick(ClickRun run, SentMove? late)
    {
        if (late is null && run.NewerWaiting)
        {
            throw new PtzSupersededException();
        }
    }

    /// <summary>
    /// A new click while the same person's click is running. A step that is answered within the send bound leaves things as ever: the newer click takes over. One
    /// that is not is still being judged, and taking over would leave it unjudged and the camera blocked (the fence camera, 2026-11-18), so the new click is told
    /// to wait and the running one goes on undisturbed. A holder who took the lease from the running click (a person over autotrack) is not held back.
    /// </summary>
    private async Task WaitForRunningClickAsync(string cameraId, PtzHolder holder, CancellationToken cancellationToken)
    {
        if (!_runningClicks.TryGetValue(cameraId, out ClickRun? running) || running.Holder is { } owner && !owner.SameOwner(holder))
        {
            return;
        }

        if (running.Unanswered is null && _landingSteps.TryGetValue(cameraId, out Task? sending) && !sending.IsCompleted)
        {
            // If that step is answered in time this click takes over, so the running one is told now and does not go on to judge it.
            running.NewerWaiting = true;
            try
            {
                await sending.WaitAsync(options.SendTimeout, TimeProvider.System, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Not answered within the bound, or its call failed: seen below.
            }
        }

        bool stillOpen = running.Unanswered is not null || (_landingSteps.TryGetValue(cameraId, out Task? open) && !open.IsCompleted);
        if (stillOpen && _runningClicks.TryGetValue(cameraId, out ClickRun? now) && ReferenceEquals(now, running))
        {
            throw ClickStillRunning();
        }
    }

    /// <summary>The 409 for a click that came while another is still judging its step, or while a step has not landed: the page says an action is still running.</summary>
    private static PtzProblemException ClickStillRunning() => new(
        StatusCodes.Status409Conflict,
        Problems.PtzBusy,
        "The camera is still moving",
        "A step is still moving the camera. Wait for it to stop.",
        new Dictionary<string, object?> { ["heldBy"] = "action", ["retryAfterSeconds"] = 3 });

    /// <summary>Until when (a <see cref="System.Diagnostics.Stopwatch"/> time) a step given up on could still land on each camera: a turn seen before then may be that step's.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> _mayLandUntil = new(StringComparer.Ordinal);

    private bool StepMayStillLand(string cameraId) =>
        _mayLandUntil.TryGetValue(cameraId, out long until) && System.Diagnostics.Stopwatch.GetTimestamp() < until;

    /// <summary>
    /// Gives up on a step the camera does not answer: its request is cancelled, which closes its connection and frees the camera's service, and the next call goes
    /// out on a new connection. The camera may still apply it, so until the call limit it could have been answered by, the camera loop owes one more stop.
    /// </summary>
    private void GiveUp(string cameraId, SentMove late, Action<Task>? mayStillLand)
    {
        TimeSpan left = options.CallLimit - late.Age;
        ControlLog.PtzStepAbandoned(_logger, cameraId, (long)late.Age.TotalMilliseconds);
        late.Abandon();
        if (left > TimeSpan.Zero)
        {
            _mayLandUntil[cameraId] = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(left.TotalSeconds * System.Diagnostics.Stopwatch.Frequency);
            mayStillLand?.Invoke(Task.Delay(left, TimeProvider.System));
        }
    }

    /// <summary>
    /// The chain itself, inside the caller's script (<paramref name="moved"/> is told each move, <paramref name="mayStillLand"/> a pulse it gave up on), bounded
    /// by <paramref name="budget"/> (2026-11-16): a chain cut by it answers what it saw instead of a 504, and a step that landed and had not been judged yet counts
    /// as missed once, so that clicks on a slow camera still move on to the pulses; a step still unanswered is no verdict. <paramref name="always"/> checks every
    /// move whatever the record says, and starts from the steps: the self-test's check.
    /// </summary>
    private async Task<PtzActionResult> ClickChainAsync(CameraRecord camera, PtzCapabilities caps, IPtz ptz, double x, double y, double? zoomStep, bool always, TimeSpan budget, PtzHolder? holder, Action moved, Action<Task>? mayStillLand, CancellationToken cancellationToken)
    {
        var run = new ClickRun(budget > TimeSpan.Zero ? budget : TimeSpan.Zero, holder);
        using var limit = new CancellationTokenSource(run.Left > TimeSpan.Zero ? run.Left : TimeSpan.Zero, TimeProvider.System);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        long begun = ResetsOf(camera.Id);
        if (_landingSteps.TryGetValue(camera.Id, out Task? earlier) && !earlier.IsCompleted)
        {
            // An earlier click's step has not landed yet (2026-11-16 review): a step sent now would move the camera twice. It is waited for, within this
            // click's budget; one still not landed by then is the camera still moving.
            try
            {
                await earlier.WaitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (limit.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw ClickStillRunning();
            }
            catch (Exception) when (!linked.IsCancellationRequested)
            {
                // Its answer failed or its call was given up on at the call limit: whether it landed is unknown, and its call is over.
            }
        }

        _runningClicks[camera.Id] = run;
        try
        {
            return await ClickChainCoreAsync(camera, caps, ptz, x, y, zoomStep, always, run, begun, () => { run.Moved = true; moved(); }, mayStillLand, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return ChainCut(camera.Id, ptz.Node, run, begun);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && run.Unanswered is { Sending.IsCompleted: false })
        {
            // A person's move or stop took over while the step was unanswered: no verdict, as a takeover is no evidence (PR 335 review), and the request is given
            // up on so that the camera can serve their command.
            GiveUp(camera.Id, run.Unanswered, mayStillLand);
            throw;
        }
        finally
        {
            _runningClicks.TryRemove(new KeyValuePair<string, ClickRun>(camera.Id, run));
        }
    }

    /// <summary>Keeps this click's step as missed once (twice is ignored); true when that made the steps ignored.</summary>
    private bool KeepMiss(string cameraId, ClickRun run, long begun)
    {
        PtzStepsRecord seen = run.Seen;
        bool twice = seen.StepsMissed >= 1;
        PtzStepsRecord kept = twice
            ? seen with { Steps = PtzStepVerdict.Ignored, WorkingStep = null, StepsMissed = 0, SeenBy = run.SeenBy ?? seen.SeenBy }
            : seen with { StepsMissed = seen.StepsMissed + 1, SeenBy = run.SeenBy ?? seen.SeenBy };
        Keep(cameraId, kept, begun, "steps", run.SeenBy ?? "time", twice ? "ignored" : "missed once");
        return twice;
    }

    /// <summary>
    /// What a chain cut by its budget answers and keeps: a step that landed and was not judged yet is missed once (twice is ignored); one the camera has not
    /// answered yet, and a pulse not yet judged, are no verdict.
    /// </summary>
    private PtzActionResult ChainCut(string cameraId, PtzNode node, ClickRun run, long begun)
    {
        switch (run.Pending)
        {
            case "landing":
                // A slow answer alone is not a miss (2026-11-16 review): with nothing seen yet, the step may still land and turn the camera.
                return new PtzActionResult(true, false, "The camera has not answered the move yet, so it was not checked. It may still turn.", Method: run.Method);

            case "steps" or "unseen":
            {
                // It was not seen to turn in the time a click has (it landed, or the picture saw no turn while it was unanswered): a miss, as a step seen not to
                // turn is; one a click, as a step and its retry missing are.
                bool twice = KeepMiss(cameraId, run, begun);
                string then = twice && node.ContinuousPan is not null ? " The next click tries short turns instead." : " The next click tries again.";
                return new PtzActionResult(true, false, "The camera took the move but was not seen to turn in time." + then, Method: run.Method, SeenTurning: false);
            }

            case "pulse":
                // "Nothing turns it" takes click to move and Follow away, so a pulse is judged only by what was seen, never by the time that ran out. The step given
                // up on before it was still seen not to turn.
                if (run.Silent)
                {
                    KeepMiss(cameraId, run, begun);
                }

                return new PtzActionResult(true, false, PulseApproximate, Method: "pulse");

            default:
                return run.Moved
                    ? new PtzActionResult(true, false, "The camera took the move, but there was no time to check it.", Method: run.Method)
                    : new PtzActionResult(false, false, "The camera was too slow to answer, so the click did not move it. Try again.", Method: run.Method);
        }
    }

    /// <summary>Each camera's step that a click gave up on and that has not landed yet: the next click waits for it rather than send another on top.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task> _landingSteps = new(StringComparer.Ordinal);

    /// <summary>Keeps <paramref name="late"/> as the camera's step still to land, until its call is over.</summary>
    private void StillLanding(string cameraId, Task late)
    {
        _landingSteps[cameraId] = late;
        _ = late.ContinueWith(
            done => _landingSteps.TryRemove(new KeyValuePair<string, Task>(cameraId, done)),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private const string PulseApproximate = "The camera turned for a moment toward the point: its steps do not turn it, so how far it goes is approximate.";

    /// <summary>What a click says when it was checked and the camera was not seen to move: the page shows it (<see cref="PtzActionResult.SeenTurning"/>).</summary>
    private const string NotSeenMoving = "The camera was not seen to move. The next click tries again.";

    /// <summary>
    /// What a short turn says of a step given up on (2026-11-18; PR 346 review). The step counts one miss, and a second such click makes it ignored: one click is
    /// not enough, as a working camera's step can land late. A turn seen now may be that step's, so it never credits the short turn. Seen not turning, the short
    /// turn counts one miss too, under the usual rules.
    /// </summary>
    private PtzActionResult SilentVerdict(string cameraId, PtzStepsRecord seen, bool? turned, string by, ClickRun run, long begun)
    {
        if (turned == true)
        {
            run.SeenBy = by;
            KeepMiss(cameraId, run, begun);
            return new PtzActionResult(true, false, PulseApproximate, Method: "pulse", SeenTurning: true);
        }

        if (turned is null)
        {
            KeepMiss(cameraId, run, begun);
            return new PtzActionResult(true, false, PulseApproximate, Method: "pulse");
        }

        PtzStepsRecord kept = seen.StepsMissed >= 1
            ? seen with { Steps = PtzStepVerdict.Ignored, WorkingStep = null, StepsMissed = 0, SeenBy = by }
            : seen with { StepsMissed = seen.StepsMissed + 1, SeenBy = by };
        bool nothing = seen.PulsesMissed >= 1;
        kept = nothing ? kept with { Pulses = PtzStepVerdict.Ignored, PulsesMissed = 0 } : kept with { PulsesMissed = seen.PulsesMissed + 1 };
        Keep(cameraId, kept, begun, "pulse", by, nothing ? "ignored" : "missed once");
        return new PtzActionResult(true, false, nothing ? NothingTurnsIt : NotSeenMoving, Method: "pulse", SeenTurning: false);
    }

    private const string NothingTurnsIt = "The camera took the move but did not turn, by its steps or by short turns, so click to move and Follow are off for it.";

    private async Task<PtzActionResult> ClickChainCoreAsync(CameraRecord camera, PtzCapabilities caps, IPtz ptz, double x, double y, double? zoomStep, bool always, ClickRun run, long begun, Action moved, Action<Task>? mayStillLand, CancellationToken cancellationToken)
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

        PtzStepsRecord seen = record ?? new PtzStepsRecord();
        run.Seen = seen;
        if (route == PtzStepRoute.Steps)
        {
            // The step seen to work goes first; the one it was retried after is never sent again unchecked.
            PtzStepKind kind = !always && seen.Steps == PtzStepVerdict.Works && seen.WorkingStep is { } worked && Listed(spaces, worked) ? worked : first;
            bool check = always || seen.Steps != PtzStepVerdict.Works || (seen.WorkingStep is { } known && known != kind);
            double expected = Math.Max(Math.Abs(x - 0.5), Math.Abs(0.5 - y));
            MoveCheck? before = check ? await BeginCheckAsync(id, ptz, caps, cancellationToken).ConfigureAwait(false) : null;
            run.Pending = before is null ? null : "landing";
            long sendBegan = System.Diagnostics.Stopwatch.GetTimestamp();
            (PtzActionResult result, SentMove? late) = await RealStepAsync(camera, caps, ptz, kind, x, y, zoomStep, moved, cancellationToken).ConfigureAwait(false);
            YieldToNewerClick(run, late);
            run.Method = result.Method;
            run.SendTook = late is null ? System.Diagnostics.Stopwatch.GetElapsedTime(sendBegan) : null;
            if (before is null)
            {
                return result;
            }

            (bool? turned, string by) = await JudgeStepAsync(id, ptz, caps, before, late, expected, run, mayStillLand, cancellationToken).ConfigureAwait(false);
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

                return result with { SeenTurning = true };
            }

            // A step given up on goes straight to a short turn, which settles it (SilentVerdict). Otherwise, once more, with another step the camera lists (the
            // field-of-view space, the generic one, an absolute move): a camera may honour one and not another. Both missing is the confirmation; a single step
            // missing once waits for the next click to confirm it.
            bool silent = run.Silent && node.ContinuousPan is not null;
            bool confirmed = seen.StepsMissed >= 1;
            foreach (PtzStepKind other in silent ? Enumerable.Empty<PtzStepKind>() : OtherSteps(spaces, kind).Take(1))
            {
                if (!run.Fits((run.SendTook ?? options.SendTimeout) + StepWait(caps)))
                {
                    // No time left in this click for the retry and its check: this click's miss counts once, and the next click goes on from it.
                    break;
                }

                MoveCheck again = await BeginCheckAsync(id, ptz, caps, cancellationToken).ConfigureAwait(false);
                PtzActionResult retried;
                SentMove? lateAgain;
                long againBegan = System.Diagnostics.Stopwatch.GetTimestamp();
                run.Pending = "landing";
                try
                {
                    (retried, lateAgain) = await RealStepAsync(camera, caps, ptz, other, x, y, zoomStep, moved, cancellationToken).ConfigureAwait(false);
                    YieldToNewerClick(run, lateAgain);
                    run.Method = retried.Method;
                }
                catch (PtzProblemException refused) when (refused.Status == StatusCodes.Status422UnprocessableEntity)
                {
                    run.Pending = "steps";
                    break;
                }

                run.SendTook = lateAgain is null ? System.Diagnostics.Stopwatch.GetElapsedTime(againBegan) : run.SendTook;
                (bool? turnedAgain, string againBy) = await JudgeStepAsync(id, ptz, caps, again, lateAgain, expected, run, mayStillLand, cancellationToken).ConfigureAwait(false);
                if (turnedAgain == true)
                {
                    Keep(id, seen with { Steps = PtzStepVerdict.Works, WorkingStep = other, StepsMissed = 0, SeenBy = againBy }, begun, "steps", againBy, "turned");
                    return retried with { SeenTurning = true };
                }

                if (turnedAgain is null)
                {
                    return retried;
                }

                confirmed = true;
            }

            if (!silent)
            {
                run.Silent = false;
                run.Pending = null;
                if (!confirmed)
                {
                    Keep(id, seen with { StepsMissed = seen.StepsMissed + 1, SeenBy = by }, begun, "steps", by, "missed once");
                    return result with { Note = NotSeenMoving, SeenTurning = false };
                }

                seen = seen with { Steps = PtzStepVerdict.Ignored, WorkingStep = null, StepsMissed = 0, SeenBy = by };
                run.Seen = seen;
                Keep(id, seen, begun, "steps", by, "ignored");
                if (node.ContinuousPan is null)
                {
                    return new PtzActionResult(true, false, "The camera took the move but did not turn, and it has no other move to try.", Method: result.Method, SeenTurning: false);
                }
            }
        }

        PtzPulsePlan? plan = PulsePlan(id, caps, x, y);
        if (plan is null)
        {
            return new PtzActionResult(true, true, "The point is the middle of the picture already.", Method: "pulse");
        }

        const string Approximate = PulseApproximate;
        bool checkPulse = always || run.Silent || seen.Pulses != PtzStepVerdict.Works;
        TimeSpan pulseDelay = caps.Response?.ContinuousDelay ?? AutotrackFigures.CommandDelay;
        // Its send is reckoned as long as this click's step took to answer, at most the send bound; a step that never answered says nothing of a pulse's (the
        // fence camera answers no step and takes a continuous move at once, 2026-11-16).
        TimeSpan sendGuess = run.SendTook is { } took && took < options.SendTimeout ? took : run.SendTook is null ? TimeSpan.Zero : options.SendTimeout;
        TimeSpan pulseNeeds = sendGuess + plan.Length + (checkPulse ? pulseDelay + options.PictureLimit : TimeSpan.Zero);
        if (route == PtzStepRoute.Steps && !run.Fits(pulseNeeds))
        {
            // The steps took this click's time (a slow camera): the pulse is the next click's. Its send is reckoned as long as this click's steps took to land,
            // and its check as long as a picture may take; its stop is not counted: a pulse the budget cuts is still stopped, and its check is then no verdict.
            if (run.Silent)
            {
                KeepMiss(id, run, begun);
            }

            return new PtzActionResult(true, false, "The camera took the move but did not turn. The next click tries short turns instead.", Method: run.Method, SeenTurning: false);
        }

        MoveCheck? start = checkPulse ? await BeginCheckAsync(id, ptz, caps, cancellationToken).ConfigureAwait(false) : null;
        run.Pending = "pulse";
        run.Method = "pulse";
        bool pulseAnswered = await SendPulseAsync(id, ptz, plan, mayStillLand, cancellationToken).ConfigureAwait(false);
        moved();
        if (!pulseAnswered)
        {
            // Whether the camera took it is unknown, so what the picture shows says nothing of short turns (PR 346 review): a miss here could hide click to move.
            if (run.Silent)
            {
                KeepMiss(id, run, begun);
            }

            return new PtzActionResult(true, false, "The camera did not answer the short turn, so it was not checked.", Method: "pulse");
        }

        if (start is not null)
        {
            double expected = Math.Max(Math.Abs(plan.PanImageSpeed), Math.Abs(plan.TiltImageSpeed)) * plan.Length.TotalSeconds;
            (bool? turned, string by) = await TurnedAsync(id, ptz, start, pulseDelay, expected, cancellationToken).ConfigureAwait(false);

            // "Nothing turns it" takes click to move and Follow away, so it needs strong evidence, twice: the picture, or a position the test found changes.
            turned = Credible(turned, by, caps);
            if (run.Silent)
            {
                return SilentVerdict(id, seen, turned, by, run, begun);
            }

            if (turned == false && seen.PulsesMissed < 1)
            {
                Keep(id, seen with { PulsesMissed = seen.PulsesMissed + 1, SeenBy = by }, begun, "pulse", by, "missed once");
                return new PtzActionResult(true, false, NotSeenMoving, Method: "pulse", SeenTurning: false);
            }

            if (turned == false)
            {
                Keep(id, seen with { Pulses = PtzStepVerdict.Ignored, PulsesMissed = 0, SeenBy = by }, begun, "pulse", by, "ignored");
                return new PtzActionResult(true, false, NothingTurnsIt, Method: "pulse", SeenTurning: false);
            }

            // A step given up on may be what turned it, until it can no longer land: short turns are credited only by a turn that can be theirs.
            if (turned == true && seen.Pulses != PtzStepVerdict.Works && !StepMayStillLand(id))
            {
                Keep(id, seen with { Pulses = PtzStepVerdict.Works, PulsesMissed = 0, SeenBy = by }, begun, "pulse", by, "turned");
            }

            if (turned == true)
            {
                return new PtzActionResult(true, false, Approximate, Method: "pulse", SeenTurning: true);
            }
        }

        return new PtzActionResult(true, false, Approximate, Method: "pulse");
    }

    /// <summary>
    /// Whether a step sent since <paramref name="before"/> turned the camera, judged from the send (2026-11-16, the fence after PR 328: it answers no step). One
    /// answered within the send bound is looked at as ever. While one is unanswered the picture is watched, and the camera is asked nothing, as it may serve nothing
    /// until the step is over (2026-11-18). Seen turning, it works however late it answers; one that answers is looked at again. One still unanswered at the end of
    /// its window is given up on (<see cref="ClickRun.Silent"/>), and a position that counts is read then, with the camera free again. The window is
    /// <see cref="PtzOptions.StepSilence"/>, and the whole <see cref="PtzOptions.CallLimit"/> when this miss would make the steps ignored. Nothing that can tell
    /// (no picture, no position) is no verdict, however late it answers.
    /// </summary>
    private async Task<(bool? Turned, string By)> JudgeStepAsync(string id, IPtz ptz, PtzCapabilities caps, MoveCheck before, SentMove? late, double expected, ClickRun run, Action<Task>? mayStillLand, CancellationToken cancellationToken)
    {
        if (late is null)
        {
            run.Pending = "steps";
            return await LookAsync(id, ptz, caps, before, StepWait(caps), expected, quiet: false, cancellationToken).ConfigureAwait(false);
        }

        run.Pending = "landing";
        run.Unanswered = late;
        if (before.Picture is null && before.Position is null)
        {
            run.Pending = "steps";
            return (null, "position");
        }

        TimeSpan window = run.Seen.StepsMissed >= 1 ? options.CallLimit : options.StepSilence;
        (bool? seen, string by) = await WatchStepAsync(id, ptz, caps, before with { Position = null }, late, window, expected, run, cancellationToken).ConfigureAwait(false);
        if (seen == true)
        {
            run.Pending = "steps";
            return (true, by);
        }

        if (late.Sending.IsCompletedSuccessfully)
        {
            // It answered after all: it has landed now, so it is looked at once more (a second look that cannot tell is no verdict, PR 335 review).
            run.Pending = "steps";
            return await LookAsync(id, ptz, caps, before, StepWait(caps), expected, quiet: false, cancellationToken).ConfigureAwait(false);
        }

        if (seen is null && before.Position is null)
        {
            run.Pending = "steps";
            return (null, by);
        }

        GiveUp(id, late, mayStillLand);
        if (seen is null)
        {
            (seen, by) = await PositionNowAsync(id, ptz, caps, before.Position!.Value, cancellationToken).ConfigureAwait(false);
            if (seen != false)
            {
                run.Pending = "steps";
                return (seen, by);
            }

            run.Pending = "unseen";
            run.SeenBy = by;
        }

        run.Silent = true;
        return (false, by);
    }

    /// <summary>
    /// Watches the picture while a step is unanswered, until it answers or <paramref name="window"/> from its send is over: true as soon as it is seen turning,
    /// false when it was looked at and not seen turning, null when nothing could tell.
    /// </summary>
    private async Task<(bool? Seen, string By)> WatchStepAsync(string id, IPtz ptz, PtzCapabilities caps, MoveCheck picture, SentMove late, TimeSpan window, double expected, ClickRun run, CancellationToken cancellationToken)
    {
        bool? seen = null;
        string by = "picture";
        while (!late.Sending.IsCompleted && late.Age < window)
        {
            TimeSpan left = window - late.Age;
            using var round = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task<(bool? Turned, string By)>? look = picture.Picture is null ? null : LookAsync(id, ptz, caps, picture, TimeSpan.Zero, expected, quiet: true, round.Token);
            Task timer = Task.Delay(left, TimeProvider.System, round.Token);
            Task ended = await Task.WhenAny(look is null ? [late.Sending, timer] : [look, late.Sending, timer]).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (look is not null && ReferenceEquals(ended, look) && look.IsCompletedSuccessfully)
            {
                (bool? turned, string lookedBy) = look.Result;
                if (turned == true)
                {
                    return (true, lookedBy);
                }

                if (turned == false)
                {
                    seen = false;
                    by = lookedBy;
                    run.Pending = "unseen";
                    run.SeenBy = lookedBy;
                }
            }

            await round.CancelAsync().ConfigureAwait(false);
            if (look is not null)
            {
                _ = look.ContinueWith(static task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                if (ReferenceEquals(ended, look))
                {
                    await options.Pause(options.VerifyPoll, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        return (seen, by);
    }

    /// <summary>One look at whether the camera turned since <paramref name="before"/>; with <paramref name="quiet"/>, a camera that does not answer is "cannot tell", never a failure of the click.</summary>
    private async Task<(bool? Turned, string By)> LookAsync(string id, IPtz ptz, PtzCapabilities caps, MoveCheck before, TimeSpan wait, double expected, bool quiet, CancellationToken cancellationToken)
    {
        try
        {
            (bool? turned, string by) = await TurnedAsync(id, ptz, before, wait, expected, cancellationToken).ConfigureAwait(false);
            return (Credible(turned, by, caps), by);
        }
        catch (PtzProblemException) when (quiet)
        {
            return (null, "position");
        }
    }

    /// <summary>Whether the camera now points elsewhere than <paramref name="start"/>, by one read within the send bound: a read that fails says nothing.</summary>
    private async Task<(bool? Turned, string By)> PositionNowAsync(string id, IPtz ptz, PtzCapabilities caps, PtzPoint start, CancellationToken cancellationToken)
    {
        using var bound = new CancellationTokenSource(options.SendTimeout, TimeProvider.System);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(bound.Token, cancellationToken);
        try
        {
            if (await TryStatusAsync(id, ptz, linked.Token).ConfigureAwait(false) is not { Position: { } now })
            {
                return (null, "position");
            }

            bool moved = !PtzGeometry.Within(Point(now), start, StillWithin, StillWithin);
            return (Credible(moved, "position", caps), "position");
        }
        catch (Exception failure) when (failure is PtzProblemException || (failure is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return (null, "position");
        }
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

    /// <summary>
    /// The camera's step of <paramref name="kind"/> to the point, inside the caller's script, and the send still open when the camera did not answer it within
    /// <see cref="PtzOptions.SendTimeout"/> (null when it did): one given up on counts as sent, and may still land.
    /// </summary>
    private async Task<(PtzActionResult Result, SentMove? Late)> RealStepAsync(CameraRecord camera, PtzCapabilities caps, IPtz ptz, PtzStepKind kind, double x, double y, double? zoomStep, Action moved, CancellationToken cancellationToken)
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
        SentMove sending = StartStep(cameraId, token => ptz.RelativeMoveAsync(new PtzRelativeMove(centerPan, centerTilt, plan.Zoom, plan.Fov), token));
        bool answered = await AnsweredInTimeAsync(cameraId, "relative", sending.Sending, cancellationToken).ConfigureAwait(false);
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

        return (new PtzActionResult(true, false, how, Method: plan.Method), answered ? null : sending);
    }

    /// <summary>
    /// A move sent to the camera inside a script, bounded by <see cref="PtzOptions.CallLimit"/> alone: the caller waits for its answer no longer than
    /// <see cref="PtzOptions.SendTimeout"/> (<see cref="AnsweredInTimeAsync"/>), but the send itself is never cut short there, so that a camera that takes it
    /// late (the fence camera answered a step 6 to 9 s late, 2026-11-16) is known to have landed it when it answers.
    /// </summary>
    private SentMove StartSend(string cameraId, Func<CancellationToken, Task> send)
    {
        // Given up at the call limit in real time too, as the click's checks are: a chain that waits for it to be over is not held by a clock that stands still.
        var cap = new CancellationTokenSource(options.CallLimit, TimeProvider.System);
        Task sending = CallAsync(cameraId, PtzOperation.Center, send, cap.Token);
        _ = sending.ContinueWith(
            task =>
            {
                cap.Dispose();
                _ = task.Exception;
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return new SentMove(sending, cap);
    }

    /// <summary>A step sent: from now until its call is over it is the camera's step still to land, even if the click that sent it is taken over at once.</summary>
    private SentMove StartStep(string cameraId, Func<CancellationToken, Task> send)
    {
        SentMove sent = StartSend(cameraId, send);
        StillLanding(cameraId, sent.Sending);
        return sent;
    }

    /// <summary>
    /// Whether <paramref name="sending"/> was answered within <see cref="PtzOptions.SendTimeout"/> (real time, as the click's checks): one that was not is given
    /// up on and counts as sent, as the camera loop's moves are (<see cref="PtzCameraActor"/>). A refusal within it is thrown, as before.
    /// </summary>
    private async Task<bool> AnsweredInTimeAsync(string cameraId, string kind, Task sending, CancellationToken cancellationToken)
    {
        try
        {
            await sending.WaitAsync(options.SendTimeout, TimeProvider.System, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            ControlLog.PtzMoveUnanswered(_logger, cameraId, kind, (long)options.SendTimeout.TotalMilliseconds);
            return false;
        }
    }

    /// <summary>
    /// Waits for a move given up on (<paramref name="late"/>; null: it was answered) to land: true once the camera answered it, false when its answer failed
    /// (whether it landed is then unknown). The click's budget bounds the wait.
    /// </summary>
    private static async Task<bool> LandedAsync(Task? late, CancellationToken cancellationToken)
    {
        if (late is null)
        {
            return true;
        }

        try
        {
            await late.WaitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception failure) when (failure is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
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
    /// A script stopped under it (a person's move, a stop) ends it there: their command takes the camera, and the camera's own timeout bounds the move. A pulse
    /// the camera takes late (2026-11-16 review) is timed from when it landed, and stopped then; one still unanswered when the script gives up is handed to the
    /// camera loop (<paramref name="mayStillLand"/>), which stops the camera once more when it lands.
    /// </summary>
    /// <returns>False when the camera never answered it: whether it took it is unknown.</returns>
    private async Task<bool> SendPulseAsync(string cameraId, IPtz ptz, PtzPulsePlan plan, Action<Task>? mayStillLand, CancellationToken cancellationToken)
    {
        bool answered = true;
        PtzNode node = ptz.Node;
        (double pan, double tilt) = AxesOf(cameraId).Apply(plan.Pan, plan.Tilt);
        double sentPan = Scale(pan, node.ContinuousPan);
        double sentTilt = Scale(tilt, node.ContinuousTilt ?? node.ContinuousPan);
        ControlLog.PtzPulseSent(_logger, cameraId, sentPan, sentTilt, (long)plan.Length.TotalMilliseconds);

        long from = System.Diagnostics.Stopwatch.GetTimestamp();
        Task sending = StartSend(cameraId, call => ptz.ContinuousMoveAsync(sentPan, sentTilt, 0, plan.Length, call)).Sending;
        try
        {
            if (!await AnsweredInTimeAsync(cameraId, "pulse", sending, cancellationToken).ConfigureAwait(false))
            {
                // Not answered: the camera may not have taken it yet, and turns from when it does. A stop now would come before it.
                try
                {
                    await sending.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception failure) when (failure is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    // Its answer failed: whether it landed is unknown; the stop below and the camera's own timeout end it.
                    answered = false;
                }

                from = System.Diagnostics.Stopwatch.GetTimestamp();
            }

            TimeSpan left = plan.Length - System.Diagnostics.Stopwatch.GetElapsedTime(from);
            if (left > TimeSpan.Zero)
            {
                await options.Pause(left, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            // Stopped however the pause ended (a person's move or stop took the camera, the caller gave up): still inside the script, so the next
            // command starts after it; bounded on its own, as the camera loop's stops are. A stop the camera does not take is no failure of the pulse: the
            // camera's own timeout (the pulse's length) ends it, as a timed zoom's does.
            using var bound = new CancellationTokenSource(options.StopSendTimeout, time);
            try
            {
                await CallAsync(cameraId, PtzOperation.Stop, call => ptz.StopAsync(true, false, call), bound.Token).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is PtzProblemException or OperationCanceledException)
            {
                ControlLog.PtzStopFailed(_logger, cameraId, failure is PtzProblemException problem ? problem.Type : "no answer in time");
            }

            if (!sending.IsCompleted)
            {
                mayStillLand?.Invoke(sending);
            }
        }

        return answered;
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
        _ = await SendPulseAsync(cameraId, ptz, plan, script.MayStillLand, script.Token).ConfigureAwait(false);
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
    /// null when no newer picture came within <see cref="PtzOptions.PictureLimit"/> or the two cannot be compared.
    /// </summary>
    private async Task<bool?> PictureVerdictAsync(string cameraId, PictureSample earlier, TimeSpan wait, CancellationToken cancellationToken, double? expectedShare = null)
    {
        if (wait > TimeSpan.Zero)
        {
            await options.Pause(wait, cancellationToken).ConfigureAwait(false);
        }

        // Only a frame the AI host kept after the wait counts: the picture there when the wait ends is the mark, and the first one newer than it is judged.
        // Newer by the frames' own order, never against this clock (2026-11-16): a frame's time is the camera's, which drifts seconds from the box's, so a
        // camera behind never looked fresh and one ahead passed a frame from before the move as fresh.
        long begun = System.Diagnostics.Stopwatch.GetTimestamp();
        PictureSample? mark = await PictureAsync(cameraId, cancellationToken).ConfigureAwait(false);
        while (System.Diagnostics.Stopwatch.GetElapsedTime(begun) < options.PictureLimit)
        {
            await options.Pause(options.VerifyPoll, cancellationToken).ConfigureAwait(false);
            PictureSample? later = await PictureAsync(cameraId, cancellationToken).ConfigureAwait(false);
            if (later is null)
            {
                continue;
            }

            if (mark is null || later.At <= earlier.At)
            {
                mark ??= later;
                continue;
            }

            if (later.At > mark.At)
            {
                return PictureShift.Moved(earlier, later, expectedShare);
            }
        }

        // None newer in time: no verdict, and the camera is trusted as before.
        return null;
    }
}
