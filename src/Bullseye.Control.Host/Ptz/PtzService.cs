using System.Collections.Concurrent;
using System.Globalization;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Autotrack;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Security;

namespace Bullseye.Control.Host.Ptz;

/// <summary>What an action came to. <paramref name="Ok"/>: the camera took it. <paramref name="Verified"/>: Bullseye then read the camera and saw it happen.</summary>
/// <param name="Note">What really happened, in plain words, whenever it is not simply "done and seen".</param>
/// <param name="SeenTurning">For a click to move that was checked: whether the camera was seen to turn; null when it was not checked or nothing could tell.</param>
public sealed record PtzActionResult(bool Ok, bool Verified, string Note, PtzPresetView? Preset = null, PtzPoint? Position = null, bool Superseded = false, string? Method = null, PtzTiming? Timing = null, bool? SeenTurning = null);

/// <summary>
/// Where the time of a move went: <paramref name="Prepare"/> is the lease and the camera's session, <paramref name="Queue"/> the wait in the camera's queue, and
/// <paramref name="Send"/> the round trip to the camera. For a stop the queue is zero and the send is the whole wait (behind a send in progress, then the stop itself).
/// </summary>
public sealed record PtzTiming(TimeSpan Prepare, TimeSpan Queue, TimeSpan Send);

/// <summary>Where a camera points (<paramref name="Position"/>) on its absolute pan and tilt ranges.</summary>
public sealed record PtzPlace(PtzPoint Position, PtzSpan Pan, PtzSpan Tilt)
{
    /// <summary>How far the camera is zoomed, a share of its absolute zoom range (0 the widest); null where it does not say.</summary>
    public double? ZoomLevel { get; init; }
}

/// <summary>A preset as the API shows it.</summary>
public sealed record PtzPresetView(string Key, string Name, string Kind, string? Token, bool Missing, string? CameraName, PtzPoint? Position, DateTimeOffset? LastSeen, bool IsHome);

/// <summary>The presets of a camera as the camera lists them now, with Bullseye's names.</summary>
public sealed record PtzPresetList(IReadOnlyList<PtzPresetView> Presets, IReadOnlyList<string> Imported, IReadOnlyList<string> Vanished);

/// <summary>What the panel may offer for a camera: only what passed the self-test, plus the read-only basics.</summary>
public sealed record PtzOffer(
    bool Move,
    bool Zoom,
    bool Center,
    bool Presets,
    bool SavePreset,
    string? SaveStorage,
    bool RemovePreset,
    bool GoHome,
    bool SetHome,
    string? HomeKind,
    bool SelfTest,
    bool Nudge = false,
    bool CenterApproximate = false,
    bool Follow = false,
    bool FollowZoom = false);

public sealed record PtzCapabilitiesView(bool HasPtz, bool Tested, PtzCapabilities Capabilities, PtzOffer Offer)
{
    /// <summary>The measured response's speeds, read with the view shares in use now; null when the response has not been measured.</summary>
    public Bullseye.Control.Domain.Autotrack.PtzResponseSpeeds? ResponseSpeeds { get; init; }

    /// <summary>What click to move's moves were seen to do, and how they go now (2026-11-15).</summary>
    public PtzStepsView? Steps { get; init; }

    /// <summary>
    /// The camera has no way home (<see cref="PtzCapabilities.NoWayHome"/>) and the box moved it, or it was switched off away from home and not taken home:
    /// it stays away, its zones paused, until its idle time (five minutes when that is 0) ran out with no further move and Bullseye counts it home.
    /// </summary>
    public bool PositionUnknown { get; init; }

    /// <summary>
    /// With <see cref="PositionUnknown"/> on a camera with no way home: how long until Bullseye counts it home by itself and its zones resume (its idle time
    /// after it was left alone). Null when nothing will: no idle time, or a camera only a person can say is home.
    /// </summary>
    public TimeSpan? ZonesResumeIn { get; init; }

    /// <summary>The camera reports PTZ but <c>ptz.enabled</c> is off: it counts as fixed, so <see cref="HasPtz"/> is false and nothing is offered.</summary>
    public bool SwitchedOff { get; init; }

    /// <summary>The camera has a privacy mask, so it does not turn: no move, zoom or click to move is offered.</summary>
    public bool Masked { get; init; }
}

/// <summary>What deleting or rewriting a preset came to: done, or held back because something uses it.</summary>
public sealed record PtzDeleteResult(PtzActionResult? Done, IReadOnlyList<PtzPresetUse> Uses);

/// <summary>The part of a model's PTZ that is known without testing. Empty to begin with: profiles are added as test cameras show the need.</summary>
public sealed record PtzQuirk(bool CanSavePreset, bool CanRemovePreset);

public interface IPtzQuirkProfiles
{
    PtzQuirk? Lookup(string manufacturer, string model);
}

/// <summary>No model is known to work without a test yet.</summary>
public sealed class NoPtzQuirkProfiles : IPtzQuirkProfiles
{
    public PtzQuirk? Lookup(string manufacturer, string model) => null;
}

/// <summary>
/// A camera's PTZ for the API: moves through leases, presets whose names live in Bullseye and that are verified after
/// every write, and the self-test that says what the camera really does. Every answer says what really happened; nothing is reported as done
/// that was not seen.
/// <para>
/// Untested cameras: moving, stopping, zooming, click-to-center and going to a camera's presets are offered, because
/// every PTZ camera does them and they change nothing stored on it. Saving, home and stored positions are offered only after the
/// self-test passed them, or a quirk profile says the model works.
/// </para>
/// </summary>
public sealed partial class PtzService(
    CameraStore cameras,
    PtzStore store,
    PtzSessions sessions,
    PtzLeases leases,
    PtzReadGate reads,
    IEnumerable<IPtzPresetUsers> presetUsers,
    IPtzQuirkProfiles quirks,
    PtzOptions options,
    TimeProvider time,
    ILoggerFactory loggers,
    PtzStopAlerts? stopAlerts = null,
    SettingsStore? settings = null,
    PtzRoundTrips? roundTrips = null,
    Analysis.IAiHost? pictures = null,
    Stills.PrivacyMasks? privacyMasks = null,
    PtzParking? parking = null) : IPtzSessionEnds, IDisposable, IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, PtzCameraActor> _actors = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _deleting = new(StringComparer.Ordinal);

    /// <summary>The last move each camera was sent since its last stop, so that only the first send of a move and a turn are logged at Information.</summary>
    private readonly ConcurrentDictionary<string, (PtzVelocity Velocity, bool Held)> _lastMoveLogged = new(StringComparer.Ordinal);

    /// <summary>The direction of the last held move each camera had sent on one axis since its last stop, so that only the first of a direction is logged at Information.</summary>
    private readonly ConcurrentDictionary<string, (int Pan, int Tilt, bool PanKept)> _lastOneAxisLogged = new(StringComparer.Ordinal);
    private int _closed;
    private readonly ILogger _logger = loggers.CreateLogger(ControlLog.ApiCategory);

    // ---- what the camera is and does

    /// <summary>What is offered for the camera. An untested camera is looked at live; a tested one is answered from its record.</summary>
    public Task<PtzCapabilitiesView> CapabilitiesAsync(string cameraId, CancellationToken cancellationToken)
    {
        _ = Camera(cameraId);
        return reads.ReadAsync("capabilities", cameraId, () => ReadCapabilitiesAsync(cameraId));
    }

    private async Task<PtzCapabilitiesView> ReadCapabilitiesAsync(string cameraId)
    {
        CancellationToken cancellationToken = CancellationToken.None;
        CameraRecord camera = Camera(cameraId);
        PtzCapabilities? stored = store.Capabilities(cameraId);
        if (stored is { Node: not null })
        {
            // The panel is being opened: the camera's session is opened now, in the background, so that the first press does not pay for it.
            // The answer is what is kept, at once, tested or not; a node read long ago is read again behind it.
            Warm(camera);
            RefreshNodeIfOld(camera, stored);
            return View(camera, true, Effective(camera, stored));
        }

        if (camera.DeviceService is null)
        {
            return View(camera, false, PtzCapabilities.Untested);
        }

        IPtz? ptz = await OpenOrNullAsync(camera, PtzOperation.ReadStatus, cancellationToken).ConfigureAwait(false);
        if (ptz is null)
        {
            return View(camera, false, PtzCapabilities.Untested);
        }

        // Kept (as a claim, never with a model's quirks), so that the next opening of the view does not wait for the camera's session.
        // A response measured before the node was kept is shown with it.
        PtzCapabilities found = PtzCapabilities.Untested with { Node = NodeFacts(ptz.Node), NodeReadAt = time.GetUtcNow(), Response = stored?.Response, Steps = stored?.Steps };
        KeepNode(cameraId, found.Node, onlyIfMissing: true);
        return View(camera, true, Effective(camera, found));
    }

    /// <summary>
    /// Writes the node facts into the camera's record and nothing else, in one transaction (<see cref="PtzStore.SaveNode"/>): a test's results,
    /// written at any moment, stay as they are. With <paramref name="onlyIfMissing"/>, a record that has a node already is left alone. A camera
    /// deleted meanwhile is not written.
    /// </summary>
    private void KeepNode(string cameraId, PtzNodeFacts? node, bool onlyIfMissing) =>
        _ = store.SaveNode(cameraId, node, node is null ? null : time.GetUtcNow(), onlyIfMissing);

    /// <summary>
    /// Reads the camera's node again, in the background, when what is kept is older than <see cref="PtzOptions.NodeLife"/>. One at a time for a camera
    /// (the read gate shares one in flight) and at most one a minute (a camera that does not answer is not opened on every view). Nothing escapes it.
    /// </summary>
    private void RefreshNodeIfOld(CameraRecord camera, PtzCapabilities stored)
    {
        DateTimeOffset now = time.GetUtcNow();
        if (Volatile.Read(ref _closed) != 0 || (stored.NodeReadAt is { } read && now - read < options.NodeLife))
        {
            return;
        }

        if (_nodeNotBefore.TryGetValue(camera.Id, out DateTimeOffset notBefore) && now < notBefore)
        {
            return;
        }

        PtzTarget? target;
        try
        {
            target = TargetOf(camera);
        }
        catch (PtzProblemException)
        {
            // The login cannot be opened: a move says so; the view is answered from what is kept.
            return;
        }

        if (target is null)
        {
            return;
        }

        _nodeNotBefore[camera.Id] = now + WarmBackOff;
        _ = reads.ReadAsync("node", camera.Id, () => RefreshNodeAsync(camera.Id, target));
    }

    private async Task<bool> RefreshNodeAsync(string cameraId, PtzTarget target)
    {
        try
        {
            PtzNode? node = await sessions.ReadNodeAsync(cameraId, target, CancellationToken.None).ConfigureAwait(false);
            PtzCapabilities? before = store.Capabilities(cameraId);
            if (before is null)
            {
                return false;
            }

            if (node is null)
            {
                // The camera answered and has no PTZ any more. An untested record forgets its node, so the next view asks the camera, as it did before
                // anything was kept; a test's record is kept until the test is run again.
                if (!before.Tested)
                {
                    KeepNode(cameraId, null, onlyIfMissing: false);
                }

                ControlLog.PtzNodeRefreshed(_logger, cameraId, false, true);
                return true;
            }

            PtzNodeFacts facts = NodeFacts(node);
            KeepNode(cameraId, facts, onlyIfMissing: false);
            reads.Invalidate(cameraId);
            ControlLog.PtzNodeRefreshed(_logger, cameraId, true, facts != before.Node);
            return true;
        }
        catch (OperationCanceledException)
        {
            ControlLog.PtzNodeRefreshFailed(_logger, cameraId, "no answer within the call limit");
            return false;
        }
        catch (Exception)
        {
            ControlLog.PtzNodeRefreshFailed(_logger, cameraId, "the camera refused or failed");
            return false;
        }
    }

    private readonly ConcurrentDictionary<string, DateTimeOffset> _nodeNotBefore = new(StringComparer.Ordinal);

    /// <summary>Opens the camera's session ahead of the first move. Fire and forget: an opening that fails is found again, and reported, by the move that needs it.</summary>
    private void Warm(CameraRecord camera)
    {
        if (TargetOf(camera) is not { } target)
        {
            return;
        }

        // Once per idle period: a read every few seconds (the blocked poll) does not open a session each time, and a camera that did not answer is left alone for a minute.
        DateTimeOffset now = time.GetUtcNow();
        if (_warmNotBefore.TryGetValue(camera.Id, out DateTimeOffset notBefore) && now < notBefore)
        {
            return;
        }

        _warmNotBefore[camera.Id] = now + options.SessionIdle;
        _ = WarmAsync(camera.Id, target);
    }

    private async Task WarmAsync(string cameraId, PtzTarget target)
    {
        try
        {
            _ = await sessions.GetAsync(cameraId, target, CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The opening ran out of its limit. Nobody waits for this one.
            _warmNotBefore[cameraId] = time.GetUtcNow() + WarmBackOff;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // Nobody waits for this one.
            _warmNotBefore[cameraId] = time.GetUtcNow() + WarmBackOff;
        }
    }

    private static readonly TimeSpan WarmBackOff = TimeSpan.FromMinutes(1);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _warmNotBefore = new(StringComparer.Ordinal);

    private PtzCapabilities Effective(CameraRecord camera, PtzCapabilities caps)
    {
        if (caps.Tested || quirks.Lookup(camera.Manufacturer, camera.Model) is not { } quirk)
        {
            return caps;
        }

        PtzCapabilities result = quirk.CanSavePreset ? caps with { CanSavePreset = true, CanRemovePreset = quirk.CanRemovePreset } : caps;
        if (!quirk.CanRemovePreset)
        {
            // A profile that says no is as known as a measured no; its words say it is the model, not a test.
            var reasons = new Dictionary<string, string>(result.Reasons, StringComparer.Ordinal) { ["canRemovePreset"] = QuirkNoRemoval };
            result = result with { CanRemovePreset = false, Reasons = reasons };
        }

        return result;
    }

    private const string QuirkNoRemoval = "This camera model can't remove presets from the camera.";

    /// <summary>True when removing a preset from the camera is known not to work: a test measured a no, or the model's profile says so. Untested and unprofiled is unknown, which is "try".</summary>
    private static bool RemovalIsKnownNo(PtzCapabilities caps) =>
        caps.Tested ? !caps.CanRemovePreset : caps.Reasons.ContainsKey("canRemovePreset");

    private PtzCapabilitiesView View(CameraRecord camera, bool hasPtz, PtzCapabilities caps)
    {
        // PTZ controls switched off (ptz.enabled): a fixed camera that says it has PTZ. The probe's answer is kept, and the camera counts as fixed.
        bool switchedOff = hasPtz && settings?.Resolve(camera.Id).Settings.PtzEnabled == false;
        hasPtz &= !switchedOff;
        PtzNodeFacts node = caps.Node ?? new PtzNodeFacts();
        // The controls follow what the camera says it can do, unless its test sent it a turn and saw nothing confirm it (2026-12-08, which replaces "the
        // test's verdict never takes them away" of 2026-10-29: since the picture is checked too, a camera whose buttons work is seen to move, with detection on).
        // Such a camera, and one with a privacy mask, does not turn: no pad, zoom, tap or click whose every press does nothing; Masked says why for a mask.
        bool masked = hasPtz && Masked(camera.Id);
        bool move = hasPtz && !masked && !caps.NotSeenToMove;
        (PtzStepRoute route, _, _) = RouteOf(camera, caps);
        (PtzStepRoute clickRoute, _, _) = RouteOf(camera, ClickCaps(caps));
        // A camera's slot whenever it can save one; a position Bullseye keeps only as the fallback.
        string? storage = caps.CanSavePreset ? "camera" : caps.CanKeepPositions ? "position" : null;
        string? home = caps.HomeWorks ? "camera" : caps.CanKeepPositions ? "stored" : null;
        var offer = new PtzOffer(
            Move: move && node.ContinuousPanTilt,
            Zoom: move && node.ContinuousZoom,
            // Click to move needs a relative move or an absolute one (as PtzStepSpaces counts it). A camera with only continuous moves has none since the owner
            // removed the generic mode (2026-10-29); its pad and taps stay.
            // Since 2026-11-15 a camera whose steps were seen not to turn it is clicked by pulses, approximate; one that nothing turns is not offered it.
            Center: move && (clickRoute == PtzStepRoute.Pulses || (clickRoute == PtzStepRoute.Steps && (node.RelativePanTilt || (node.Absolute && (caps.CanReportPosition || !caps.Tested))))),
            Presets: hasPtz,
            SavePreset: hasPtz && storage is not null,
            SaveStorage: hasPtz ? storage : null,
            RemovePreset: hasPtz && !RemovalIsKnownNo(caps),
            // The Home button shows only where going home works: the camera's own home passed the test, or a home Bullseye keeps is set.
            GoHome: hasPtz && (home == "camera" || (home == "stored" && store.Find(camera.Id, PtzKeys.Home) is { Position: not null })),
            SetHome: hasPtz && home is not null && !(home == "camera" && node.HomeFixed),
            HomeKind: hasPtz ? home : null,
            SelfTest: hasPtz,
            // A tap is a short continuous move, or a relative step on a camera that takes steps only (PtzNudge.Choose).
            Nudge: move && (node.ContinuousPanTilt || node.ContinuousZoom || node.RelativePanTilt),
            CenterApproximate: move && clickRoute == PtzStepRoute.Pulses,
            // A camera nothing turns cannot follow; the box refuses it too (AutotrackApi.Off). The test's "does not move" takes Follow and
            // click to move away, unlike the pad, whose buttons stay (2026-10-29).
            // A camera with a privacy mask does not turn, so nothing that only turns it is offered either. A camera with no way home never follows (2026-12-06).
            Follow: move && route != PtzStepRoute.None && !caps.NoWayHome,
            // Autotrack zooms by timed continuous zooms whatever turns the camera: offered where it zooms and says how far.
            FollowZoom: move && AutotrackFollow.CanZoom(caps, route) && !caps.NoWayHome);
        // Switched off away from home and not taken home: unknown, as for a camera with no way home that the box moved.
        bool positionUnknown = (hasPtz && PositionUnknown(camera.Id, caps)) || parking?.Unknown(camera.Id) == true;
        return new PtzCapabilitiesView(hasPtz, caps.Tested, caps, offer)
        {
            PositionUnknown = positionUnknown,
            ZonesResumeIn = positionUnknown ? ZonesResumeIn(camera.Id, caps) : null,
            ResponseSpeeds = caps.Response is { } response ? ResponseSpeeds(camera.Id, response) : null,
            Steps = hasPtz ? StepsView(camera, caps) : null,
            SwitchedOff = switchedOff,
            Masked = masked,
        };
    }

    // ---- moves

    public Task<PtzActionResult> MoveAsync(string cameraId, PtzHolder holder, double pan, double tilt, double zoom, TimeSpan timeout, CancellationToken cancellationToken) =>
        MoveAsync(cameraId, holder, pan, tilt, zoom, timeout, PtzLeases.ManualPriority, cancellationToken);

    /// <summary>
    /// A continuous move at the lease <paramref name="priority"/> of its holder (autotrack's is <see cref="PtzLeases.AutotrackPriority"/>); a person's is manual.
    /// <paramref name="grace"/> null is a held move (the watchdog's grace after its timeout, the camera's long timeout); <see cref="TimeSpan.Zero"/> is a timed
    /// move that ends on its timeout, the camera's own timeout with it (autotrack's moves, 2026-11-23: the next waits for its end).
    /// </summary>
    public async Task<PtzActionResult> MoveAsync(
        string cameraId, PtzHolder holder, double pan, double tilt, double zoom, TimeSpan timeout, int priority, CancellationToken cancellationToken, TimeSpan? grace = null)
    {
        long begun = time.GetTimestamp();
        CameraRecord camera = Camera(cameraId);
        PtzCapabilities caps = Effective(camera, store.Capabilities(cameraId) ?? PtzCapabilities.Untested);
        PtzLease lease = await LeaseAsync(cameraId, holder, priority, cancellationToken).ConfigureAwait(false);
        IPtz ptz = await OpenAsync(camera, PtzOperation.Move, cancellationToken).ConfigureAwait(false);
        PtzNode node = ptz.Node;
        if ((pan != 0 || tilt != 0) && node.ContinuousPan is null)
        {
            throw PtzProblemException.Unsupported("This camera doesn't pan or tilt on request", "It takes no continuous move.");
        }

        if (zoom != 0 && node.ContinuousZoom is null)
        {
            throw PtzProblemException.Unsupported("This camera doesn't zoom on request", "It takes no continuous zoom.");
        }

        // A camera that moves on one axis at a time is sent the person's main direction only (a tie is pan), before the axis corrections, which only swap and
        // turn round and so keep the larger the larger.
        (double askedPan, double askedTilt) = OneAxisIfNeeded(cameraId, caps, pan, tilt);

        // The one place the person's axis corrections are applied: every client, and every later plugin, asks for "up" and gets it.
        (double sentPan, double sentTilt) = AxesOf(cameraId).Apply(askedPan, askedTilt);
        TimeSpan prepare = time.GetElapsedTime(begun);
        (bool sent, PtzSendTiming timing) = await ThroughActorAsync(WithActorAsync(cameraId, actor => actor.MoveTimedAsync(new PtzVelocity(sentPan, sentTilt, zoom), timeout, lease.Epoch, cancellationToken, grace)), PtzOperation.Move).ConfigureAwait(false);
        ControlLog.PtzMoveTimed(_logger, cameraId, (long)prepare.TotalMilliseconds, (long)timing.Queue.TotalMilliseconds, (long)timing.Send.TotalMilliseconds, sent);
        return new PtzActionResult(true, false, sent ? "The camera was told to move. It stops by itself when the commands stop." : "A newer move took the place of this one.", Superseded: !sent, Timing: new PtzTiming(prepare, timing.Queue, timing.Send));
    }

    /// <summary>
    /// A held move as the camera takes it: as asked, unless its test found it moves on one axis at a time (<see cref="PtzCapabilities.CanMoveDiagonally"/>), when
    /// only the larger of pan and tilt is kept (<see cref="PtzGeometry.OneAxis"/>). Zoom is not touched.
    /// </summary>
    private (double Pan, double Tilt) OneAxisIfNeeded(string cameraId, PtzCapabilities caps, double pan, double tilt)
    {
        if (!caps.Tested || caps.CanMoveDiagonally || pan == 0 || tilt == 0)
        {
            return (pan, tilt);
        }

        (double keptPan, double keptTilt) = PtzGeometry.OneAxis(pan, tilt);
        (int, int, bool) direction = (Math.Sign(pan), Math.Sign(tilt), keptPan != 0);
        bool again = _lastOneAxisLogged.TryGetValue(cameraId, out (int, int, bool) last) && last == direction;
        _lastOneAxisLogged[cameraId] = direction;
        ControlLog.PtzMoveOneAxis(_logger, again ? LogLevel.Debug : LogLevel.Information, cameraId, pan, tilt, keptPan, keptTilt);
        return (keptPan, keptTilt);
    }

    /// <summary>A stop that goes at once (an exit, a tab closing).</summary>
    public Task<PtzActionResult> StopAsync(string cameraId, PtzHolder holder, CancellationToken cancellationToken) => StopAsync(cameraId, holder, false, cancellationToken);

    /// <summary>
    /// A stop. <paramref name="letGo"/>: a person letting go of a control, which moves a tap at least <see cref="PtzOptions.MinMove"/> from its first send;
    /// any other stop goes at once.
    /// </summary>
    public Task<PtzActionResult> StopAsync(string cameraId, PtzHolder holder, bool letGo, CancellationToken cancellationToken) =>
        StopAsync(cameraId, holder, letGo, PtzLeases.ManualPriority, cancellationToken);

    /// <summary>A stop at the lease <paramref name="priority"/> of its holder (autotrack's is <see cref="PtzLeases.AutotrackPriority"/>); a person's is manual.</summary>
    public async Task<PtzActionResult> StopAsync(string cameraId, PtzHolder holder, bool letGo, int priority, CancellationToken cancellationToken)
    {
        long begun = time.GetTimestamp();
        _ = Camera(cameraId);
        await LeaseAsync(cameraId, holder, priority, cancellationToken, turning: false).ConfigureAwait(false);
        TimeSpan prepare = time.GetElapsedTime(begun);
        long waiting = time.GetTimestamp();
        await ThroughActorAsync(WithActorVoidAsync(cameraId, actor => actor.StopAsync(letGo ? options.MinMove : TimeSpan.Zero, cancellationToken)), PtzOperation.Stop).ConfigureAwait(false);
        leases.Stop(cameraId, holder);
        return new PtzActionResult(true, false, "The camera was told to stop.", Timing: new PtzTiming(prepare, TimeSpan.Zero, time.GetElapsedTime(waiting)));
    }

    /// <summary>
    /// A nudge (the page's buttons on a camera that takes steps only): a continuous move that ends after <see cref="PtzNudge.TimedMilliseconds"/> where the
    /// camera moves continuously, otherwise a small relative move. The page's buttons on a continuous camera hold a move from the press to the release instead. <paramref name="pan"/>, <paramref name="tilt"/> and <paramref name="zoom"/> are directions, -1..1 (pan right, tilt up, zoom in are positive). The same
    /// lease, queue and stops as any move; the person's axis corrections apply.
    /// </summary>
    public async Task<PtzActionResult> NudgeAsync(string cameraId, PtzHolder holder, double pan, double tilt, double zoom, CancellationToken cancellationToken)
    {
        long begun = time.GetTimestamp();
        CameraRecord camera = Camera(cameraId);
        PtzCapabilities caps = Effective(camera, store.Capabilities(cameraId) ?? PtzCapabilities.Untested);
        PtzLease lease = await LeaseAsync(cameraId, holder, PtzLeases.ManualPriority, cancellationToken).ConfigureAwait(false);
        IPtz ptz = await OpenAsync(camera, PtzOperation.Move, cancellationToken).ConfigureAwait(false);
        PtzNode node = ptz.Node;
        // A continuous pulse wherever the camera moves continuously (the self-test judges that), whatever the move mode, which decides click to move only
        // (the PTZ tap brief, 2026-10-27); a relative step on a camera that takes steps only.
        PtzNudgeKind kind = PtzNudge.Choose(
            node.CanRelativePanTilt,
            node.RelativeZoom is not null || node.FovZoom is not null,
            node.ContinuousPan is not null,
            node.ContinuousZoom is not null,
            pan,
            tilt,
            zoom);
        if (kind == PtzNudgeKind.Unsupported)
        {
            throw PtzProblemException.Unsupported("This camera can't be nudged", "It takes neither a relative nor a continuous move for that.");
        }

        (double sentPan, double sentTilt) = AxesOf(cameraId).Apply(pan, tilt);
        if (kind == PtzNudgeKind.Timed)
        {
            // A tap comes from a button on one axis; one on both is sent on its larger, as a held move is, to a camera that moves on one axis at a time.
            (double tapPan, double tapTilt) = caps.Tested && !caps.CanMoveDiagonally ? PtzGeometry.OneAxis(pan, tilt) : (pan, tilt);
            (sentPan, sentTilt) = AxesOf(cameraId).Apply(tapPan, tapTilt);

            // Ended by the camera's own timeout and, a moment later, by the stop of the camera's loop, which counts from the camera's answer.
            TimeSpan prepared = time.GetElapsedTime(begun);
            (bool timedSent, PtzSendTiming timed) = await ThroughActorAsync(
                WithActorAsync(cameraId, actor => actor.MoveTimedAsync(new PtzVelocity(sentPan * PtzNudge.TimedSpeed, sentTilt * PtzNudge.TimedSpeed, zoom * PtzNudge.TimedSpeed), TimeSpan.FromMilliseconds(PtzNudge.TimedMilliseconds), lease.Epoch, cancellationToken, TimeSpan.Zero)),
                PtzOperation.Move).ConfigureAwait(false);
            return new PtzActionResult(true, false, timedSent ? "The camera was told to move for a moment." : "A newer move took the place of this one.", Superseded: !timedSent, Method: "timed", Timing: new PtzTiming(prepared, timed.Queue, timed.Send));
        }

        using PtzScriptHandle script = await ScriptAsync(cameraId, cancellationToken, yieldsToMoves: true).ConfigureAwait(false);
        PtzCenterPlan plan = PtzGeometry.Nudge(sentPan, sentTilt, zoom, Spaces(node), zoomLevel: null)
            ?? throw PtzProblemException.Unsupported("This camera can't be nudged", "It has no relative move for pan and tilt.");
        TimeSpan prepare = time.GetElapsedTime(begun);
        long sending = time.GetTimestamp();
        ControlLog.PtzStepSent(_logger, cameraId, "relative", plan.Pan, plan.Tilt, plan.Zoom, plan.Fov ? PtzMessages.PanTiltFovSpace : node.RelativePanTiltSpace ?? PtzMessages.PanTiltTranslationGeneric);
        await CallAsync(cameraId, PtzOperation.Move, token => ptz.RelativeMoveAsync(new PtzRelativeMove(plan.Pan, plan.Tilt, plan.Zoom, plan.Fov), token), script.Token).ConfigureAwait(false);
        script.Moved();
        TimeSpan send = time.GetElapsedTime(sending);
        Sent(cameraId, "nudge", send);
        return new PtzActionResult(true, false, "The camera was told to move a small step.", Method: plan.Method, Timing: new PtzTiming(prepare, TimeSpan.Zero, send));
    }

    public async Task<PtzActionResult> ZoomAsync(string cameraId, PtzHolder holder, double velocity, TimeSpan timeout, CancellationToken cancellationToken)
    {
        CameraRecord camera = Camera(cameraId);
        if (velocity == 0)
        {
            PtzLease stopping = await LeaseAsync(cameraId, holder, PtzLeases.ManualPriority, cancellationToken, turning: false).ConfigureAwait(false);

            // Ends the zoom and nothing else: a pan that goes on goes on, and is stopped at its own time.
            await ThroughActorAsync(WithActorAsync(cameraId, actor => actor.ZoomAsync(0, timeout, stopping.Epoch, cancellationToken)), PtzOperation.Zoom).ConfigureAwait(false);
            return new PtzActionResult(true, false, "The zoom was told to stop.");
        }

        PtzLease lease = await LeaseAsync(cameraId, holder, PtzLeases.ManualPriority, cancellationToken).ConfigureAwait(false);
        IPtz ptz = await OpenAsync(camera, PtzOperation.Zoom, cancellationToken).ConfigureAwait(false);
        if (ptz.Node.ContinuousZoom is null)
        {
            throw PtzProblemException.Unsupported("This camera doesn't zoom on request", "It takes no continuous zoom.");
        }

        bool sent = await ThroughActorAsync(WithActorAsync(cameraId, actor => actor.ZoomAsync(velocity, timeout, lease.Epoch, cancellationToken)), PtzOperation.Zoom).ConfigureAwait(false);
        return new PtzActionResult(true, false, sent ? "The camera was told to zoom." : "A newer move took the place of this one.", Superseded: !sent);
    }

    /// <summary>
    /// Click to move (click-to-center): <paramref name="x"/> and <paramref name="y"/> are the point of the picture, 0..1 from the top left, which is brought to the
    /// middle. How depends on the camera's move mode (<c>ptz.move_mode</c>): a relative move in the field-of-view space, a calibrated relative move,
    /// or an absolute move to the worked-out position. The answer's method says which (<c>fov</c>, <c>proportional</c>, <c>absolute</c>).
    /// </summary>
    public Task<PtzActionResult> CenterAsync(string cameraId, PtzHolder holder, double x, double y, double? zoomStep, CancellationToken cancellationToken) =>
        CenterAsync(cameraId, holder, x, y, zoomStep, PtzLeases.ManualPriority, cancellationToken);

    /// <summary>A step to a point (as click to move) at the lease <paramref name="priority"/> of its holder: autotrack's steps go this way.</summary>
    public async Task<PtzActionResult> CenterAsync(string cameraId, PtzHolder holder, double x, double y, double? zoomStep, int priority, CancellationToken cancellationToken)
    {
        CameraRecord camera = Camera(cameraId);
        PtzCapabilities caps = Effective(camera, store.Capabilities(cameraId) ?? PtzCapabilities.Untested);
        await LeaseAsync(cameraId, holder, priority, cancellationToken).ConfigureAwait(false);
        long leased = System.Diagnostics.Stopwatch.GetTimestamp();

        // A click on a slow camera can outlast its lease (a manual one is 15 s, autotrack's 5 s): it is renewed while the click runs, so that the camera is not
        // let go of under it (2026-11-16).
        using var renewing = new CancellationTokenSource();
        Task renewal = RenewWhileAsync(cameraId, holder, priority, renewing.Token);
        try
        {
            return await CenterLeasedAsync(camera, holder, caps, x, y, zoomStep, leased, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await renewing.CancelAsync().ConfigureAwait(false);
            await renewal.ConfigureAwait(false);
        }
    }

    /// <summary>How often a lease of <paramref name="life"/> is renewed while a long command holds it: three times a life, so that one late renewal does not lose it.</summary>
    public static TimeSpan LeaseRenewal(TimeSpan life) => life / 3;

    /// <summary>Renews <paramref name="holder"/>'s lease every <see cref="LeaseRenewal"/> while it is still theirs, until <paramref name="stop"/>; never throws.</summary>
    private async Task RenewWhileAsync(string cameraId, PtzHolder holder, int priority, CancellationToken stop)
    {
        TimeSpan life = holder.Kind == PtzHolderKind.Autotrack ? PtzLeases.AutotrackTimeToLive : PtzLeases.ManualTimeToLive;
        int asked = holder.Kind == PtzHolderKind.Autotrack ? Math.Min(priority, PtzLeases.AutotrackPriority) : priority;
        try
        {
            while (true)
            {
                await Task.Delay(LeaseRenewal(life), time, stop).ConfigureAwait(false);
                if (leases.Current(cameraId)?.Holder != holder)
                {
                    // Someone took the camera meanwhile (their stop ends this click too): it is never taken back.
                    return;
                }

                leases.TryAcquire(cameraId, holder, asked, life);
            }
        }
        catch (OperationCanceledException)
        {
            // The click is over.
        }
    }

    private async Task<PtzActionResult> CenterLeasedAsync(CameraRecord camera, PtzHolder holder, PtzCapabilities caps, double x, double y, double? zoomStep, long leased, CancellationToken cancellationToken)
    {
        string cameraId = camera.Id;

        await WaitForRunningClickAsync(cameraId, holder, cancellationToken).ConfigureAwait(false);
        IPtz opened = await OpenAsync(camera, PtzOperation.Center, cancellationToken).ConfigureAwait(false);
        PtzMoveMode mode = MoveMode(cameraId);
        PtzStepKind kind = PtzStepChoice.Choose(mode, StepSpaces(cameraId, opened.Node, caps));
        if (kind == PtzStepKind.Unsupported && mode != PtzMoveMode.Auto)
        {
            throw PtzProblemException.Unsupported("This camera can't move that way", "It does not support the move mode chosen for it. Choose another in its PTZ settings, or auto.");
        }

        (PtzStepsRecord? record, _) = StepsRecordOf(camera, caps);
        if (PtzPulse.Route(NodeFacts(opened.Node), ClickCaps(caps), record, kind != PtzStepKind.Unsupported) == PtzStepRoute.None)
        {
            throw record?.Pulses == PtzStepVerdict.Ignored ? CannotTurn(record) : PtzProblemException.Unsupported("This camera can't move that way", "It has no relative or absolute move for pan and tilt.");
        }

        // A script of the camera's loop: whatever was moving it has been stopped when this starts. The whole chain (a check, a retry, a pulse) runs in it.
        // Its limit is a click's (2026-11-16): the chain's budget, counted from when the lease was taken (so the page's wait, its opening included, stays near
        // the budget), always ends it first, so a slow camera's click answers what it saw, never a 504.
        using PtzScriptHandle script = await ScriptAsync(cameraId, cancellationToken, options.ClickScriptLimit, yieldsToMoves: true).ConfigureAwait(false);
        IPtz ptz = await OpenAsync(camera, PtzOperation.Center, script.Token).ConfigureAwait(false);
        TimeSpan budget = options.ClickBudget - System.Diagnostics.Stopwatch.GetElapsedTime(leased);
        return await ClickChainAsync(camera, caps, ptz, x, y, zoomStep, always: false, budget, holder, script.Moved, script.MayStillLand, script.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// A click to move as an absolute move (the absolute mode): where the camera points now, plus the calibrated offset, in its absolute space; inside the
    /// caller's script. Late is the send still open when the camera did not answer it within <see cref="PtzOptions.SendTimeout"/>.
    /// </summary>
    private async Task<(PtzActionResult Result, SentMove? Late)> AbsoluteStepCoreAsync(string cameraId, IPtz ptz, double x, double y, Action moved, CancellationToken cancellationToken)
    {
        PtzNode node = ptz.Node;
        PtzStatus? status = await TryStatusAsync(cameraId, ptz, cancellationToken).ConfigureAwait(false);
        if (status?.Position is not { } position || node.AbsolutePan is not { } panRange || node.AbsoluteTilt is not { } tiltRange)
        {
            throw PtzProblemException.Unsupported("This camera can't move to a worked-out position", "It does not say where it points, so the absolute move mode has nothing to start from. Choose another move mode.");
        }

        double? zoomLevel = AbsoluteZoomLevel(node, position);
        (double right, double up) = AxesOf(cameraId).Apply(x - 0.5, 0.5 - y);
        (double panShare, double tiltShare) = ViewShares(cameraId);
        PtzPoint target = PtzGeometry.Absolute(0.5 + right, 0.5 - up, Point(position), new PtzSpan(panRange.Min, panRange.Max), new PtzSpan(tiltRange.Min, tiltRange.Max), zoomLevel, panShare, tiltShare, ZoomCurve(cameraId))
            ?? throw PtzProblemException.Unsupported("This camera can't move to a worked-out position", "It does not report its pan and tilt.");
        ControlLog.PtzStepSent(_logger, cameraId, "absolute", target.Pan, target.Tilt, null, node.AbsolutePanTiltSpace ?? PtzMessages.PanTiltPositionGeneric);
        SentMove sending = StartStep(cameraId, call => ptz.AbsoluteMoveAsync(new PtzPosition(target.Pan, target.Tilt, null), call));
        bool answered = await AnsweredInTimeAsync(cameraId, "absolute", sending.Sending, cancellationToken).ConfigureAwait(false);
        moved();
        return (new PtzActionResult(true, false, "The camera was sent to the position worked out from where it pointed; how far it goes varies by camera.", Position: target, Method: "absolute"), answered ? null : sending);
    }

    /// <summary>The zoom as a share of its range, for a camera that reports where it points; null when it does not say.</summary>
    private async Task<double?> ZoomLevelAsync(string cameraId, IPtz ptz, PtzCapabilities caps, CancellationToken cancellationToken)
    {
        if (!caps.CanReportPosition || ptz.Node.AbsoluteZoom is not { Width: > 0 } zoomRange)
        {
            return null;
        }

        PtzStatus? status = await TryStatusAsync(cameraId, ptz, cancellationToken).ConfigureAwait(false);
        return status?.Position?.Zoom is { } zoom ? (zoom - zoomRange.Min) / zoomRange.Width : null;
    }

    /// <summary>
    /// What the camera has for moves by an amount, from its node's spaces. Absolute counts only where the camera can say where it points (the test found so, or
    /// it has not been tested: the move then says what it found). Calibrated when both of the camera's view shares are set, which auto then aims by.
    /// </summary>
    private PtzStepSpaces StepSpaces(string cameraId, PtzNode node, PtzCapabilities caps)
    {
        EffectiveSettings? resolved = settings?.Resolve(cameraId).Settings;
        return new(
            Fov: node.HasFovPanTilt,
            Relative: node.RelativePan is not null && node.RelativeTilt is not null,
            Absolute: node.CanAbsolute && (caps.CanReportPosition || !caps.Tested),
            Calibrated: resolved?.PtzViewPanShare is not null && resolved.PtzViewTiltShare is not null);
    }

    /// <summary>
    /// The mode a move by an amount uses on this camera: its own choice, or auto. The setting is per camera only, so a mode the camera lacks
    /// was chosen for it and is refused in plain words.
    /// </summary>
    private PtzMoveMode MoveMode(string cameraId) => settings?.Resolve(cameraId).Settings.PtzMoveMode ?? PtzMoveMode.Auto;

    // ---- presets

    /// <summary>Reads the camera's presets now, merges them with Bullseye's names and keeps the result.</summary>
    public Task<PtzPresetList> PresetsAsync(string cameraId, CancellationToken cancellationToken)
    {
        _ = Camera(cameraId);
        return reads.ReadAsync("presets", cameraId, () => ReadPresetsAsync(cameraId));
    }

    private async Task<PtzPresetList> ReadPresetsAsync(string cameraId)
    {
        CancellationToken cancellationToken = CancellationToken.None;
        CameraRecord camera = Camera(cameraId);
        IPtz ptz = await OpenAsync(camera, PtzOperation.ReadPresets, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<PtzPreset> listed = await CallAsync(cameraId, PtzOperation.ReadPresets, ptz.GetPresetsAsync, cancellationToken).ConfigureAwait(false);
        PresetMerge merge = PtzPresetMerge.Merge(store.Presets(cameraId), [.. listed.Select(preset => new CameraPreset(preset.Token, preset.Name, preset.Position is { } at ? Point(at) : null))], time.GetUtcNow());
        store.Save(cameraId, merge.Changed);
        return new PtzPresetList([.. merge.Presets.Select(View)], merge.Imported, merge.Vanished);
    }

    /// <summary>
    /// Saves where the camera points as a new preset: in a slot of the camera wherever it can save one, and as a position Bullseye keeps only on a
    /// camera that cannot. <paramref name="slot"/>: optionally, the camera's preset token to save in, which must be free; none
    /// lets the camera choose. A slot asked of a camera whose presets are positions is refused.
    /// </summary>
    public async Task<PtzActionResult> SavePresetAsync(string cameraId, PtzHolder holder, string name, string? slot, CancellationToken cancellationToken)
    {
        string clean = CleanName(name);
        string? asked = CleanSlot(slot);
        CameraRecord camera = Camera(cameraId);
        PtzCapabilities caps = Effective(camera, store.Capabilities(cameraId) ?? PtzCapabilities.Untested);
        if (!caps.CanSave)
        {
            throw NotSaveable(caps);
        }

        if (asked is not null && !caps.CanSavePreset)
        {
            throw PtzProblemException.Invalid("slot", "This camera can't save presets in its slots, so its presets are positions Bullseye keeps. Leave the slot empty.");
        }

        await LeaseAsync(cameraId, holder, PtzLeases.ManualPriority, cancellationToken).ConfigureAwait(false);
        using PtzScriptHandle script = await ScriptAsync(cameraId, cancellationToken).ConfigureAwait(false);
        cancellationToken = script.Token;
        reads.Invalidate(cameraId);
        IPtz ptz = await OpenAsync(camera, PtzOperation.SavePreset, cancellationToken).ConfigureAwait(false);
        return caps.CanSavePreset
            ? await SaveSlotAsync(cameraId, ptz, script, clean, asked, cancellationToken).ConfigureAwait(false)
            : await SavePositionAsync(cameraId, ptz, clean, cancellationToken).ConfigureAwait(false);
    }

    private async Task<PtzActionResult> SavePositionAsync(string cameraId, IPtz ptz, string name, CancellationToken cancellationToken)
    {
        PtzStatus? first = await SettleAsync(cameraId, ptz, cancellationToken).ConfigureAwait(false);
        PtzStatus? second = first is null ? null : await TryStatusAsync(cameraId, ptz, cancellationToken).ConfigureAwait(false);
        if (first?.Position is not { } here || second?.Position is not { } again || !PtzGeometry.Within(Point(here), Point(again), 0.01, 0.01))
        {
            return new PtzActionResult(false, false, "The camera did not hold still long enough to read where it points, so nothing was saved. Try again once it has stopped.");
        }

        var preset = new StoredPreset(PtzKeys.Position(NewId()), PtzPresetKind.Position, name, Point(again), null, null, false, time.GetUtcNow());
        store.Save(cameraId, [preset]);
        bool kept = store.Find(cameraId, preset.Key) is { } read && read.Position == preset.Position && read.Name == name;
        return new PtzActionResult(kept, kept, kept ? "Saved as a position in Bullseye. Nothing was written to the camera." : "The preset could not be read back from Bullseye's store.", View(preset), Point(again));
    }

    private async Task<PtzActionResult> SaveSlotAsync(string cameraId, IPtz ptz, PtzScriptHandle script, string name, string? asked, CancellationToken cancellationToken)
    {
        IReadOnlyList<PtzPreset> before = await CallAsync(cameraId, PtzOperation.ReadPresets, ptz.GetPresetsAsync, cancellationToken).ConfigureAwait(false);
        if (asked is not null && before.Any(preset => preset.Token == asked))
        {
            // A token the camera lists means "overwrite" to it: a new preset never goes there. Saving over one is the preset's own Rewrite.
            throw SlotTaken(asked);
        }

        if (ptz.Node.MaxPresets > 0 && before.Count >= ptz.Node.MaxPresets)
        {
            throw NoFreeSlot();
        }

        PtzStatus? status = await SettleAsync(cameraId, ptz, cancellationToken).ConfigureAwait(false);
        string? returned;
        try
        {
            returned = await CallAsync(cameraId, PtzOperation.SavePreset, token => ptz.SetPresetAsync(name, asked, token), cancellationToken).ConfigureAwait(false);
        }
        catch (PtzProblemException refused) when (asked is not null && refused.Type is not (Problems.CameraLoginRefused or Problems.CameraUnreachable))
        {
            // Many cameras take a token only for a slot they already list, as ONVIF reads it. Once more without one: the camera picks the slot,
            // and the answer says which.
            returned = await CallAsync(cameraId, PtzOperation.SavePreset, token => ptz.SetPresetAsync(name, null, token), cancellationToken).ConfigureAwait(false);
        }

        IReadOnlyList<PtzPreset> after = await CallAsync(cameraId, PtzOperation.ReadPresets, ptz.GetPresetsAsync, cancellationToken).ConfigureAwait(false);

        var known = before.Select(preset => preset.Token).ToHashSet(StringComparer.Ordinal);
        PtzPreset[] added = [.. after.Where(preset => !known.Contains(preset.Token))];
        if (returned is not null && known.Contains(returned))
        {
            return new PtzActionResult(false, false, $"The camera saved over the preset it calls '{NameOf(before, returned)}' instead of using a free slot. That preset now points here. Bullseye did not keep this one.");
        }

        // A camera that answers no token is taken at the slot asked, or at the one new slot in its list.
        PtzPreset? created = returned is not null
            ? added.FirstOrDefault(preset => preset.Token == returned)
            : added.FirstOrDefault(preset => preset.Token == asked) ?? (added.Length == 1 ? added[0] : null);
        if (created is null)
        {
            return new PtzActionResult(false, false, "The camera said it saved the preset, but nothing new is in its list, so nothing was kept. Presets can be saved by position where the camera reports where it points.");
        }

        var stored = new StoredPreset(PtzKeys.Slot(created.Token), PtzPresetKind.Camera, name, created.Position is { } at ? Point(at) : status?.Position is { } here ? Point(here) : null, created.Name ?? name, time.GetUtcNow(), false, time.GetUtcNow());
        store.Save(cameraId, [stored]);

        // Go to it and look: a preset that does not take the camera back is not a preset that works.
        PtzActionResult arrived = await ArriveAtSlotAsync(cameraId, ptz, script, created.Token, stored.Position, cancellationToken).ConfigureAwait(false);
        string kept = PtzPresetMerge.CameraKeptAnotherName(name, created.Name) ? $" The camera calls it '{created.Name}'; Bullseye shows '{name}'." : string.Empty;
        string elsewhere = asked is not null && created.Token != asked ? $" The camera would not use slot {asked}, so it saved in slot {created.Token}." : string.Empty;
        // The save is confirmed by the list. Only a camera that goes back to somewhere else than where it was saved makes it unconfirmed.
        bool wentWrong = stored.Position is not null && arrived.Position is not null && !arrived.Verified;
        return new PtzActionResult(true, !wentWrong, $"Saved in slot {created.Token} of the camera and found in its list.{elsewhere} {arrived.Note}{kept}", View(stored), stored.Position);
    }

    public bool RenamePreset(string cameraId, string key, string name)
    {
        _ = Camera(cameraId);
        RequireKey(key);
        bool renamed = store.Rename(cameraId, key, CleanName(name));
        reads.Invalidate(cameraId);
        return renamed;
    }

    public async Task<PtzDeleteResult> DeletePresetAsync(string cameraId, PtzHolder holder, string key, bool force, CancellationToken cancellationToken)
    {
        CameraRecord camera = Camera(cameraId);
        RequireKey(key);
        StoredPreset preset = store.Find(cameraId, key) ?? throw PtzProblemException.Missing("The preset");
        PtzPresetUse[] uses = [.. presetUsers.SelectMany(source => source.UsesOf(cameraId, key))];
        if (uses.Length > 0 && !force)
        {
            return new PtzDeleteResult(null, uses);
        }

        using PtzScriptHandle script = await ScriptAsync(cameraId, cancellationToken).ConfigureAwait(false);
        cancellationToken = script.Token;
        reads.Invalidate(cameraId);
        if (preset.Kind == PtzPresetKind.Position || preset.Missing)
        {
            store.Delete(cameraId, key);
            return new PtzDeleteResult(new PtzActionResult(true, store.Find(cameraId, key) is null, preset.Kind == PtzPresetKind.Position ? "Removed from Bullseye. The camera held nothing." : "Removed from Bullseye. The camera no longer had it."), uses);
        }

        PtzCapabilities caps = Effective(camera, store.Capabilities(cameraId) ?? PtzCapabilities.Untested);
        if (RemovalIsKnownNo(caps))
        {
            throw !caps.Tested && caps.Reasons.TryGetValue("canRemovePreset", out string? model)
                ? PtzProblemException.Unsupported("This camera doesn't allow removing presets", model)
                : PtzProblemException.Of(PtzFaults.For(PtzOperation.RemovePreset, PtzFaultKind.Unsupported));
        }

        await LeaseAsync(cameraId, holder, PtzLeases.ManualPriority, cancellationToken).ConfigureAwait(false);
        IPtz ptz = await OpenAsync(camera, PtzOperation.RemovePreset, cancellationToken).ConfigureAwait(false);
        string token = PtzKeys.TokenOf(key)!;
        await CallAsync(cameraId, PtzOperation.RemovePreset, call => ptz.RemovePresetAsync(token, call), cancellationToken).ConfigureAwait(false);
        IReadOnlyList<PtzPreset> after = await CallAsync(cameraId, PtzOperation.ReadPresets, ptz.GetPresetsAsync, cancellationToken).ConfigureAwait(false);
        if (after.Any(item => item.Token == token))
        {
            return new PtzDeleteResult(new PtzActionResult(false, false, "The camera said it removed the preset, but it is still in its list. It was kept in Bullseye." + (caps.Tested ? string.Empty : " Run the PTZ test to check what this camera supports.")), uses);
        }

        store.Delete(cameraId, key);
        return new PtzDeleteResult(new PtzActionResult(true, true, "Removed from the camera, and gone from its list."), uses);
    }

    /// <summary>
    /// Saves where the camera points over an existing preset, which keeps its key and its name in Bullseye. Something that uses
    /// it needs <paramref name="force"/>: without it the uses are answered and nothing is touched. A slot is written under the camera's own
    /// name for it, never Bullseye's, and the save is checked in the camera's list. Home has its own Set home.
    /// </summary>
    public async Task<PtzDeleteResult> RewritePresetAsync(string cameraId, PtzHolder holder, string key, bool force, CancellationToken cancellationToken)
    {
        CameraRecord camera = Camera(cameraId);
        RequireKey(key);
        if (key == PtzKeys.Home)
        {
            throw PtzProblemException.Unsupported("Home is not rewritten as a preset", "Use Set home to make this view the home position.");
        }

        StoredPreset preset = store.Find(cameraId, key) ?? throw PtzProblemException.Missing("The preset");
        if (preset.Missing)
        {
            throw NoLongerListed();
        }

        PtzCapabilities caps = Effective(camera, store.Capabilities(cameraId) ?? PtzCapabilities.Untested);
        if (preset.Kind == PtzPresetKind.Camera && !caps.CanSavePreset)
        {
            throw NotSaveable(caps);
        }

        if (preset.Kind == PtzPresetKind.Position && !caps.CanKeepPositions)
        {
            throw PtzProblemException.Unsupported("This camera can't keep a position", "It does not report where it points or take a move to a position, so this view can't be kept as one.");
        }

        PtzPresetUse[] uses = [.. presetUsers.SelectMany(source => source.UsesOf(cameraId, key))];
        if (uses.Length > 0 && !force)
        {
            return new PtzDeleteResult(null, uses);
        }

        await LeaseAsync(cameraId, holder, PtzLeases.ManualPriority, cancellationToken).ConfigureAwait(false);
        using PtzScriptHandle script = await ScriptAsync(cameraId, cancellationToken).ConfigureAwait(false);
        cancellationToken = script.Token;
        reads.Invalidate(cameraId);
        IPtz ptz = await OpenAsync(camera, PtzOperation.SavePreset, cancellationToken).ConfigureAwait(false);
        PtzActionResult done = preset.Kind == PtzPresetKind.Camera
            ? await RewriteSlotAsync(cameraId, ptz, script, preset, cancellationToken).ConfigureAwait(false)
            : await RewritePositionAsync(cameraId, ptz, preset, cancellationToken).ConfigureAwait(false);
        return new PtzDeleteResult(done, uses);
    }

    private async Task<PtzActionResult> RewriteSlotAsync(string cameraId, IPtz ptz, PtzScriptHandle script, StoredPreset preset, CancellationToken cancellationToken)
    {
        string token = PtzKeys.TokenOf(preset.Key)!;

        // Read first: a camera that takes a token it does not list would make the slot again, which is not a rewrite.
        IReadOnlyList<PtzPreset> before = await CallAsync(cameraId, PtzOperation.ReadPresets, ptz.GetPresetsAsync, cancellationToken).ConfigureAwait(false);
        PtzPreset listedBefore = before.FirstOrDefault(item => item.Token == token) ?? throw NoLongerListed();

        PtzStatus? status = await SettleAsync(cameraId, ptz, cancellationToken).ConfigureAwait(false);
        // The camera's own name for the slot, as it lists it: the name in Bullseye is never written to the camera.
        string? cameraName = listedBefore.Name ?? preset.CameraName;
        string? returned = await CallAsync(cameraId, PtzOperation.SavePreset, call => ptz.SetPresetAsync(cameraName, token, call), cancellationToken).ConfigureAwait(false);
        IReadOnlyList<PtzPreset> after = await CallAsync(cameraId, PtzOperation.ReadPresets, ptz.GetPresetsAsync, cancellationToken).ConfigureAwait(false);
        if (returned is not null && returned != token)
        {
            return new PtzActionResult(false, false, $"The camera saved this view in slot {returned} instead of over slot {token}, so Bullseye changed nothing. Reload the list to see the new slot.");
        }

        PtzPreset? listed = after.FirstOrDefault(item => item.Token == token);
        if (listed is null)
        {
            return new PtzActionResult(false, false, $"The camera said it saved over slot {token}, but the slot is no longer in its list, so Bullseye changed nothing. Reload the list.");
        }

        PtzPoint? here = status?.Position is { } now ? Point(now) : null;
        StoredPreset updated = preset with
        {
            Position = listed.Position is { } at ? Point(at) : here ?? preset.Position,
            CameraName = PtzPresetMerge.CleanName(listed.Name) ?? $"Preset {token}",
            LastSeen = time.GetUtcNow(),
            Missing = false,
        };
        store.Save(cameraId, [updated]);

        // A camera that lists the slot somewhere else than where it points did not take the save, however it answered.
        (double panTilt, double zoom) = Tolerance(store.Capabilities(cameraId)?.Node);
        bool listedElsewhere = listed.Position is { } shown && here is { } point && !PtzGeometry.Within(Point(shown), point, panTilt, zoom);
        PtzActionResult arrived = await ArriveAtSlotAsync(cameraId, ptz, script, token, updated.Position, cancellationToken).ConfigureAwait(false);
        bool wentWrong = listedElsewhere || (updated.Position is not null && arrived.Position is not null && !arrived.Verified);
        string note = listedElsewhere
            ? $"Saved this view over slot {token}, but the camera lists that slot at another place than where it points, so the save may not have taken. {arrived.Note}"
            : $"Saved this view over slot {token} and found it in the camera's list. {arrived.Note}";
        return new PtzActionResult(true, !wentWrong, note, View(updated), updated.Position);
    }

    private async Task<PtzActionResult> RewritePositionAsync(string cameraId, IPtz ptz, StoredPreset preset, CancellationToken cancellationToken)
    {
        PtzStatus? first = await SettleAsync(cameraId, ptz, cancellationToken).ConfigureAwait(false);
        PtzStatus? second = first is null ? null : await TryStatusAsync(cameraId, ptz, cancellationToken).ConfigureAwait(false);
        if (first?.Position is not { } here || second?.Position is not { } again || !PtzGeometry.Within(Point(here), Point(again), 0.01, 0.01))
        {
            return new PtzActionResult(false, false, "The camera did not hold still long enough to read where it points, so nothing was changed. Try again once it has stopped.");
        }

        StoredPreset updated = preset with { Position = Point(again) };
        store.Save(cameraId, [updated]);
        bool kept = store.Find(cameraId, preset.Key) is { } read && read.Position == updated.Position && read.Name == preset.Name;
        return new PtzActionResult(kept, kept, kept ? "Saved this view over the position in Bullseye. Nothing was written to the camera." : "The position could not be read back from Bullseye's store.", View(updated), updated.Position);
    }

    public async Task<PtzActionResult> GoToPresetAsync(string cameraId, PtzHolder holder, string key, CancellationToken cancellationToken)
    {
        CameraRecord camera = Camera(cameraId);
        RequireKey(key);
        PtzCapabilities caps = Effective(camera, store.Capabilities(cameraId) ?? PtzCapabilities.Untested);
        await LeaseAsync(cameraId, holder, PtzLeases.ManualPriority, cancellationToken).ConfigureAwait(false);
        using PtzScriptHandle script = await ScriptAsync(cameraId, cancellationToken, yieldsToMoves: true).ConfigureAwait(false);
        cancellationToken = script.Token;
        IPtz ptz = await OpenAsync(camera, PtzOperation.GoToPreset, cancellationToken).ConfigureAwait(false);

        if (PtzKeys.TokenOf(key) is { } token)
        {
            IReadOnlyList<PtzPreset> listed = await CallAsync(cameraId, PtzOperation.ReadPresets, ptz.GetPresetsAsync, cancellationToken).ConfigureAwait(false);
            PtzPreset? preset = listed.FirstOrDefault(item => item.Token == token);
            if (preset is null)
            {
                return new PtzActionResult(false, false, "The camera no longer has this preset. It may have been removed on the camera; reload the list.");
            }

            return Reached(cameraId, key, await ArriveAtSlotAsync(cameraId, ptz, script, token, preset.Position is { } at ? Point(at) : null, cancellationToken).ConfigureAwait(false));
        }

        StoredPreset position = store.Find(cameraId, key) ?? throw PtzProblemException.Missing("The preset");
        if (position.Position is not { } target || !caps.CanAbsolute && !ptz.Node.CanAbsolute)
        {
            throw PtzProblemException.Unsupported("This camera can't go to a stored position", "It takes no absolute move.");
        }

        return Reached(cameraId, key, await ArriveAtPositionAsync(cameraId, ptz, script, target, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Raised when the camera took a go-to-preset, with the preset's key (a camera sent to autotrack's return preset, by anyone, is back there). A handler
    /// must be quick and must not throw.
    /// </summary>
    public event Action<string, string>? PresetReached;

    private PtzActionResult Reached(string cameraId, string key, PtzActionResult result)
    {
        if (result.Ok)
        {
            try
            {
                PresetReached?.Invoke(cameraId, key);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // A listener never undoes a move the camera took.
                ControlLog.PtzHomeReportFailed(_logger, cameraId, error.GetType().Name);
            }
        }

        return result;
    }

    // ---- home

    public async Task<PtzActionResult> GoHomeAsync(string cameraId, PtzHolder holder, int priority, CancellationToken cancellationToken)
    {
        CameraRecord camera = Camera(cameraId);
        PtzCapabilities caps = Effective(camera, store.Capabilities(cameraId) ?? PtzCapabilities.Untested);
        if (caps.NoWayHome)
        {
            // Refused before the camera is taken: nothing is sent to it.
            throw NoWayHomeProblem();
        }

        await LeaseAsync(cameraId, holder, priority, cancellationToken).ConfigureAwait(false);
        using PtzScriptHandle script = await ScriptAsync(cameraId, cancellationToken, yieldsToMoves: true).ConfigureAwait(false);
        cancellationToken = script.Token;
        IPtz ptz = await OpenAsync(camera, PtzOperation.GoHome, cancellationToken).ConfigureAwait(false);
        return await GoHomeCoreAsync(cameraId, ptz, script, caps, cancellationToken).ConfigureAwait(false);
    }

    private async Task<PtzActionResult> GoHomeCoreAsync(string cameraId, IPtz ptz, PtzScriptHandle script, PtzCapabilities caps, CancellationToken cancellationToken)
    {
        if (caps.HomeWorks)
        {
            await CallAsync(cameraId, PtzOperation.GoHome, ptz.GotoHomeAsync, cancellationToken).ConfigureAwait(false);
            script.Moved();
            PtzStatus? status = await SettleAsync(cameraId, ptz, cancellationToken, caps.HomePosition).ConfigureAwait(false);
            if (status?.Position is { } now && caps.HomePosition is { } home)
            {
                bool there = PtzGeometry.Within(Point(now), home, Tolerance(caps.Node).PanTilt, Tolerance(caps.Node).Zoom);
                Report(cameraId, PtzCommandKind.HomeReached, PtzOperation.GoHome, there);
                return new PtzActionResult(true, there, there ? "The camera went home and is at its home position." : "The camera took the command but is not at its home position.", Position: Point(now));
            }

            // Where the camera's own home is was never read: the go-home it took is the fact. A camera whose read failed is left for the poll to settle.
            Report(cameraId, PtzCommandKind.HomeReached, PtzOperation.GoHome, caps.HomePosition is null);
            return new PtzActionResult(true, false, "The camera took the command. It does not report where it points, so arrival can't be confirmed.");
        }

        if (store.Find(cameraId, PtzKeys.Home) is { Position: { } stored } && caps.CanKeepPositions)
        {
            PtzActionResult went = await ArriveAtPositionAsync(cameraId, ptz, script, stored, cancellationToken).ConfigureAwait(false);
            Report(cameraId, PtzCommandKind.HomeReached, PtzOperation.GoHome, went.Verified);
            return went with { Note = "This camera's own home does not work, so Bullseye went to the home position it keeps. " + went.Note };
        }

        throw PtzProblemException.Unsupported(
            "This camera has no home position that works",
            caps.CanKeepPositions ? "Set a home position first; Bullseye will keep it." : caps.Tested ? "Its own home did not pass the test, and Bullseye can keep one only for a camera that reports where it points." : "Run the PTZ test first, which finds out whether its home works.");
    }

    /// <summary>
    /// Sets home where the camera points. Replacing a home that something depends on (the move home after idle time; later patrols and
    /// rules) needs <paramref name="force"/>, as overwriting a preset does; the first home, which nothing depends on yet, does not.
    /// </summary>
    public async Task<PtzActionResult> SetHomeAsync(string cameraId, PtzHolder holder, bool force, CancellationToken cancellationToken)
    {
        CameraRecord camera = Camera(cameraId);
        PtzCapabilities caps = Effective(camera, store.Capabilities(cameraId) ?? PtzCapabilities.Untested);
        if (caps.NoWayHome)
        {
            throw NoWayHomeProblem();
        }

        if (!caps.HomeWorks && !caps.CanKeepPositions)
        {
            throw PtzProblemException.Unsupported(
                "This camera doesn't allow setting its home position",
                caps.Tested ? "Its own home did not pass the test, and Bullseye can keep one only for a camera that reports where it points." : "Run the PTZ test first, which finds out whether home works on this camera.");
        }

        if (caps.HomeWorks && caps.Node?.HomeFixed == true)
        {
            throw PtzProblemException.Unsupported(
                "This camera's home position is fixed",
                "The camera says its home cannot be changed. Go home works; setting it does not.");
        }

        if (caps.HomeWorks || store.Find(cameraId, PtzKeys.Home) is not null)
        {
            PtzPresetUse[] uses = [.. presetUsers.SelectMany(source => source.UsesOf(cameraId, PtzKeys.Home)).Where(use => use.Kind != "home")];
            if (uses.Length > 0 && !force)
            {
                throw new PtzProblemException(
                    StatusCodes.Status409Conflict,
                    Problems.PtzPresetInUse,
                    "Something uses this camera's home position",
                    "Set it anyway only if you mean to; the things listed will then go to the new place.",
                    new Dictionary<string, object?> { ["uses"] = uses.Select(use => new { kind = use.Kind, description = use.Description }).ToList() });
            }
        }

        await LeaseAsync(cameraId, holder, PtzLeases.ManualPriority, cancellationToken).ConfigureAwait(false);
        using PtzScriptHandle script = await ScriptAsync(cameraId, cancellationToken).ConfigureAwait(false);
        cancellationToken = script.Token;
        reads.Invalidate(cameraId);
        IPtz ptz = await OpenAsync(camera, PtzOperation.SetHome, cancellationToken).ConfigureAwait(false);
        PtzStatus? settled = await SettleAsync(cameraId, ptz, cancellationToken).ConfigureAwait(false);
        PtzPoint? here = settled?.Position is { } position ? Point(position) : null;
        if (caps.HomeWorks)
        {
            await CallAsync(cameraId, PtzOperation.SetHome, ptz.SetHomeAsync, cancellationToken).ConfigureAwait(false);
            if (here is { } remembered)
            {
                store.SaveCapabilities(cameraId, caps with { HomePosition = remembered });
            }

            // The camera's home is now where it points.
            Report(cameraId, PtzCommandKind.HomeReached, PtzOperation.SetHome, true);
            return new PtzActionResult(true, false, "The camera took the new home position. Bullseye can't check it without moving the camera; use Go home to try it.", Position: here);
        }

        if (here is not { } point)
        {
            return new PtzActionResult(false, false, "The camera did not hold still long enough to read where it points, so no home position was kept.");
        }

        var home = new StoredPreset(PtzKeys.Home, PtzPresetKind.Position, "Home", point, null, null, false, time.GetUtcNow());
        store.Save(cameraId, [home]);
        bool kept = store.Find(cameraId, PtzKeys.Home)?.Position == point;
        if (kept)
        {
            Report(cameraId, PtzCommandKind.HomeReached, PtzOperation.SetHome, true);
        }

        return new PtzActionResult(kept, kept, kept ? "Bullseye keeps this position as the camera's home. Nothing was written to the camera." : "The home position could not be read back from Bullseye's store.", View(home), point);
    }

    /// <summary>
    /// The move home after idle time. Gives way to anyone who has the camera; null when there is nowhere to go. A camera Bullseye can only count home
    /// (<see cref="OnlyCountedHome"/>) is sent nothing and counted home (<see cref="CountedHomeAfterIdle"/>): one with no way home goes home by itself
    /// after the same idle time, as set up in its own app; one switched off whose way home failed is not moved again with its controls off.
    /// </summary>
    public async Task<PtzActionResult?> ReturnHomeAsync(string cameraId, CancellationToken cancellationToken)
    {
        if (OnlyCountedHome(cameraId))
        {
            CountedHomeAfterIdle(cameraId);
            return null;
        }

        PtzHolder holder = PtzHolder.System("return-home");

        try
        {
            // A script of the camera's loop: whoever takes the camera meanwhile has a stop posted to it, which cancels this.
            PtzActionResult result = await GoHomeAsync(cameraId, holder, PtzLeases.SystemPriority, cancellationToken).ConfigureAwait(false);
            ControlLog.PtzReturnedHome(_logger, cameraId, result.Ok, result.Verified);
            return result;
        }
        catch (PtzProblemException failure) when (failure.Type != Problems.PtzBusy)
        {
            ControlLog.PtzReturnHomeFailed(_logger, cameraId, failure.Type);
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            ControlLog.PtzReturnHomeFailed(_logger, cameraId, "someone took the camera");
            return null;
        }
        finally
        {
            leases.Release(cameraId, holder);
        }
    }

    // ---- going to a place, and looking

    private async Task<PtzActionResult> ArriveAtSlotAsync(string cameraId, IPtz ptz, PtzScriptHandle script, string token, PtzPoint? expected, CancellationToken cancellationToken)
    {
        await CallAsync(cameraId, PtzOperation.GoToPreset, call => ptz.GotoPresetAsync(token, call), cancellationToken).ConfigureAwait(false);
        script.Moved();
        return await LookAsync(cameraId, ptz, expected, "The camera went to the preset", cancellationToken).ConfigureAwait(false);
    }

    private async Task<PtzActionResult> ArriveAtPositionAsync(string cameraId, IPtz ptz, PtzScriptHandle script, PtzPoint target, CancellationToken cancellationToken)
    {
        await CallAsync(cameraId, PtzOperation.GoToPreset, call => ptz.AbsoluteMoveAsync(new PtzPosition(target.Pan, target.Tilt, target.Zoom), call), cancellationToken).ConfigureAwait(false);
        script.Moved();
        return await LookAsync(cameraId, ptz, target, "The camera went to the stored position", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Waits for the camera to stop, reads where it is, and says whether that is where it was sent.</summary>
    private async Task<PtzActionResult> LookAsync(string cameraId, IPtz ptz, PtzPoint? expected, string went, CancellationToken cancellationToken)
    {
        PtzStatus? status = await SettleAsync(cameraId, ptz, cancellationToken, expected).ConfigureAwait(false);
        if (status?.Position is not { } position)
        {
            return new PtzActionResult(true, false, "The camera took the command. It does not report where it points, so arrival can't be confirmed.");
        }

        PtzPoint now = Point(position);
        if (expected is not { } target)
        {
            return new PtzActionResult(true, false, "The camera took the command, but it listed no position for this preset, so arrival can't be confirmed.", Position: now);
        }

        (double panTilt, double zoom) = Tolerance(store.Capabilities(cameraId)?.Node);
        bool there = PtzGeometry.Within(now, target, panTilt, zoom);
        if (!there)
        {
            ControlLog.PtzNotArrived(_logger, cameraId, target.Pan, target.Tilt, target.Zoom, now.Pan, now.Tilt, now.Zoom, status.Moving);
        }

        return new PtzActionResult(true, there, there ? $"{went} and is there." : $"The camera took the command but is not at the place it was sent to{(status.Moving ? " (it is still moving)" : string.Empty)}.", Position: now);
    }

    /// <summary>
    /// Waits for the camera to be still and reads it. With <paramref name="target"/> (just after a move sent there) an IDLE is not taken at its word until the
    /// camera is there or has been seen to move and stop: many cameras answer the command and say IDLE, where they were, for a moment before they set off.
    /// </summary>
    private async Task<PtzStatus?> SettleAsync(string cameraId, IPtz ptz, CancellationToken cancellationToken, PtzPoint? target = null, (double PanTilt, double Zoom)? tolerance = null)
    {
        PtzStatus? previous = null;
        PtzPoint? first = null;
        bool setOff = false;
        (double panTilt, double zoom) = tolerance ?? Tolerance(store.Capabilities(cameraId)?.Node);
        for (int attempt = 0; attempt < options.VerifyAttempts; attempt++)
        {
            PtzStatus? status = await TryStatusAsync(cameraId, ptz, cancellationToken).ConfigureAwait(false);
            if (status is null)
            {
                return null;
            }

            PtzPoint? here = status.Position is { } position ? Point(position) : null;
            first ??= here;
            setOff |= status.Moving || (here is { } now && first is { } start && !PtzGeometry.Within(start, now, StillWithin, StillWithin));
            bool stable = previous?.Position is { } before && here is { } at && PtzGeometry.Within(Point(before), at, StillWithin, StillWithin);
            bool reportsMoving = status.PanTilt != PtzMoveState.Unknown || status.Zoom != PtzMoveState.Unknown;

            // A camera that has not set off by the start wait is taken as one that will not (a hop done before the first read, a command it ignored).
            bool waitedForStart = options.VerifyPoll * attempt >= options.VerifyStartWait;
            bool still = target is { } goal && here is { } point
                ? PtzGeometry.Within(point, goal, panTilt, zoom) || ((setOff || waitedForStart) && stable)
                : reportsMoving || here is null || stable;
            if (!status.Moving && still)
            {
                return status;
            }

            previous = status;
            await options.Pause(options.VerifyPoll, cancellationToken).ConfigureAwait(false);
        }

        return previous;
    }

    /// <summary>Two reads of the position this close are the same place: the camera holds still.</summary>
    private const double StillWithin = 0.003;

    private async Task<PtzStatus?> TryStatusAsync(string cameraId, IPtz ptz, CancellationToken cancellationToken)
    {
        try
        {
            return await CallAsync(cameraId, PtzOperation.ReadStatus, ptz.GetStatusAsync, cancellationToken).ConfigureAwait(false);
        }
        catch (PtzProblemException failure) when (failure.Type is not (Problems.CameraLoginRefused or Problems.CameraUnreachable))
        {
            return null;
        }
    }

    // ---- the home state the AI host is told

    /// <summary>
    /// Raised on the sending thread for each moving command, just before it goes to the camera, and for each go-home (or home set) the camera took. A handler
    /// must be quick and must not throw: a joystick move waits for it.
    /// </summary>
    public event Action<PtzCommandFact>? CommandSent;

    private void Report(string cameraId, PtzCommandKind kind, PtzOperation operation, bool homeMatches = false, TimeSpan? holds = null)
    {
        if (kind == PtzCommandKind.HomeReached)
        {
            _movedSinceHome.TryRemove(cameraId, out _);
        }
        else if (kind == PtzCommandKind.Move)
        {
            _movedSinceHome[cameraId] = true;
        }

        try
        {
            CommandSent?.Invoke(new PtzCommandFact(cameraId, kind, operation, leases.Current(cameraId)?.Holder, time.GetUtcNow(), homeMatches, holds));
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // What the AI host is told never stops a camera command; a later fact or poll sets it right. Once a minute at most for each camera: a joystick
            // refreshes every 2 s, and one camera's failures must not hide another's.
            if (_reportWarnings.Due(cameraId))
            {
                ControlLog.PtzHomeReportFailed(_logger, cameraId, error.GetType().Name);
            }
        }
    }

    private static readonly TimeSpan ReportWarnEvery = TimeSpan.FromMinutes(1);
    private readonly PerCameraWarnings _reportWarnings = new(time, ReportWarnEvery);

    /// <summary>
    /// The home a read is compared with: the camera's own, where it works and its position was read when it was set, or else the one Bullseye
    /// keeps. Null when there is none to compare with.
    /// </summary>
    public PtzPoint? HomePosition(string cameraId)
    {
        if (cameras.Find(cameraId) is not { } camera || store.Capabilities(cameraId) is not { } stored)
        {
            return null;
        }

        PtzCapabilities caps = Effective(camera, stored);
        return caps.HomeWorks ? caps.HomePosition : caps.CanKeepPositions ? store.Find(cameraId, PtzKeys.Home)?.Position : null;
    }

    /// <summary>Reads where the camera points and says whether that is its home. A read, so no lease. Null when it can't tell: no home, no position, or no answer.</summary>
    public async Task<bool?> ReadAtHomeAsync(string cameraId, CancellationToken cancellationToken)
    {
        if (cameras.Find(cameraId) is not { } camera || HomePosition(cameraId) is not { } home)
        {
            return null;
        }

        try
        {
            IPtz? ptz = await OpenOrNullAsync(camera, PtzOperation.ReadStatus, cancellationToken).ConfigureAwait(false);
            if (ptz is null || await TryStatusAsync(cameraId, ptz, cancellationToken).ConfigureAwait(false) is not { Position: { } position })
            {
                return null;
            }

            (double panTilt, double zoom) = Tolerance(store.Capabilities(cameraId)?.Node);
            return PtzGeometry.Within(Point(position), home, panTilt, zoom);
        }
        catch (PtzProblemException)
        {
            return null;
        }
    }

    /// <summary>
    /// Where the camera points now and its absolute ranges (autotrack tells the end of a range from them). A read, so no lease. Null when the camera
    /// does not say where it points, has no absolute ranges, or did not answer.
    /// </summary>
    public async Task<PtzPlace?> ReadPlaceAsync(string cameraId, CancellationToken cancellationToken)
    {
        if (cameras.Find(cameraId) is not { } camera || store.Capabilities(cameraId) is { Tested: true, CanReportPosition: false })
        {
            return null;
        }

        try
        {
            IPtz? ptz = await OpenOrNullAsync(camera, PtzOperation.ReadStatus, cancellationToken).ConfigureAwait(false);
            if (ptz?.Node is not { AbsolutePan: { } pan, AbsoluteTilt: { } tilt }
                || await TryStatusAsync(cameraId, ptz, cancellationToken).ConfigureAwait(false) is not { Position: { } position })
            {
                return null;
            }

            return new PtzPlace(Point(position), new PtzSpan(pan.Min, pan.Max), new PtzSpan(tilt.Min, tilt.Max)) { ZoomLevel = AbsoluteZoomLevel(ptz.Node, position) };
        }
        catch (PtzProblemException)
        {
            return null;
        }
    }

    /// <summary>
    /// Takes or renews the lease of <paramref name="holder"/> at <paramref name="priority"/> without sending the camera anything: autotrack holds the camera so
    /// from the start of a follow and between its commands, as its lease is short. The box's own move home it takes over is stopped, as for any command.
    /// </summary>
    /// <exception cref="PtzProblemException">409 <c>ptz-busy</c> while a person or a rule holds the camera.</exception>
    public async Task HoldAsync(string cameraId, PtzHolder holder, int priority, CancellationToken cancellationToken)
    {
        _ = Camera(cameraId);
        await LeaseAsync(cameraId, holder, priority, cancellationToken).ConfigureAwait(false);
    }

    // ---- plumbing

    private CameraRecord Camera(string cameraId) => cameras.Find(cameraId) ?? throw PtzProblemException.Missing("The device");

    private PtzTarget? TargetOf(CameraRecord camera)
    {
        if (camera.DeviceService is not { } deviceService)
        {
            return null;
        }

        try
        {
            CameraSecret secret = cameras.Secret(camera.Id);
            return new PtzTarget(deviceService, secret.UserName, secret.Password, camera.MainProfile);
        }
        catch (Exception error) when (error is SecretBoxException or KeyNotFoundException)
        {
            throw new PtzProblemException(StatusCodes.Status422UnprocessableEntity, Problems.CameraLoginRefused, "The camera's login cannot be opened", "Give the camera's login again in its settings.");
        }
    }

    private async Task<IPtz?> OpenOrNullAsync(CameraRecord camera, PtzOperation operation, CancellationToken cancellationToken)
    {
        PtzTarget? target = TargetOf(camera);
        if (target is null)
        {
            return null;
        }

        try
        {
            // The one door every command goes through to the camera: each move is reported from here, whoever sent it.
            IPtz? session = await sessions.GetAsync(camera.Id, target, cancellationToken).ConfigureAwait(false);
            string cameraId = camera.Id;
            // Every move through it is refused for a camera with a privacy mask, whoever sends it (a rule, a follow, the return home).
            return session is null ? null : new ReportingPtz(
                session,
                (kind, holds) => Report(cameraId, kind, operation, holds: holds),
                () => RefuseTurningMasked(cameraId, PtzOperation.Move));
        }
        catch (Exception error) when (error is OnvifException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            sessions.Invalidate(camera.Id);
            throw Map(error, operation);
        }
        catch (OnvifException error)
        {
            sessions.Invalidate(camera.Id);
            throw Map(error, operation);
        }
    }

    private async Task<IPtz> OpenAsync(CameraRecord camera, PtzOperation operation, CancellationToken cancellationToken)
    {
        RefuseTurningMasked(camera.Id, operation);
        return await OpenOrNullAsync(camera, operation, cancellationToken).ConfigureAwait(false)
        ?? throw PtzProblemException.Unsupported(
            camera.DeviceService is null ? "This camera has no PTZ Bullseye can use" : "This camera has no PTZ",
            camera.DeviceService is null ? "It was added by its stream addresses, so there is no ONVIF to move it with." : "It offers no PTZ service, or none of its profiles has a PTZ configuration.");
    }

    /// <summary>The cameras switched off away from home that are not fixed yet (<see cref="PtzParking"/>); null where nobody keeps them.</summary>
    public PtzParking? Parking => parking;

    /// <summary>The camera's PTZ controls are switched off but it is not fixed yet: it is going home, or its position is unknown.</summary>
    public bool SwitchingOff(string cameraId) => parking?.Holds(cameraId) == true;

    /// <summary>The camera's PTZ controls are switched off (<c>ptz.enabled</c>): it counts as fixed.</summary>
    public bool SwitchedOff(string cameraId) => settings?.Resolve(cameraId).Settings.PtzEnabled == false;

    /// <summary>
    /// A camera whose PTZ controls are switched off is not moved, whoever asks: a second Live tab, a rule, a follow, the calibration or the self-test. Only the
    /// box's own way home (a system holder) gets through, which takes the camera home when the switch goes off.
    /// </summary>
    private void RefuseSwitchedOff(string cameraId)
    {
        if (SwitchedOff(cameraId))
        {
            throw PtzProblemException.Unsupported(
                "PTZ is off for this camera",
                "Its PTZ controls are switched off in its settings, so Bullseye does not move it. Switch PTZ controls on to move it.");
        }
    }

    /// <summary>The camera has a privacy mask, so it does not turn.</summary>
    private bool Masked(string cameraId) => privacyMasks is not null && privacyMasks.Revision(cameraId).Length > 0;

    /// <summary>The operations that change what the camera shows, going home among them (home need not be where the mask was drawn): refused while it has a privacy mask.</summary>
    private static readonly HashSet<PtzOperation> Turning = [PtzOperation.Move, PtzOperation.Center, PtzOperation.Zoom, PtzOperation.GoToPreset, PtzOperation.SelfTest, PtzOperation.GoHome];

    /// <summary>
    /// A camera with a privacy mask does not turn: the mask is drawn on one picture of it, and once it turned it would
    /// cover the wrong place. A camera found to turn only after its mask was drawn is held still by this, every move refused with why,
    /// until the mask is removed; going home too, so no rule, follow or return to home moves it either.
    /// </summary>
    private void RefuseTurningMasked(string cameraId, PtzOperation operation)
    {
        if (Turning.Contains(operation) && Masked(cameraId))
        {
            throw PtzProblemException.Unsupported(
                "This camera has a privacy mask",
                "A camera with a privacy mask does not turn: the mask would cover the wrong place. Remove the mask on its Zones tab to use PTZ.");
        }
    }

    private async Task CallAsync(string cameraId, PtzOperation operation, Func<CancellationToken, Task> call, CancellationToken cancellationToken) =>
        await CallAsync<bool>(cameraId, operation, async token =>
        {
            await call(token).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);

    private async Task<T> CallAsync<T>(string cameraId, PtzOperation operation, Func<CancellationToken, Task<T>> call, CancellationToken cancellationToken)
    {
        using var limit = new CancellationTokenSource(options.CallLimit, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellationToken);
        try
        {
            T answer = await call(linked.Token).ConfigureAwait(false);
            sessions.Answered(cameraId);
            return answer;
        }
        catch (OnvifException error)
        {
            if (error.IsLoginRefused || error.Failure == OnvifFailure.Unreachable)
            {
                sessions.Invalidate(cameraId);
            }
            else
            {
                // A session opened from a kept plan that the camera turns down at once no longer holds.
                sessions.Failed(cameraId);
            }

            if (operation == PtzOperation.SelfTest)
            {
                // What the camera answered, in safe words only, so that a test that disagrees with the buttons can be explained from the log.
                string refusal = error.Check
                    ?? $"{error.Failure}, HTTP {error.HttpStatus?.ToString(CultureInfo.InvariantCulture) ?? "-"}, fault {OnvifMessages.KnownFaultName(error.FaultCode) ?? "unnamed"}";
                ControlLog.PtzSelfTestRefused(_logger, cameraId, refusal);
            }

            throw Map(error, operation);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            sessions.Invalidate(cameraId);
            throw Map(new TimeoutException(), operation);
        }
        catch (ObjectDisposedException)
        {
            // The session was dropped under this call (another call found the camera gone): the camera is as unreachable as it was for that one.
            throw Map(new TimeoutException(), operation);
        }
    }

    // ---- the actor of each camera

    private PtzCameraActor ActorOf(string cameraId)
    {
        while (true)
        {
            if (Volatile.Read(ref _closed) != 0)
            {
                throw PtzProblemException.Closed();
            }

            if (!_actors.TryGetValue(cameraId, out PtzCameraActor? actor))
            {
                // No actor for a camera that is not there (or that is being deleted).
                if (_deleting.ContainsKey(cameraId) || cameras.Find(cameraId) is null)
                {
                    throw PtzProblemException.Missing("The device");
                }

                actor = _actors.GetOrAdd(cameraId, id => NewActor(id, null));
            }
            else if (actor.IsDead)
            {
                // Its loop has ended: the next one is a new actor that waits for that loop to be gone, and inherits "may be moving".
                PtzCameraActor dead = actor;
                _ = _actors.TryUpdate(cameraId, NewActor(cameraId, dead), dead);
                continue;
            }

            if (Volatile.Read(ref _closed) != 0)
            {
                // Shutdown began while this was made: the actor is not left to run.
                _actors.TryRemove(new KeyValuePair<string, PtzCameraActor>(cameraId, actor));
                _ = actor.DisposeAsync().AsTask();
                throw PtzProblemException.Closed();
            }

            return actor;
        }
    }

    private PtzCameraActor NewActor(string cameraId, PtzCameraActor? predecessor) =>
        new(cameraId, options, time, SendMotionAsync, SendStopToCameraAsync, (camera, kind) => ControlLog.PtzStopFailed(_logger, camera, kind), predecessor, (camera, tries) => ControlLog.PtzStopRecovered(_logger, camera, tries), stopAlerts, PrepareAsync, Sent, (camera, tries) => ControlLog.PtzStopSuperseded(_logger, camera, tries));

    /// <summary>One send to the camera has been answered: the round trip is kept for the stats and logged, with the device id and the milliseconds and nothing else.</summary>
    private void Sent(string cameraId, string kind, TimeSpan took)
    {
        roundTrips?.Record(cameraId, kind, took, time.GetUtcNow());
        ControlLog.PtzSent(_logger, cameraId, kind, (long)took.TotalMilliseconds);
    }

    /// <summary>The axis corrections the person set for the camera (<c>ptz.swap_axes</c>, <c>ptz.invert_pan</c>, <c>ptz.invert_tilt</c>), applied once here and nowhere else.</summary>
    private PtzAxes AxesOf(string cameraId)
    {
        if (settings is null)
        {
            return PtzAxes.None;
        }

        EffectiveSettings resolved = settings.Resolve(cameraId).Settings;
        return new PtzAxes(resolved.PtzSwapAxes, resolved.PtzInvertPan, resolved.PtzInvertTilt);
    }

    /// <summary>Posts to the camera's actor, and to a new one if the loop of that one had ended (nothing posted to a dead actor is taken for done).</summary>
    private void PostToActor(string cameraId, Action<PtzCameraActor> post)
    {
        for (int attempt = 0; ; attempt++)
        {
            PtzCameraActor actor = ActorOf(cameraId);
            try
            {
                post(actor);
                return;
            }
            catch (PtzActorDeadException) when (attempt < 2)
            {
                _actors.TryRemove(new KeyValuePair<string, PtzCameraActor>(cameraId, actor));
            }
        }
    }

    private async Task<T> WithActorAsync<T>(string cameraId, Func<PtzCameraActor, Task<T>> work)
    {
        for (int attempt = 0; ; attempt++)
        {
            PtzCameraActor actor = ActorOf(cameraId);
            try
            {
                return await work(actor).ConfigureAwait(false);
            }
            catch (PtzActorDeadException) when (attempt < 2)
            {
                _actors.TryRemove(new KeyValuePair<string, PtzCameraActor>(cameraId, actor));
            }
        }
    }

    private async Task WithActorVoidAsync(string cameraId, Func<PtzCameraActor, Task> work)
    {
        for (int attempt = 0; ; attempt++)
        {
            PtzCameraActor actor = ActorOf(cameraId);
            try
            {
                await work(actor).ConfigureAwait(false);
                return;
            }
            catch (PtzActorDeadException) when (attempt < 2)
            {
                _actors.TryRemove(new KeyValuePair<string, PtzCameraActor>(cameraId, actor));
            }
        }
    }

    /// <summary>What the actor sends for a move: through the camera's session, scaled to what its node takes.</summary>
    /// <summary>
    /// What the actor sends for a move: through the camera's session, scaled to what its node takes. A send that is given up on (too slow, or a stop took its
    /// place) keeps the session: the HTTP client drops that one connection itself, and reopening the session is five requests at the camera's pace, which was
    /// where the five to ten second waits came from. A refused login and an unreachable camera still drop it (<see cref="CallAsync{T}"/>).
    /// </summary>
    private async Task SendMotionAsync(string cameraId, PtzVelocity velocity, TimeSpan timeout, CancellationToken cancellationToken)
    {
        IPtz ptz = await OpenAsync(Camera(cameraId), PtzOperation.Move, cancellationToken).ConfigureAwait(false);
        PtzNode node = ptz.Node;
        double pan = Scale(velocity.Pan, node.ContinuousPan);
        double tilt = Scale(velocity.Tilt, node.ContinuousTilt ?? node.ContinuousPan);
        double zoom = Scale(velocity.Zoom, node.ContinuousZoom);
        // A held move goes with the held timeout (the actor's); anything shorter is a pulse (a nudge), which ends by itself.
        bool held = timeout >= options.HeldCameraTimeout;
        (PtzVelocity, bool) move = (velocity, held);
        bool again = _lastMoveLogged.TryGetValue(cameraId, out (PtzVelocity, bool) last) && last == move;
        _lastMoveLogged[cameraId] = move;
        long cameraTimeoutMs = (long)PtzMessages.CameraTimeout(timeout).TotalMilliseconds;
        ControlLog.PtzVelocitySent(_logger, again ? LogLevel.Debug : LogLevel.Information, held ? "held" : "pulse", cameraId, pan, tilt, zoom, node.ContinuousPanTiltSpace ?? "-", (long)timeout.TotalMilliseconds, cameraTimeoutMs);
        await CallAsync(cameraId, PtzOperation.Move, call => ptz.ContinuousMoveAsync(pan, tilt, zoom, timeout, call), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Has the camera's session ready for the actor's next send, so that opening it (which has its own limit) is no part of a send's time.</summary>
    private async Task PrepareAsync(string cameraId, CancellationToken cancellationToken) =>
        _ = await OpenAsync(Camera(cameraId), PtzOperation.Move, cancellationToken).ConfigureAwait(false);

    /// <summary>A stop, through the camera's session; as with a move, a stop given up on keeps the session.</summary>
    private async Task SendStopToCameraAsync(string cameraId, CancellationToken cancellationToken)
    {
        // The next move after a stop is a new one, logged at Information.
        _lastMoveLogged.TryRemove(cameraId, out _);
        _lastOneAxisLogged.TryRemove(cameraId, out _);
        IPtz ptz = await OpenAsync(Camera(cameraId), PtzOperation.Stop, cancellationToken).ConfigureAwait(false);
        await CallAsync(cameraId, PtzOperation.Stop, call => ptz.StopAsync(true, true, call), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>What the actor did, in the words of the API: a send that was given up on is a camera that does not answer.</summary>
    private static async Task<T> ThroughActorAsync<T>(Task<T> work, PtzOperation operation)
    {
        try
        {
            return await work.ConfigureAwait(false);
        }
        catch (Exception error) when (error is TimeoutException or OperationCanceledException && error is not (TaskCanceledException { CancellationToken.IsCancellationRequested: true }))
        {
            throw Map(new TimeoutException(), operation);
        }
    }

    private static async Task ThroughActorAsync(Task work, PtzOperation operation)
    {
        try
        {
            await work.ConfigureAwait(false);
        }
        catch (Exception error) when (error is TimeoutException or OperationCanceledException)
        {
            throw Map(new TimeoutException(), operation);
        }
    }

    /// <summary>The lease of <paramref name="epoch"/> ran out (see <see cref="PtzLeases.TakeExpired"/>): the camera's actor stops it unless a newer lease made the move it is doing.</summary>
    public void StopExpired(string cameraId, long epoch) => PostToActor(cameraId, actor => actor.PostLeaseExpired(epoch));

    /// <summary>
    /// The person's session ended (they signed out): a stop is posted to each camera they hold and the leases are let go. Returns at once. Each camera has an
    /// actor of its own, so a camera that does not answer holds back no other.
    /// </summary>
    public void SessionEnded(string userId)
    {
        // Every tab of the person; not their PTZ test, which finishes and puts the camera back by itself, as it did before tabs were told apart.
        foreach ((string cameraId, PtzHolder holder) in leases.HeldByOwner(PtzHolderKind.Session, userId).Where(held => held.Holder.Client != PtzHolder.TestClient))
        {
            try
            {
                PostToActor(cameraId, actor => actor.PostStop());
            }
            finally
            {
                leases.Release(cameraId, holder);
            }
        }
    }

    /// <summary>A camera is about to be deleted: its actor stops it if it may be moving, and ends.</summary>
    public async Task CameraDeletingAsync(string cameraId)
    {
        _deleting[cameraId] = 0;
        _movedSinceHome.TryRemove(cameraId, out _);
        _calibrations.TryRemove(cameraId, out _);
        if (_calibrationTimers.TryRemove(cameraId, out ITimer? calibrationTimer))
        {
            calibrationTimer.Dispose();
        }
        if (_actors.TryRemove(cameraId, out PtzCameraActor? actor))
        {
            await actor.DisposeAsync().ConfigureAwait(false);
        }

        sessions.Invalidate(cameraId);
    }

    /// <summary>Lets go of the actors of cameras that are gone. Returns how many.</summary>
    public int ForgetDeletedCameras()
    {
        int forgotten = 0;
        foreach (string gone in _deleting.Keys)
        {
            if (cameras.Find(gone) is null)
            {
                _deleting.TryRemove(gone, out _);
            }
        }

        foreach (string cameraId in _actors.Keys.ToList())
        {
            if (cameras.Find(cameraId) is null && _actors.TryRemove(cameraId, out PtzCameraActor? actor))
            {
                _ = actor.DisposeAsync().AsTask();
                forgotten++;
            }
        }

        return forgotten;
    }

    /// <summary>The camera's actor, for tests.</summary>
    internal PtzCameraActor ActorForTests(string cameraId) => ActorOf(cameraId);

    /// <summary>How many cameras have an actor, for tests.</summary>
    public int WatchedCameras => _actors.Count;

    /// <summary>
    /// Ends every camera's actor at once, each with its last stop, for no longer than <see cref="PtzOptions.DisposeBound"/> in all (wall-clock): the host
    /// awaits this when it stops.
    /// </summary>
    public async Task ShutdownAsync()
    {
        Volatile.Write(ref _closed, 1);
        foreach (ITimer calibrationTimer in _calibrationTimers.Values)
        {
            calibrationTimer.Dispose();
        }

        _calibrationTimers.Clear();
        PtzCameraActor[] all = [.. _actors.Values];
        _actors.Clear();
        if (all.Length == 0)
        {
            return;
        }

        try
        {
            await Task.WhenAll(all.Select(actor => actor.DisposeAsync().AsTask())).WaitAsync(options.DisposeBound).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            ControlLog.PtzStopFailed(_logger, "-", "shutdown-timeout");
        }
    }

    public ValueTask DisposeAsync() => new(ShutdownAsync());

    public void Dispose() => ShutdownAsync().GetAwaiter().GetResult();


    /// <summary>A failure of the camera in this box's own words. What the camera wrote is never in it.</summary>
    internal static PtzProblemException Map(Exception error, PtzOperation operation)
    {
        if (operation == PtzOperation.SavePreset && error is OnvifException full && NamesFault(full, "TooManyPresets"))
        {
            return NoFreeSlot();
        }

        PtzFaultKind kind = error switch
        {
            OnvifException { IsLoginRefused: true } => PtzFaultKind.LoginRefused,
            OnvifException { Failure: OnvifFailure.Unreachable } => PtzFaultKind.Unreachable,
            OnvifException { Failure: OnvifFailure.UnreadableReply or OnvifFailure.Other } => PtzFaultKind.Unreadable,
            OnvifException exception when SaysUnsupported(exception) => PtzFaultKind.Unsupported,
            OnvifException => PtzFaultKind.Refused,
            _ => PtzFaultKind.Unreachable,
        };
        return PtzProblemException.Of(PtzFaults.For(operation, kind));
    }

    private static bool SaysUnsupported(OnvifException error)
    {
        if (error.HttpStatus is 404 or 405 or 501)
        {
            return true;
        }

        string code = error.FaultCode ?? string.Empty;
        int colon = code.LastIndexOf(':');
        string name = colon >= 0 ? code[(colon + 1)..] : code;
        return name.Equals("ActionNotSupported", StringComparison.OrdinalIgnoreCase) || name.Equals("UnknownAction", StringComparison.OrdinalIgnoreCase);
    }

    private static bool NamesFault(OnvifException error, string name)
    {
        string code = error.FaultCode ?? string.Empty;
        int colon = code.LastIndexOf(':');
        return (colon >= 0 ? code[(colon + 1)..] : code).Equals(name, StringComparison.OrdinalIgnoreCase);
    }

    private static PtzProblemException NoFreeSlot() => new(StatusCodes.Status422UnprocessableEntity, Problems.PtzCannotSavePresets, "The camera has no free preset slot", "All its preset slots are in use. Remove one and try again.");

    /// <summary>
    /// Takes or renews the lease. A person who takes the camera from the box's own move home cancels that move and has the camera stopped
    /// before their command goes on, so that the stop cannot catch their move.
    /// </summary>
    private async Task<PtzLease> LeaseAsync(string cameraId, PtzHolder holder, int priority, CancellationToken cancellationToken, TimeSpan? timeToLive = null, bool turning = true)
    {
        // The door for every command that may move the camera: one whose PTZ controls are switched off is moved only by the box's own way home.
        if (turning && holder.Kind != PtzHolderKind.System)
        {
            RefuseSwitchedOff(cameraId);
        }

        // Autotrack's lease is short and renewed by each of its commands: a follow that went away lets the camera go soon.
        TimeSpan life = timeToLive ?? (holder.Kind == PtzHolderKind.Autotrack ? PtzLeases.AutotrackTimeToLive : PtzLeases.ManualTimeToLive);
        // Autotrack never asks above its own priority, whatever the call passed: a route or an overload that defaults to the manual priority must not let it take
        // the camera from a person (a person always wins).
        int asked = holder.Kind == PtzHolderKind.Autotrack ? Math.Min(priority, PtzLeases.AutotrackPriority) : priority;
        PtzLeaseResult result = leases.TryAcquire(cameraId, holder, asked, life);
        if (result.Granted)
        {
            if (result.Replaced is { Holder.Kind: PtzHolderKind.System or PtzHolderKind.Autotrack } replaced && holder.Kind != replaced.Holder.Kind)
            {
                // The box's own move home and autotrack give way: the stop cancels their move or step, and the new holder's command waits behind the stop in the
                // camera's queue. A person is never kept waiting by autotrack.
                PostToActor(cameraId, actor => actor.PostStop());
            }

            return result.Lease!;
        }

        throw Busy(result.Held!, holder);
    }

    /// <summary>The 409 <c>ptz-busy</c> for <paramref name="holder"/> while <paramref name="held"/> has the camera, saying who has it in words that are true.</summary>
    private PtzProblemException Busy(PtzLease held, PtzHolder holder)
    {
        int seconds = Math.Max(1, (int)Math.Ceiling((held.ExpiresAt - time.GetUtcNow()).TotalSeconds));
        // Who holds it, in words that are true: "another user" only for another person; the person's own PTZ test is said as such.
        bool test = held.Holder is { Kind: PtzHolderKind.Session, Client: PtzHolder.TestClient };
        string by = test ? "test" : held.Holder.Kind switch
        {
            PtzHolderKind.Session => "person",
            PtzHolderKind.Rule => "rule",
            PtzHolderKind.Autotrack => "autotrack",
            _ => "system",
        };
        string title = by switch
        {
            "test" => "The PTZ test is running on this camera",
            "person" when held.Holder.SameOwner(holder) => "You are controlling this camera in another tab",
            "person" => "Someone else is controlling this camera",
            "rule" => "A rule is controlling this camera",
            "autotrack" => "Autotrack is following on this camera",
            _ => "The server is moving this camera",
        };
        return new PtzProblemException(
            StatusCodes.Status409Conflict,
            Problems.PtzBusy,
            title,
            $"Try again in {seconds} second{(seconds == 1 ? string.Empty : "s")}, or when they let go.",
            new Dictionary<string, object?> { ["heldBy"] = by, ["retryAfterSeconds"] = seconds, ["sameUser"] = held.Holder.SameOwner(holder) });
    }

    /// <summary>
    /// One multi-step action at a time on a camera, run in the camera's loop with the camera stopped. A new one waits a few seconds for the one in progress
    /// (the box's own move home gives way to it). The handle's token is cancelled by a stop posted meanwhile.
    /// </summary>
    private async Task<PtzScriptHandle> ScriptAsync(string cameraId, CancellationToken cancellationToken, TimeSpan? limit = null, bool yieldsToMoves = false)
    {
        PtzScriptHandle script = await WithActorAsync(cameraId, actor => actor.BeginScriptAsync(cancellationToken, limit, yieldsToMoves)).ConfigureAwait(false);

        // The call that asked for it hears why it ends, if it ends cancelled (TranslateScriptsAsync).
        if (Scripts.Value is { } trace)
        {
            trace.Last = script;
        }

        return script;
    }

    /// <summary>The scripts of the call in progress, so that a cancelled one is told apart from a client that went away.</summary>
    private static readonly AsyncLocal<ScriptTrace?> Scripts = new();

    private sealed class ScriptTrace
    {
        public PtzScriptHandle? Last { get; set; }
    }

    /// <summary>
    /// Runs one call of the API and says what a cancelled script of it came to: taken over by a stop or a newer action (<see cref="PtzSupersededException"/>), or
    /// past its own limit (a timeout problem). A cancellation that is neither (the client went away) is left as it is.
    /// </summary>
    public static async Task<T> TranslateScriptsAsync<T>(Func<Task<T>> call)
    {
        ArgumentNullException.ThrowIfNull(call);
        var trace = new ScriptTrace();
        Scripts.Value = trace;
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (trace.Last is { } script && script.Token.IsCancellationRequested)
        {
            if (script.TimedOut)
            {
                throw new PtzProblemException(
                    StatusCodes.Status504GatewayTimeout,
                    Problems.CameraUnreachable,
                    "The camera took too long to finish",
                    "It was stopped after the longest a PTZ action may take. Try again.");
            }

            throw new PtzSupersededException();
        }
    }

    private static PtzProblemException NotSaveable(PtzCapabilities caps) => new(
        StatusCodes.Status422UnprocessableEntity,
        Problems.PtzCannotSavePresets,
        "This camera doesn't allow saving presets",
        caps.Tested
            ? caps.Reasons.GetValueOrDefault("canSavePreset") ?? "It did not pass the PTZ test for saving."
            : "Run the PTZ test first. It finds out whether this camera can save presets, and presets are saved only on cameras that passed.");

    private static PtzProblemException SlotTaken(string token) => new(
        StatusCodes.Status409Conflict,
        Problems.PtzSlotTaken,
        $"Slot {token} already holds a preset",
        "Use Rewrite on that preset to save this view over it.");

    private static PtzProblemException NoLongerListed() => PtzProblemException.Unsupported(
        "The camera no longer has this preset",
        "It may have been removed on the camera. Reload the list, then save this view as a new preset.");

    /// <summary>The slot asked for a new preset, trimmed; null when none was. A token this box would not keep is refused.</summary>
    private static string? CleanSlot(string? slot)
    {
        string clean = (slot ?? string.Empty).Trim();
        if (clean.Length == 0)
        {
            return null;
        }

        if (!PtzKeys.IsKeepable(clean))
        {
            throw PtzProblemException.Invalid("slot", $"The slot is the camera's preset token: 1 to {PtzKeys.MaxLength - 5} characters, with no control characters.");
        }

        return clean;
    }

    private static void RequireKey(string key)
    {
        if (!PtzKeys.IsValid(key))
        {
            throw PtzProblemException.Missing("The preset");
        }
    }

    private static string CleanName(string? name)
    {
        string clean = (name ?? string.Empty).Trim();
        if (clean.Length is 0 or > 80 || clean.Any(char.IsControl))
        {
            throw PtzProblemException.Invalid("name", "The name is 1 to 80 characters.");
        }

        return clean;
    }

    private static string NewId() => Guid.NewGuid().ToString("N")[..10];

    private static string NameOf(IReadOnlyList<PtzPreset> presets, string token) => presets.FirstOrDefault(item => item.Token == token)?.Name ?? token;

    private static double Scale(double velocity, PtzRange? range) =>
        range is not { } space || velocity == 0 ? 0 : velocity > 0 ? velocity * space.Max : -velocity * space.Min;

    private static (double PanTilt, double Zoom) Tolerance(PtzNodeFacts? node) =>
        ((node?.AbsolutePanWidth ?? 2) * 0.02, (node?.AbsoluteZoomWidth ?? 1) * 0.02);

    private static PtzPoint Point(PtzPosition position) => new(position.Pan, position.Tilt, position.Zoom);

    private static PtzRelativeSpaces Spaces(PtzNode node) => new()
    {
        FovPan = Span(node.FovPan),
        FovTilt = Span(node.FovTilt),
        FovZoom = Span(node.FovZoom),
        Pan = Span(node.RelativePan),
        Tilt = Span(node.RelativeTilt),
        Zoom = Span(node.RelativeZoom),
    };

    private static PtzSpan? Span(PtzRange? range) => range is { } value ? new PtzSpan(value.Min, value.Max) : null;

    internal static PtzNodeFacts NodeFacts(PtzNode node) => new()
    {
        ContinuousPanTilt = node.ContinuousPan is not null && node.ContinuousTilt is not null,
        ContinuousZoom = node.ContinuousZoom is not null,
        RelativePanTilt = node.CanRelativePanTilt,
        RelativeFov = node.HasFovPanTilt,
        RelativeZoom = node.RelativeZoom is not null || node.FovZoom is not null,
        Absolute = node.CanAbsolute,
        MaxPresets = node.MaxPresets,
        HomeClaimed = node.HomeSupported,
        HomeFixed = node.FixedHomePosition,
        AbsolutePanWidth = node.AbsolutePan?.Width,
        AbsoluteZoomWidth = node.AbsoluteZoom?.Width,
    };

    private static PtzPresetView View(StoredPreset preset) => new(
        preset.Key,
        preset.Name,
        preset.Kind == PtzPresetKind.Camera ? "camera" : "position",
        PtzKeys.TokenOf(preset.Key),
        preset.Missing,
        preset.CameraName is { } cameraName && cameraName != preset.Name ? cameraName : null,
        preset.Position,
        preset.LastSeen,
        preset.Key == PtzKeys.Home);
}
