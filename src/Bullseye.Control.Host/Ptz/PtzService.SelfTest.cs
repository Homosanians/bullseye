using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;

namespace Bullseye.Control.Host.Ptz;

/// <summary>What the self-test came to: the capability record it stored, and anything the person should be told besides.</summary>
public sealed record PtzSelfTestReport(PtzCapabilitiesView Capabilities, IReadOnlyList<string> Notes);

public sealed partial class PtzService
{
    /// <summary>The priority of the self-test's lease: above a person at the controls, so that nobody moves the camera in the middle of it.</summary>
    private const int SelfTestPriority = 150;

    /// <summary>How far a position must change for the test to take it that the camera moved.</summary>
    private const double MovedThreshold = 0.005;

    /// <summary>
    /// Finds out what the camera really does, in about ten seconds: nudge it and read the position back; if positions can be
    /// read, go to a position and check it; save a preset into a free slot, read the list back, go to it, remove it; go home and check that too.
    /// The camera is put back where it was. The caller has the person's consent already (the API refuses without it before this is called).
    /// <para>
    /// Safe for presets that are there: saving is tried only when the camera lists fewer presets than its node allows, a token that was
    /// there before is never removed, and a save that landed on an existing token is reported and not repeated.
    /// </para>
    /// </summary>
    public async Task<PtzSelfTestReport> SelfTestAsync(string cameraId, string userId, CancellationToken cancellationToken)
    {
        CameraRecord camera = Camera(cameraId);
        PtzHolder holder = PtzHolder.Test(userId);
        // Outlasts the test and its script limit, so the lease never runs out while the camera is being put back.
        await LeaseAsync(cameraId, holder, SelfTestPriority, cancellationToken, options.SelfTestBudget + TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        try
        {
            using PtzScriptHandle script = await ScriptAsync(cameraId, cancellationToken, options.SelfTestBudget + TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            cancellationToken = script.Token;
            reads.Invalidate(cameraId);
            IPtz ptz = await OpenAsync(camera, PtzOperation.SelfTest, cancellationToken).ConfigureAwait(false);
            var report = await RunSelfTestAsync(camera, ptz, cancellationToken).ConfigureAwait(false);

            // The test moved the camera and the camera answered: a stop still owed from before it is not sent after it.
            script.Moved();
            return report;
        }
        finally
        {
            reads.Invalidate(cameraId);
            leases.Release(cameraId, holder);
        }
    }

    private async Task<PtzSelfTestReport> RunSelfTestAsync(CameraRecord camera, IPtz ptz, CancellationToken cancellationToken)
    {
        string id = camera.Id;
        PtzNode node = ptz.Node;
        PtzNodeFacts nodeFacts = NodeFacts(node);
        var notes = new List<string>();
        var facts = new SelfTestState();
        using var budget = new CancellationTokenSource(options.SelfTestBudget, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(budget.Token, cancellationToken);
        CancellationToken token = linked.Token;
        try
        {
            await StepsAsync(id, ptz, node, facts, notes, token).ConfigureAwait(false);

            // 7. Click to move, by the same chain a click takes (2026-11-15): last, as it may turn the camera by pulses; the clean-up puts it back.
            await ClickCheckAsync(camera, ptz, facts, notes, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            notes.Add("The test ran out of time and stopped. What it had not reached is not offered.");
        }
        catch (PtzProblemException failure) when (facts.HasLearned)
        {
            // Whatever stopped it, what was learned is kept, and nothing it had not reached is offered.
            notes.Add($"The test stopped early: {failure.Title}. What it had not reached is not offered.");
        }
        finally
        {
            // Put things back, whatever happened, with a little time of their own.
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10), time);
            await CleanUpAsync(id, ptz, facts, notes, cleanup.Token).ConfigureAwait(false);
        }

        PtzCapabilities decided = PtzSelfTestDecision.Decide(facts.ToFacts(node.HomeSupported), time.GetUtcNow()) with { Node = nodeFacts, NodeReadAt = time.GetUtcNow(), HomePosition = facts.HomePosition };
        if (decided.NotSeenToMove)
        {
            notes.Add("The camera was not seen to move, so Bullseye offers nothing that turns it. If it is a fixed camera, switch PTZ controls off.");
        }

        if (facts.Overwrote)
        {
            notes.Add("The camera saved the test preset over one that was already there, and that preset now points at the place the test used. Nothing else of yours was touched. Do not save presets on this camera from Bullseye.");
        }

        if (facts.SetPresetAccepted == true && facts.SavedPresetListed != true && facts.TestPresetToken is null)
        {
            notes.Add("The camera took the test preset but its list could not be read afterwards, so a preset called 'Bullseye test' may remain on it.");
        }

        if (decided.LeftoverTestPreset is { } left)
        {
            notes.Add($"The camera would not remove the test preset, so one called 'Bullseye test' (slot {left}) remains on it.");
        }

        store.SaveCapabilities(id, decided);
        ControlLog.PtzSelfTested(_logger, id, decided.CanMove, decided.CanReportPosition, decided.CanAbsolute, decided.CanSavePreset, decided.CanRemovePreset, decided.HomeWorks, decided.CanMoveDiagonally);
        // As kept: the response and click to move's record are kept through the test.
        return new PtzSelfTestReport(View(camera, true, Effective(camera, store.Capabilities(id) ?? decided)), notes);
    }

    private async Task StepsAsync(string id, IPtz ptz, PtzNode node, SelfTestState facts, List<string> notes, CancellationToken token)
    {
        // 1. Where is it?
        PtzStatus? start = await SettleAsync(id, ptz, token).ConfigureAwait(false);
        facts.Start = start?.Position is { } startPosition ? Point(startPosition) : null;
        facts.StatusReadable = facts.Start is not null;

        // 2. Nudge it, and look again.
        await NudgeAsync(id, ptz, node, facts, token).ConfigureAwait(false);

        // 3. A position it can be sent to.
        if (facts.StatusReadable == true && facts.PositionChanged == true && node.CanAbsolute && facts.Start is { } home)
        {
            await Try(async () =>
            {
                await CallAsync(id, PtzOperation.SelfTest, call => ptz.AbsoluteMoveAsync(new PtzPosition(home.Pan, home.Tilt, home.Zoom), call), token).ConfigureAwait(false);
                facts.AbsoluteAccepted = true;
                PtzStatus? status = await SettleAsync(id, ptz, token).ConfigureAwait(false);
                facts.AbsoluteReached = status?.Position is { } reached ? PtzGeometry.Within(Point(reached), home, Tolerance(NodeFacts(node)).PanTilt, Tolerance(NodeFacts(node)).Zoom) : null;
            }, () => facts.AbsoluteAccepted = false).ConfigureAwait(false);
        }

        // 4. A preset in a free slot.
        await PresetStepsAsync(id, ptz, node, facts, token).ConfigureAwait(false);

        // 5. Home.
        await HomeStepsAsync(id, ptz, node, facts, notes, token).ConfigureAwait(false);

        // 6. Both axes at once. Last, so that a test that runs out of time loses only this, which then counts as "try diagonal", as before.
        await DiagonalStepAsync(id, ptz, node, facts, token).ConfigureAwait(false);
    }

    /// <summary>
    /// A continuous move with pan and tilt both, at the nudge's speed and length, each toward the side of its range with room (some cameras take
    /// a diagonal move and does not turn, and moves on one axis alone). Tried only on a camera seen to move that reports where it points; it is put back by the
    /// clean-up, as after every other step.
    /// </summary>
    private async Task DiagonalStepAsync(string id, IPtz ptz, PtzNode node, SelfTestState facts, CancellationToken token)
    {
        if (facts.StatusReadable != true || facts.PositionChanged != true || node.ContinuousPan is not { } panRange)
        {
            return;
        }

        PtzRange tiltRange = node.ContinuousTilt ?? panRange;

        // From where the camera is now (the home step may have moved it), not from where the test began.
        PtzStatus? before = await SettleAsync(id, ptz, token).ConfigureAwait(false);
        if (before?.Position is not { } from)
        {
            return;
        }

        double pan = Toward(from.Pan, node.AbsolutePan, panRange);
        double tilt = Toward(from.Tilt, node.AbsoluteTilt, tiltRange);
        bool accepted = await Try(
            () => CallAsync(id, PtzOperation.SelfTest, call => ptz.ContinuousMoveAsync(pan, tilt, 0, options.Nudge, call), token),
            () => facts.MovedOnBothAxes = false).ConfigureAwait(false);
        if (!accepted)
        {
            return;
        }

        await options.Pause(options.Nudge + options.VerifyPoll, token).ConfigureAwait(false);
        await Try(() => CallAsync(id, PtzOperation.SelfTest, call => ptz.StopAsync(true, true, call), token), () => { }).ConfigureAwait(false);
        PtzStatus? after = await SettleAsync(id, ptz, token).ConfigureAwait(false);
        if (after?.Position is not { } to)
        {
            return;
        }

        // Both must change: a camera that turns on one axis only does not honour a diagonal, and is moved one axis at a time.
        bool panMoved = Math.Abs((to.Pan ?? 0) - (from.Pan ?? 0)) > MovedThreshold;
        bool tiltMoved = Math.Abs((to.Tilt ?? 0) - (from.Tilt ?? 0)) > MovedThreshold;
        facts.MovedOnBothAxes = panMoved && tiltMoved;

        static double Toward(double? at, PtzRange? absolute, PtzRange speed)
        {
            bool towardLow = at is { } position && absolute is { } range && position > (range.Min + range.Max) / 2;
            return towardLow ? speed.Min * 0.4 : speed.Max * 0.4;
        }
    }

    private async Task NudgeAsync(string id, IPtz ptz, PtzNode node, SelfTestState facts, CancellationToken token)
    {
        // A node that lists no tilt range tilts in the pan range, as the buttons do (SendMotionAsync).
        if (node.ContinuousPan is not { } panRange)
        {
            return;
        }

        PtzRange tiltRange = node.ContinuousTilt ?? panRange;

        // Toward the middle of the range, so that a camera at its stop still has somewhere to go.
        bool panFirst = true;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            double pan = 0;
            double tilt = 0;
            PtzRange axis = panFirst ? panRange : tiltRange;
            double? at = panFirst ? facts.Start?.Pan : facts.Start?.Tilt;
            double? low = panFirst ? node.AbsolutePan?.Min : node.AbsoluteTilt?.Min;
            double? high = panFirst ? node.AbsolutePan?.Max : node.AbsoluteTilt?.Max;
            bool towardLow = at is { } position && low is { } min && high is { } max && position > (min + max) / 2;
            double speed = towardLow ? axis.Min * 0.4 : axis.Max * 0.4;
            if (panFirst)
            {
                pan = speed;
            }
            else
            {
                tilt = speed;
            }

            // The picture as well as the position (a camera can report a position that never changes while it turns).
            PictureSample? picture = await PictureAsync(id, token).ConfigureAwait(false);
            bool accepted = await Try(
                () => CallAsync(id, PtzOperation.SelfTest, call => ptz.ContinuousMoveAsync(pan, tilt, 0, options.Nudge, call), token),
                () => facts.ContinuousAccepted = false).ConfigureAwait(false);
            if (!accepted)
            {
                return;
            }

            facts.ContinuousAccepted = true;
            await options.Pause(options.Nudge + options.VerifyPoll, token).ConfigureAwait(false);
            await Try(() => CallAsync(id, PtzOperation.SelfTest, call => ptz.StopAsync(true, true, call), token), () => { }).ConfigureAwait(false);
            PtzStatus? after = await SettleAsync(id, ptz, token).ConfigureAwait(false);
            if (picture is not null && await PictureVerdictAsync(id, picture, TimeSpan.Zero, token).ConfigureAwait(false) is { } turned)
            {
                facts.PictureMoved = turned;
            }

            if (facts.Start is { } before && after?.Position is { } now)
            {
                double distance = PtzGeometry.Distance(before, Point(now)) ?? 0;
                facts.PositionChanged = distance > MovedThreshold;
                if (facts.PositionChanged == true || facts.PictureMoved == true)
                {
                    return;
                }

                // It stayed: try the other axis once before believing it.
                panFirst = false;
                continue;
            }

            facts.PositionChanged = null;
            return;
        }
    }

    private async Task PresetStepsAsync(string id, IPtz ptz, PtzNode node, SelfTestState facts, CancellationToken token)
    {
        IReadOnlyList<PtzPreset> before;
        try
        {
            before = await CallAsync(id, PtzOperation.ReadPresets, ptz.GetPresetsAsync, token).ConfigureAwait(false);
        }
        catch (PtzProblemException failure) when (failure.Type is not (Problems.CameraLoginRefused or Problems.CameraUnreachable))
        {
            return;
        }

        if (node.MaxPresets > 0 && before.Count >= node.MaxPresets)
        {
            facts.FreeSlotAvailable = false;
            return;
        }

        facts.FreeSlotAvailable = true;
        var known = before.Select(preset => preset.Token).ToHashSet(StringComparer.Ordinal);
        PtzStatus? here = await SettleAsync(id, ptz, token).ConfigureAwait(false);
        string? returned = null;
        bool saved = await Try(async () =>
        {
            returned = await CallAsync(id, PtzOperation.SavePreset, call => ptz.SetPresetAsync("Bullseye test", null, call), token).ConfigureAwait(false);
        }, () => facts.SetPresetAccepted = false).ConfigureAwait(false);
        if (!saved)
        {
            return;
        }

        facts.SetPresetAccepted = true;

        // The token the camera named, if it is a new one, is the test preset's, whatever happens to the read-back.
        if (returned is not null && !known.Contains(returned))
        {
            facts.TestPresetToken = returned;
        }

        IReadOnlyList<PtzPreset>? after = null;
        if (!await Try(async () => after = await CallAsync(id, PtzOperation.ReadPresets, ptz.GetPresetsAsync, token).ConfigureAwait(false), () => { }).ConfigureAwait(false) || after is null)
        {
            return;
        }

        PtzPreset[] added = [.. after.Where(preset => !known.Contains(preset.Token))];
        facts.SaveOverwroteExisting = returned is not null && known.Contains(returned);
        PtzPreset? created = returned is not null ? added.FirstOrDefault(preset => preset.Token == returned) : added.Length == 1 ? added[0] : null;
        facts.SavedPresetListed = created is not null;
        if (facts.SaveOverwroteExisting == true)
        {
            facts.Overwrote = true;
        }

        if (created is null || facts.SaveOverwroteExisting == true)
        {
            return;
        }

        facts.TestPresetToken = created.Token;

        // Away, and back by the preset.
        await MoveAwayAsync(id, ptz, node, token).ConfigureAwait(false);
        bool went = await Try(() => CallAsync(id, PtzOperation.GoToPreset, call => ptz.GotoPresetAsync(created.Token, call), token), () => facts.GotoPresetReached = false).ConfigureAwait(false);
        if (went)
        {
            PtzPoint? expected = created.Position is { } listedAt ? Point(listedAt) : here?.Position is { } hereAt ? Point(hereAt) : null;
            PtzStatus? arrived = await SettleAsync(id, ptz, token, expected, Tolerance(NodeFacts(node))).ConfigureAwait(false);
            facts.GotoPresetReached = arrived?.Position is { } now && expected is { } want
                ? PtzGeometry.Within(Point(now), want, Tolerance(NodeFacts(node)).PanTilt, Tolerance(NodeFacts(node)).Zoom)
                : null;
            if (facts.GotoPresetReached == false && arrived?.Position is { } seen && expected is { } sent)
            {
                ControlLog.PtzNotArrived(_logger, id, sent.Pan, sent.Tilt, sent.Zoom, seen.Pan, seen.Tilt, seen.Zoom, arrived.Moving);
            }
        }

        // Remove only what this test made.
        bool removed = await Try(() => CallAsync(id, PtzOperation.RemovePreset, call => ptz.RemovePresetAsync(created.Token, call), token), () => facts.RemoveAccepted = false).ConfigureAwait(false);
        if (removed)
        {
            facts.RemoveAccepted = true;
            IReadOnlyList<PtzPreset>? last = null;
            if (await Try(async () => last = await CallAsync(id, PtzOperation.ReadPresets, ptz.GetPresetsAsync, token).ConfigureAwait(false), () => { }).ConfigureAwait(false) && last is not null)
            {
                facts.RemovedPresetGone = last.All(preset => preset.Token != created.Token);
                if (facts.RemovedPresetGone == true)
                {
                    facts.TestPresetToken = null;
                }
            }
        }
    }

    private async Task HomeStepsAsync(string id, IPtz ptz, PtzNode node, SelfTestState facts, List<string> notes, CancellationToken token)
    {
        // Tried whatever the node claims: a camera may do what it does not say, and one that says it does may not.
        if (facts.StatusReadable != true || facts.PositionChanged != true)
        {
            // Home can only be seen to work by seeing the camera move there.
            bool accepted = await Try(() => CallAsync(id, PtzOperation.GoHome, ptz.GotoHomeAsync, token), () => facts.HomeAccepted = false).ConfigureAwait(false);
            facts.HomeAccepted = accepted;
            notes.Add("Home was tried, but the camera does not report where it points, so whether it went home could not be checked.");
            return;
        }

        PtzPoint? away = await MoveAwayAsync(id, ptz, node, token).ConfigureAwait(false);
        bool first = await Try(() => CallAsync(id, PtzOperation.GoHome, ptz.GotoHomeAsync, token), () => facts.HomeAccepted = false).ConfigureAwait(false);
        if (!first)
        {
            return;
        }

        facts.HomeAccepted = true;
        PtzStatus? arrived = await SettleAsync(id, ptz, token).ConfigureAwait(false);
        if (away is not { } from || arrived?.Position is not { } home)
        {
            return;
        }

        PtzPoint homePoint = Point(home);
        bool moved = (PtzGeometry.Distance(from, homePoint) ?? 0) > 0.02;
        if (!moved)
        {
            facts.HomeReached = false;
            return;
        }

        // And again: a camera that goes home goes to the same place.
        await Try(() => CallAsync(id, PtzOperation.GoHome, ptz.GotoHomeAsync, token), () => { }).ConfigureAwait(false);
        PtzStatus? second = await SettleAsync(id, ptz, token, homePoint, Tolerance(NodeFacts(node))).ConfigureAwait(false);
        bool same = second?.Position is { } again && PtzGeometry.Within(Point(again), homePoint, Tolerance(NodeFacts(node)).PanTilt, Tolerance(NodeFacts(node)).Zoom);
        facts.HomeReached = same;
        if (same)
        {
            facts.HomePosition = homePoint;
        }
    }

    /// <summary>Moves the camera somewhere else than it is and reports where it came to; null when that could not be seen.</summary>
    private async Task<PtzPoint?> MoveAwayAsync(string id, IPtz ptz, PtzNode node, CancellationToken token)
    {
        PtzStatus? now = await SettleAsync(id, ptz, token).ConfigureAwait(false);
        if (now?.Position is not { } at)
        {
            return null;
        }

        if (node.CanAbsolute && node.AbsolutePan is { } range && at.Pan is { } pan)
        {
            double target = pan > (range.Min + range.Max) / 2 ? pan - (range.Width * 0.2) : pan + (range.Width * 0.2);
            bool ok = await Try(
                () => CallAsync(id, PtzOperation.SelfTest, call => ptz.AbsoluteMoveAsync(new PtzPosition(range.Clamp(target), at.Tilt, at.Zoom), call), token),
                () => { }).ConfigureAwait(false);
            if (!ok)
            {
                return Point(at);
            }
        }
        else if (node.ContinuousPan is { } speed)
        {
            double velocity = (at.Pan ?? 0) > 0 ? speed.Min * 0.5 : speed.Max * 0.5;
            await Try(() => CallAsync(id, PtzOperation.SelfTest, call => ptz.ContinuousMoveAsync(velocity, 0, 0, options.Nudge, call), token), () => { }).ConfigureAwait(false);
            await options.Pause(options.Nudge + options.VerifyPoll, token).ConfigureAwait(false);
            await Try(() => CallAsync(id, PtzOperation.SelfTest, call => ptz.StopAsync(true, true, call), token), () => { }).ConfigureAwait(false);
        }

        PtzStatus? away = await SettleAsync(id, ptz, token).ConfigureAwait(false);
        return away?.Position is { } there ? Point(there) : null;
    }

    private async Task CleanUpAsync(string id, IPtz opened, SelfTestState facts, List<string> notes, CancellationToken token)
    {
        try
        {
            // A call that failed dropped the session it used: clean up through a fresh one.
            IPtz ptz = await OpenOrNullAsync(Camera(id), PtzOperation.SelfTest, token).ConfigureAwait(false) ?? opened;
            await Try(() => CallAsync(id, PtzOperation.Stop, call => ptz.StopAsync(true, true, call), token), () => { }).ConfigureAwait(false);

            // A test preset that was made and not yet removed (the test was cut short) is taken away, and only that one.
            if (facts.TestPresetToken is { } leftover && facts.SaveOverwroteExisting != true && facts.RemoveAccepted is null)
            {
                bool removed = await Try(() => CallAsync(id, PtzOperation.RemovePreset, call => ptz.RemovePresetAsync(leftover, call), token), () => facts.RemoveAccepted = false).ConfigureAwait(false);
                if (removed)
                {
                    facts.RemoveAccepted = true;
                    IReadOnlyList<PtzPreset>? last = null;
                    if (await Try(async () => last = await CallAsync(id, PtzOperation.ReadPresets, ptz.GetPresetsAsync, token).ConfigureAwait(false), () => { }).ConfigureAwait(false) && last is not null)
                    {
                        facts.RemovedPresetGone = last.All(preset => preset.Token != leftover);
                        if (facts.RemovedPresetGone == true)
                        {
                            facts.TestPresetToken = null;
                        }
                    }
                }
            }

            if (facts.Start is { } home && facts.AbsoluteReached == true && ptz.Node.CanAbsolute)
            {
                bool back = await Try(() => CallAsync(id, PtzOperation.SelfTest, call => ptz.AbsoluteMoveAsync(new PtzPosition(home.Pan, home.Tilt, home.Zoom), call), token), () => { }).ConfigureAwait(false);
                if (!back)
                {
                    notes.Add("The camera could not be put back where it was.");
                }
            }
            else if (facts.Start is not null)
            {
                notes.Add("The camera may not be where it was before the test: it cannot be sent back to a position.");
            }
        }
        catch (OperationCanceledException)
        {
            notes.Add("Putting the camera back ran out of time.");
        }
        catch (PtzProblemException)
        {
            notes.Add("The camera could not be put back, because it stopped answering.");
        }
    }

    /// <summary>
    /// Click to move's check (2026-11-15): one click to the right of the middle through the chain a click takes, every move checked, and the record it keeps;
    /// a note says what it came to. Judged with what the test found so far (whether the position is known to change).
    /// </summary>
    private async Task ClickCheckAsync(CameraRecord camera, IPtz ptz, SelfTestState facts, List<string> notes, CancellationToken token)
    {
        string id = camera.Id;
        PtzCapabilities sofar = PtzSelfTestDecision.Decide(facts.ToFacts(ptz.Node.HomeSupported), time.GetUtcNow()) with { Node = NodeFacts(ptz.Node), Response = store.Capabilities(id)?.Response };

        // Only on a camera seen to move: on one that was not, a click is not offered, and its refusal would read as a fault.
        if (!sofar.CanMove)
        {
            return;
        }

        // A camera whose position does not change cannot be waited still by it: the moves before are given the time of a step to end, or the picture
        // would see them as this one's.
        await options.Pause(StepWait(sofar), token).ConfigureAwait(false);
        PtzStepsRecord cleared = PtzStepsRecord.Cleared(time.GetUtcNow());
        store.SaveSteps(id, cleared);
        try
        {
            // A miss is believed only once confirmed: up to three clicks, right then back, while the record says a move missed once and is not decided.
            for (int click = 0; click < 3; click++)
            {
                PtzStepsRecord now = store.Capabilities(id)?.Steps ?? cleared;
                await ClickChainAsync(camera, sofar with { Steps = now }, ptz, click % 2 == 0 ? 0.7 : 0.3, 0.5, null, always: click == 0, options.SelfTestBudget, null, () => { }, null, token).ConfigureAwait(false);
                if (store.Capabilities(id)?.Steps is not { } after || (after.StepsMissed == 0 && after.PulsesMissed == 0))
                {
                    break;
                }
            }
        }
        catch (PtzProblemException failure) when (failure.Status == StatusCodes.Status422UnprocessableEntity)
        {
            notes.Add($"Click to move: {failure.Title}.");
            return;
        }

        PtzStepsRecord? seen = store.Capabilities(id)?.Steps;
        string? note = seen switch
        {
            { Steps: PtzStepVerdict.Works } => null,
            { Pulses: PtzStepVerdict.Ignored } => "Click to move: the camera did not turn on its steps or on short turns, so click to move and Follow are off for it.",
            { Steps: PtzStepVerdict.Ignored, Pulses: PtzStepVerdict.Works } => "Click to move: the camera took its steps but did not turn, so a click turns it by short timed turns, which are approximate.",
            { Steps: PtzStepVerdict.Ignored } => "Click to move: the camera took its steps but did not turn, so a click turns it by short timed turns.",
            { Pulses: PtzStepVerdict.Works } => "Click to move: the camera has no steps, so a click turns it by short timed turns, which are approximate.",
            _ => "Click to move could not be checked: the camera's position does not show its moves and its picture was not available.",
        };

        if (note is not null)
        {
            notes.Add(note);
        }
    }

    /// <summary>Runs a step; a refusal by the camera is a result, not an error. Login and reachability failures stop the whole test.</summary>
    private static async Task<bool> Try(Func<Task> step, Action refused)
    {
        try
        {
            await step().ConfigureAwait(false);
            return true;
        }
        catch (PtzProblemException failure) when (failure.Type is not (Problems.CameraLoginRefused or Problems.CameraUnreachable))
        {
            refused();
            return false;
        }
    }

    /// <summary>What the steps saw, as they go.</summary>
    private sealed class SelfTestState
    {
        public PtzPoint? Start { get; set; }

        /// <summary>Something about the camera was seen, so an abort has something to keep.</summary>
        public bool HasLearned => StatusReadable is not null || ContinuousAccepted is not null;

        public bool? StatusReadable { get; set; }

        public bool? ContinuousAccepted { get; set; }

        public bool? PositionChanged { get; set; }

        public bool? MovedOnBothAxes { get; set; }

        public bool? PictureMoved { get; set; }

        public bool? AbsoluteAccepted { get; set; }

        public bool? AbsoluteReached { get; set; }

        public bool? FreeSlotAvailable { get; set; }

        public bool? SetPresetAccepted { get; set; }

        public bool? SavedPresetListed { get; set; }

        public bool? SaveOverwroteExisting { get; set; }

        public bool Overwrote { get; set; }

        public bool? GotoPresetReached { get; set; }

        public bool? RemoveAccepted { get; set; }

        public bool? RemovedPresetGone { get; set; }

        public string? TestPresetToken { get; set; }

        public bool? HomeAccepted { get; set; }

        public bool? HomeReached { get; set; }

        public PtzPoint? HomePosition { get; set; }

        public PtzSelfTestFacts ToFacts(bool homeClaimed) => new()
        {
            ContinuousAccepted = ContinuousAccepted,
            StatusReadable = StatusReadable,
            PositionChangedAfterNudge = PositionChanged,
            PictureMovedAfterNudge = PictureMoved,
            MovedOnBothAxes = MovedOnBothAxes,
            AbsoluteAccepted = AbsoluteAccepted,
            AbsoluteReached = AbsoluteReached,
            FreeSlotAvailable = FreeSlotAvailable,
            SetPresetAccepted = SetPresetAccepted,
            SavedPresetListed = SavedPresetListed,
            SaveOverwroteExisting = SaveOverwroteExisting,
            GotoPresetReached = GotoPresetReached,
            RemoveAccepted = RemoveAccepted,
            RemovedPresetGone = RemovedPresetGone,
            TestPresetToken = TestPresetToken,
            HomeClaimed = homeClaimed,
            HomeAccepted = HomeAccepted,
            HomeReached = HomeReached,
        };
    }
}
