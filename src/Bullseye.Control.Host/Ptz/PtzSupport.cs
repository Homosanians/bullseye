using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;

namespace Bullseye.Control.Host.Ptz;

/// <summary>Which camera and ONVIF profile PTZ is driven through, and the login to do it with. Not a record: a record prints every member.</summary>
public sealed class PtzTarget(Uri deviceService, string userName, string password, string? profileToken)
{
    public Uri DeviceService { get; } = deviceService ?? throw new ArgumentNullException(nameof(deviceService));

    public string UserName { get; } = userName ?? throw new ArgumentNullException(nameof(userName));

    public string Password { get; } = password ?? throw new ArgumentNullException(nameof(password));

    public string? ProfileToken { get; } = profileToken;

    /// <summary>What an earlier opening of this camera found (PTZ round 2): given, the opening asks the camera only its clock, and the first command shows whether the rest still holds.</summary>
    public PtzPlan? Reuse { get; init; }

    /// <summary>The same target, to be opened from <paramref name="plan"/>.</summary>
    public PtzTarget WithReuse(PtzPlan? plan) => new(DeviceService, UserName, Password, ProfileToken) { Reuse = plan };

    /// <summary>Tells a target from another with the same address but another login, without keeping the login in the clear.</summary>
    public string Fingerprint() =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{DeviceService}\n{UserName}\n{Password}\n{ProfileToken}")));

    public override string ToString() => nameof(PtzTarget);
}

/// <summary>
/// What opening a camera's PTZ found: its PTZ service, the profile and the node (PTZ round 2). Kept per camera so that a
/// session opened again after a pause asks the camera only its clock: on a camera that takes a second or more a request, the opening was several seconds.
/// </summary>
public sealed record PtzPlan(Uri Service, string ProfileToken, PtzNode Node);

/// <summary>An open PTZ session and what keeps it open (the HTTP client). Disposing it closes both.</summary>
public sealed class OpenedPtz(IPtz ptz, IDisposable? owner) : IDisposable
{
    public IPtz Ptz { get; } = ptz;

    /// <summary>What the opening found, to open the camera again asking it only its clock; null when there is nothing to keep (a test's camera).</summary>
    public PtzPlan? Plan { get; init; }

    public void Dispose()
    {
        Ptz.Dispose();
        owner?.Dispose();
    }
}

/// <summary>Opens a camera's PTZ: null when it has none. The product's goes through the connector that judges certificates; a test's is a simulated camera.</summary>
public delegate Task<OpenedPtz?> PtzConnect(PtzTarget target, CancellationToken cancellationToken);

/// <summary>Timings of PTZ. A test sets them short.</summary>
public sealed class PtzOptions
{
    /// <summary>The shortest time between two sends of the same move to one camera: ten a second. A move that differs waits only for <see cref="DirectionGap"/>, and a stop for nothing.</summary>
    public TimeSpan MinInterval { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>The shortest time between a send and a different move after it: a change of direction goes out almost at once (Task 89).</summary>
    public TimeSpan DirectionGap { get; init; } = TimeSpan.FromMilliseconds(20);

    /// <summary>
    /// The timeout a held move (a control a person holds, kept alive by the page's resends) is sent to the camera with. Longer than the camera's round trip, so that the
    /// camera never runs out of its move between two sends of it: with the page's one second, a camera that takes a second and a half to answer stopped between every two
    /// resends, and a hold moved in bursts (a tested camera). The box still stops the camera when the page's resends stop (the move's own timeout and
    /// <see cref="WatchdogGrace"/>); this is how long the camera keeps going only if the box itself is gone.
    /// </summary>
    public TimeSpan HeldCameraTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long after a held move's send began the same move is sent to the camera again. The page's resends in between only keep the box's watchdog alive; the camera
    /// hears the move once a refresh, well before <see cref="HeldCameraTimeout"/> runs out, and never a gap or a stop between two refreshes.
    /// </summary>
    public TimeSpan HeldRefresh { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How long a session to a camera is kept after its last use. Long, because opening one is five requests (the camera's own time each; a slow camera takes seconds) that a person pressing a PTZ control after a pause would otherwise wait for (Task 89).</summary>
    public TimeSpan SessionIdle { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// How long what a full opening found (the PTZ service, the profile, the node) is used to open the camera again asking it only its clock
    /// (PTZ round 2). Within it a press after a pause costs the clock and the move, not the opening's several requests. A refused login, no answer or a refusal of the first
    /// command drops it at once.
    /// </summary>
    public TimeSpan PlanLife { get; init; } = TimeSpan.FromHours(1);

    /// <summary>
    /// How long what a camera's PTZ node lists, as kept with its capabilities, is used before it is read again, in the background, the next time the PTZ view
    /// opens. The view is answered from what is kept at once either way, so a camera that is slow to open its PTZ does not hold its controls back (owner,
    /// 2026-10-28: they came 5 to 10 seconds after the picture). A week, because a camera's PTZ rarely changes (the owner): a firmware update or a camera
    /// swapped at the same address is found within it, and the self-test reads it again at once.
    /// </summary>
    public TimeSpan NodeLife { get; init; } = TimeSpan.FromDays(7);

    /// <summary>
    /// The shortest move a person's tap makes: a press let go of sooner still moves the camera this long from the first send, then stops it. A press held longer
    /// moves until it is let go. The page keeps the same minimum (<c>MIN_MOVE_MS</c>). It was 400 ms (PTZ round 2, when a slow camera's stop overtook its move;
    /// the page's stop now waits for the move's answer). The owner (2026-10-28): a short press is a small step, as in another recorder, so 100 ms. A timed nudge keeps
    /// its own length (<see cref="PtzNudge.TimedMilliseconds"/>).
    /// </summary>
    public TimeSpan MinMove { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// How long one call to a camera may take. Under <see cref="ScriptLimit"/> (2026-11-16: at 15 s a call inside a script outlived the script, and a slow camera's
    /// click ended as "unreachable"), with a second to spare for a slow go-home answer.
    /// </summary>
    public TimeSpan CallLimit { get; init; } = TimeSpan.FromSeconds(9);

    /// <summary>
    /// How long opening a camera's PTZ may take: its clock read, the login and the node, which are several calls and slower than one move (2026-11-16 review:
    /// kept at the 15 s every call had before). A single move keeps <see cref="CallLimit"/>.
    /// </summary>
    public TimeSpan OpenLimit { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>How long after a move's own timeout the camera is told to stop if no newer move came: a lost client must never leave a camera moving.</summary>
    public TimeSpan WatchdogGrace { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>The longest one move sent to a camera over an open session may take. A send that takes longer is given up on and counts as sent: the camera may be moving.</summary>
    public TimeSpan SendTimeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>The longest one stop may take. Shorter than a move's: a lost client's camera is stopped within a move's limit and a stop's (5.5 s), not counting the opening of a session, which has its own limit.</summary>
    public TimeSpan StopSendTimeout { get; init; } = TimeSpan.FromSeconds(2.5);

    /// <summary>How often a camera that may be moving is looked at, to see whether its time is up.</summary>
    public TimeSpan TickInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>How long the next actor of a camera waits for the loop of the one before it to be gone before it takes over (and stops the camera, since the old one may have left it moving).</summary>
    public TimeSpan HandoverBound { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>The longest a script (a centering, a preset, home) holds the camera's loop. A script that is still there after that is cancelled and the loop goes on without it.</summary>
    public TimeSpan ScriptLimit { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The longest click to move's chain (its opening, a step, its landing, its check, a retry, a pulse and its check) is given, in real time like its checks,
    /// from the start of its script (2026-11-16: a camera that takes a step seconds late used up the whole <see cref="ScriptLimit"/> and the click ended in a
    /// 504). Long enough for the fence camera's step (answered 6 to 9 s late) and its check. A chain cut by it answers what it saw: a step that landed and was
    /// not judged yet counts as missed once, one still unanswered is no verdict; a later stage that would not fit is left to the next click. The lease is
    /// renewed meanwhile.
    /// </summary>
    public TimeSpan ClickBudget { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The script limit of a click to move: its <see cref="ClickBudget"/>, a pulse's last stop (<see cref="StopSendTimeout"/>) and a margin, so that the budget
    /// always ends the chain first. The scripts of the joystick's way stay at <see cref="ScriptLimit"/>.
    /// </summary>
    public TimeSpan ClickScriptLimit { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// How long after its send a step may stay both unanswered and not seen to turn before it is given up on (real time; 2026-11-18: the fence camera answers no
    /// step and serves nothing else while one is open, so waiting for <see cref="CallLimit"/> left no time for anything). Its request is then cancelled, which
    /// closes its connection, and the click goes on to a short turn. Longer than <see cref="SendTimeout"/>, for a camera that answers late and does turn. A click
    /// whose miss would make the steps ignored gives its step the whole <see cref="CallLimit"/> instead: a slow camera that works must not lose them.
    /// </summary>
    public TimeSpan StepSilence { get; init; } = TimeSpan.FromSeconds(6);

    /// <summary>
    /// The longest the picture check waits, after its wait, for a picture newer than the one there when the wait ended (real time): a camera the AI host decodes
    /// at under one frame a second still gives one, and a slow AI host (a picture call may take a second) cannot hold the click.
    /// </summary>
    public TimeSpan PictureLimit { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// How long a PTZ view calibration holds the camera without a command (its start, step and click take the lease for this long): long enough for a person to
    /// find the old middle of the picture after a step, far longer than a manual lease. When it runs out the calibration stops and an end still puts the camera back.
    /// </summary>
    public TimeSpan CalibrationLease { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>The most a camera's actor is given, at the end, to send its last stop (and the one more that a move given up on calls for). Wall-clock.</summary>
    public TimeSpan DisposeBound { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The longest pause before a stop that failed is tried again.</summary>
    public TimeSpan StopBackoffMax { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a camera's stop may keep failing before the camera gets an alert (the health indicator): a camera that may be left moving is not a thing to log about.</summary>
    public TimeSpan StopAlertAfter { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How long a multi-step action (save, go to a preset, home, the test) waits for the one in progress on the camera before it is turned away with 409.</summary>
    public TimeSpan ScriptWait { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Reads of one camera's capabilities or presets are coalesced to this: a read that comes while one is being made shares it, and one that comes
    /// within this time of the last shares its answer (two a second). Zero joins reads in flight only.
    /// </summary>
    public TimeSpan ReadInterval { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>False keeps the timer of the move home after idle time from running, for a test that calls it by hand.</summary>
    public bool IdleHomeTimer { get; init; } = true;

    /// <summary>The wait between two reads of the position while a move is checked. Wall-clock: it is the camera's pace, not the box's.</summary>
    public TimeSpan VerifyPoll { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>How many reads at most wait for a move to end.</summary>
    public int VerifyAttempts { get; init; } = 12;

    /// <summary>
    /// After a move to a known place, how long the check waits for a camera that says IDLE where it was to set off (many answer the command and only
    /// then start their motor) before it takes the camera as still. Counted in reads, each <see cref="VerifyPoll"/> apart.
    /// </summary>
    public TimeSpan VerifyStartWait { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How long the self-test's nudge runs.</summary>
    public TimeSpan Nudge { get; init; } = TimeSpan.FromMilliseconds(600);

    /// <summary>The most the self-test takes. It usually takes under ten seconds; a slow camera (a tested camera ran past 30) takes longer.</summary>
    public TimeSpan SelfTestBudget { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long each speed run of the response measurement (1k D8) reads the camera once it is seen to move: long enough for a speed that cheap cameras ramp up
    /// to, short enough that five runs a way fit in the range. Wall-clock.
    /// </summary>
    public TimeSpan ResponseSample { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The most the response measurement takes: a step, then five speed runs on each axis, each with its settle, the zoom run, and the zoom curve (at most
    /// <see cref="ResponseZoomCurveBudget"/>).
    /// </summary>
    public TimeSpan ResponseBudget { get; init; } = TimeSpan.FromSeconds(150);

    /// <summary>
    /// The most the zoom curve of the response measurement takes (a zoom and a small turn at each of five levels). Past it the levels measured are kept and the
    /// rest are said to be missing; the measurement goes on to put the camera back.
    /// </summary>
    public TimeSpan ResponseZoomCurveBudget { get; init; } = TimeSpan.FromSeconds(50);

    /// <summary>After a zoom of the zoom curve settles, how long the camera is given to focus before its picture is taken. Wall-clock.</summary>
    public TimeSpan ResponseFocusWait { get; init; } = TimeSpan.FromSeconds(1.5);

    /// <summary>
    /// After a turn of the zoom curve settles, how long before a frame counts as one taken after it: the live picture comes a decode late. Wall-clock.
    /// </summary>
    public TimeSpan ResponsePictureLag { get; init; } = TimeSpan.FromMilliseconds(400);

    /// <summary>Waits for the camera. Wall-clock by default.</summary>
    public Func<TimeSpan, CancellationToken, Task> Pause { get; init; } = (span, token) => Task.Delay(span, TimeProvider.System, token);

    /// <summary>
    /// Times the camera's moves in a response measurement: the delay, the step time and the speeds are read on it. Wall-clock by default; a
    /// test gives it the clock its <see cref="Pause"/> moves and its simulated camera turns on, so what is measured is what the camera did.
    /// </summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;
}

/// <summary>
/// The cameras whose stop has failed for longer than <see cref="PtzOptions.StopAlertAfter"/>, and since when. The health report reads it; a camera's
/// actor raises and clears its own entry.
/// </summary>
public sealed class PtzStopAlerts
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset> _since = new(StringComparer.Ordinal);

    public void Raise(string cameraId, DateTimeOffset since) => _since.TryAdd(cameraId, since);

    public void Clear(string cameraId) => _since.TryRemove(cameraId, out _);

    /// <summary>The cameras whose stop is failing, with the time the failures began.</summary>
    public IReadOnlyList<(string CameraId, DateTimeOffset Since)> Current() =>
        [.. _since.Select(pair => (pair.Key, pair.Value)).OrderBy(item => item.Key, StringComparer.Ordinal)];
}

/// <summary>One send to a camera that was answered: what it was (<c>move</c>, <c>stop</c>, <c>nudge</c>), how long the round trip took, and when.</summary>
public sealed record PtzRoundTrip(string Kind, TimeSpan Took, DateTimeOffset At);

/// <summary>
/// The last round trip of each camera's PTZ, for the stats (Task 89): a person who says "PTZ is slow" can be shown how long the camera took to answer
/// the last move, apart from anything the box did. Never holds an address or a login.
/// </summary>
public sealed class PtzRoundTrips
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, PtzRoundTrip> _last = new(StringComparer.Ordinal);

    public void Record(string cameraId, string kind, TimeSpan took, DateTimeOffset at) => _last[cameraId] = new PtzRoundTrip(kind, took, at);

    /// <summary>The camera's last answered send; null when there has been none since the box started.</summary>
    public PtzRoundTrip? Last(string cameraId) => _last.TryGetValue(cameraId, out PtzRoundTrip? found) ? found : null;
}

/// <summary>A PTZ request that is answered with a problem: the status, the type, and the words, in this box's own.</summary>
public class PtzProblemException : Exception
{
    public PtzProblemException(int status, string type, string title, string? detail = null, IReadOnlyDictionary<string, object?>? extensions = null, IReadOnlyList<FieldError>? errors = null)
        : base(title)
    {
        Status = status;
        Type = type;
        Title = title;
        Detail = detail;
        Extensions = extensions;
        Errors = errors;
    }

    public int Status { get; }

    public string Type { get; }

    public string Title { get; }

    public string? Detail { get; }

    public IReadOnlyDictionary<string, object?>? Extensions { get; }

    public IReadOnlyList<FieldError>? Errors { get; }

    public static PtzProblemException Of(PtzFaultMessage message) => new(
        StatusCodes.Status422UnprocessableEntity,
        Problems.Urn(message.Code),
        message.Title,
        message.Detail);

    public static PtzProblemException Invalid(string path, string message) =>
        new(StatusCodes.Status422UnprocessableEntity, Problems.Validation, "The request cannot be used as it is", errors: [new FieldError(path, message)]);

    public static PtzProblemException Unsupported(string title, string detail) =>
        new(StatusCodes.Status422UnprocessableEntity, Problems.PtzUnsupported, title, detail);

    public static PtzProblemException Missing(string what) => new(StatusCodes.Status404NotFound, Problems.NotFound, $"{what} was not found");

    /// <summary>The box is shutting down: no camera is driven any more.</summary>
    public static PtzProblemException Closed() => new(StatusCodes.Status503ServiceUnavailable, Problems.MediaUnavailable, "The server is shutting down", "Try again in a moment.");
}

/// <summary>
/// A PTZ action that a stop or a newer action of the same person took over before it finished (PTZ round 2). An action route answers it as 200
/// <c>superseded</c>; any other route as the 409 <c>ptz-stopped</c>.
/// </summary>
public sealed class PtzSupersededException : PtzProblemException
{
    public PtzSupersededException()
        : base(StatusCodes.Status409Conflict, Problems.PtzStopped, "A stop or a newer command took the place of this one", "Nothing failed. The camera does what was asked last.")
    {
    }
}

/// <summary>
/// Keeps one open session to each camera that is being driven, so that a joystick that resends ten times a second does not log in,
/// read the clock and find the PTZ service each time. A session is dropped when it has been idle, when the camera's address or login
/// changed (the fingerprint of the target differs), and on any failure that says the camera is not as it was (refused login, no answer).
/// </summary>
public sealed class PtzSessions(PtzConnect connect, TimeProvider time, PtzOptions options) : IDisposable
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Opening> _opening = new(StringComparer.Ordinal);
    private readonly Dictionary<string, KeptPlan> _plans = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <summary>What a full opening of a camera found, for the same login and address, and when: reused for <see cref="PtzOptions.PlanLife"/>.</summary>
    private sealed record KeptPlan(PtzPlan Plan, string Fingerprint, DateTimeOffset At);

    /// <summary>The plan to open the camera from asking it only its clock: one a full opening found for this login lately; null otherwise.</summary>
    private PtzPlan? PlanOf(string cameraId, string fingerprint)
    {
        lock (_gate)
        {
            return _plans.TryGetValue(cameraId, out KeptPlan? kept) && kept.Fingerprint == fingerprint && time.GetUtcNow() - kept.At < options.PlanLife ? kept.Plan : null;
        }
    }

    private sealed class Entry(OpenedPtz opened, string fingerprint, DateTimeOffset lastUsed)
    {
        public OpenedPtz Opened { get; } = opened;

        public string Fingerprint { get; } = fingerprint;

        public DateTimeOffset LastUsed { get; set; } = lastUsed;

        /// <summary>Opened from a kept plan and not yet answered: the first failure says the plan no longer holds.</summary>
        public bool Unproven { get; set; }
    }

    /// <summary>
    /// The open PTZ of a camera, opened now if need be; null when the camera has none. The opening belongs to the camera, not to the call that
    /// asked for it: a caller that stops waiting (its send timed out) leaves the opening to finish within the call limit and be kept, so a camera
    /// that takes longer than one send to log in is connected to once, and not again and again from the start.
    /// </summary>
    public async Task<IPtz?> GetAsync(string cameraId, PtzTarget target, CancellationToken cancellationToken)
    {
        string fingerprint = target.Fingerprint();
        while (true)
        {
            if (TryTake(cameraId, fingerprint) is { } kept)
            {
                return kept;
            }

            Opening flight;
            TaskCompletionSource<IPtz?>? mine = null;
            lock (_gate)
            {
                if (!_opening.TryGetValue(cameraId, out Opening? current))
                {
                    mine = new TaskCompletionSource<IPtz?>(TaskCreationOptions.RunContinuationsAsynchronously);
                    current = _opening[cameraId] = new Opening(fingerprint, mine.Task);
                }

                flight = current;
            }

            if (mine is not null)
            {
                _ = OpenAsync(cameraId, target, fingerprint, flight, mine);
            }

            if (flight.Fingerprint == fingerprint)
            {
                return await flight.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            // Another login or address is being opened for this camera: wait for it to end, then look again.
            try
            {
                await flight.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // Its own callers are told; this one opens its own.
            }
        }
    }

    private async Task OpenAsync(string cameraId, PtzTarget target, string fingerprint, Opening flight, TaskCompletionSource<IPtz?> result)
    {
        try
        {
            using var limit = new CancellationTokenSource(options.OpenLimit, time);
            PtzPlan? reuse = PlanOf(cameraId, fingerprint);
            OpenedPtz? opened = await connect(target.WithReuse(reuse), limit.Token).ConfigureAwait(false);
            if (opened is null)
            {
                result.TrySetResult(null);
                return;
            }

            Entry? replaced;
            bool gone;
            lock (_gate)
            {
                gone = _disposed;
                _sessions.Remove(cameraId, out replaced);
                if (!gone)
                {
                    _sessions[cameraId] = new Entry(opened, fingerprint, time.GetUtcNow()) { Unproven = reuse is not null };
                    if (opened.Plan is { } plan && reuse is null)
                    {
                        _plans[cameraId] = new KeptPlan(plan, fingerprint, time.GetUtcNow());
                    }
                }
            }

            replaced?.Opened.Dispose();
            if (gone)
            {
                opened.Dispose();
                result.TrySetResult(null);
                return;
            }

            result.TrySetResult(opened.Ptz);
        }
        catch (Exception error)
        {
            result.TrySetException(error);

            // Nobody may be waiting any more (the sends that asked gave up): the failure is still looked at, so it is not an unobserved one.
            _ = result.Task.Exception;
        }
        finally
        {
            lock (_gate)
            {
                if (_opening.TryGetValue(cameraId, out Opening? current) && ReferenceEquals(current, flight))
                {
                    _opening.Remove(cameraId);
                }
            }
        }
    }

    /// <summary>
    /// Reads the camera's PTZ node afresh: a full opening of its own, asking the camera everything (never a kept plan or session), within
    /// <see cref="PtzOptions.CallLimit"/>. What it found becomes the camera's plan; its connection is closed again, and the open session, if any, is left
    /// as it is. Null when the camera answered and has no PTZ.
    /// </summary>
    public async Task<PtzNode?> ReadNodeAsync(string cameraId, PtzTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        using var limit = new CancellationTokenSource(options.OpenLimit, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellationToken);
        using OpenedPtz? opened = await connect(target.WithReuse(null), linked.Token).ConfigureAwait(false);
        if (opened is null)
        {
            return null;
        }

        if (opened.Plan is { } plan)
        {
            lock (_gate)
            {
                if (!_disposed)
                {
                    _plans[cameraId] = new KeptPlan(plan, target.Fingerprint(), time.GetUtcNow());
                }
            }
        }

        return opened.Ptz.Node;
    }

    private sealed class Opening(string fingerprint, Task<IPtz?> task)
    {
        public string Fingerprint { get; } = fingerprint;

        public Task<IPtz?> Task { get; } = task;
    }

    /// <summary>Closes the sessions that have been idle too long. Called on a tick, so a camera nobody drives any more does not keep a connection.</summary>
    public int Sweep()
    {
        var expired = new List<Entry>();
        DateTimeOffset now = time.GetUtcNow();
        lock (_gate)
        {
            foreach ((string id, Entry entry) in _sessions.ToList())
            {
                if (now - entry.LastUsed > options.SessionIdle)
                {
                    _sessions.Remove(id);
                    expired.Add(entry);
                }
            }
        }

        foreach (Entry entry in expired)
        {
            entry.Opened.Dispose();
        }

        return expired.Count;
    }

    /// <summary>The number of sessions open now.</summary>
    public int Open
    {
        get
        {
            lock (_gate)
            {
                return _sessions.Count;
            }
        }
    }

    /// <summary>A call through the camera's session was answered: a session opened from a kept plan is proven.</summary>
    public void Answered(string cameraId)
    {
        lock (_gate)
        {
            if (_sessions.TryGetValue(cameraId, out Entry? entry))
            {
                entry.Unproven = false;
            }
        }
    }

    /// <summary>
    /// A call through the camera's session failed (whatever the camera said). A session opened from a kept plan that has not been answered yet is
    /// dropped with its plan, so that the next use opens the camera from the start instead of holding on to a profile or a service it no longer has.
    /// </summary>
    public void Failed(string cameraId)
    {
        bool unproven;
        lock (_gate)
        {
            unproven = _sessions.TryGetValue(cameraId, out Entry? entry) && entry.Unproven;
        }

        if (unproven)
        {
            Invalidate(cameraId);
        }
    }

    /// <summary>Forgets the session of a camera: the next use opens a new one.</summary>
    public void Invalidate(string cameraId)
    {
        Entry? gone;
        lock (_gate)
        {
            _sessions.Remove(cameraId, out gone);

            // The camera is not as it was (refused login, no answer): the next opening asks it everything again.
            _plans.Remove(cameraId);
        }

        gone?.Opened.Dispose();
    }

    public void Dispose()
    {
        Entry[] all;
        lock (_gate)
        {
            _disposed = true;
            all = [.. _sessions.Values];
            _sessions.Clear();
        }

        foreach (Entry entry in all)
        {
            entry.Opened.Dispose();
        }
    }

    private IPtz? TryTake(string cameraId, string fingerprint)
    {
        var expired = new List<Entry>();
        IPtz? found = null;
        DateTimeOffset now = time.GetUtcNow();
        lock (_gate)
        {
            foreach ((string id, Entry entry) in _sessions.ToList())
            {
                if (now - entry.LastUsed > options.SessionIdle || (id == cameraId && entry.Fingerprint != fingerprint))
                {
                    _sessions.Remove(id);
                    expired.Add(entry);
                }
            }

            if (_sessions.TryGetValue(cameraId, out Entry? current))
            {
                current.LastUsed = now;
                found = current.Opened.Ptz;
            }
        }

        foreach (Entry entry in expired)
        {
            entry.Opened.Dispose();
        }

        return found;
    }
}

/// <summary>
/// Coalesces the reads of one camera that ask the camera something (its capabilities, its presets): at most two a second. A read that comes
/// while one is in flight shares it; one that comes within <see cref="PtzOptions.ReadInterval"/> of the last shares its answer. A write
/// to the camera calls <see cref="Invalidate"/>, so what follows it is read afresh. An answer that failed is shared by those who waited for
/// it and kept by none.
/// </summary>
public sealed class PtzReadGate(TimeProvider time, PtzOptions options)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    private sealed class Entry
    {
        public Task? InFlight { get; set; }

        public object? Value { get; set; }

        public DateTimeOffset At { get; set; }

        public bool Has { get; set; }
    }

    public Task<T> ReadAsync<T>(string kind, string camera, Func<Task<T>> read)
    {
        string key = kind + "|" + camera;
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out Entry? entry))
            {
                _entries[key] = entry = new Entry();
            }

            if (entry.InFlight is Task<T> shared)
            {
                return shared;
            }

            if (entry.Has && entry.Value is T cached && time.GetUtcNow() - entry.At < options.ReadInterval)
            {
                return Task.FromResult(cached);
            }

            Task<T> started = Track(entry, read);
            entry.InFlight = started;
            return started;
        }
    }

    /// <summary>Forgets what was read of a camera, so that the next read goes to the camera.</summary>
    public void Invalidate(string camera)
    {
        lock (_gate)
        {
            foreach ((string key, Entry entry) in _entries)
            {
                if (key.EndsWith("|" + camera, StringComparison.Ordinal))
                {
                    entry.Has = false;
                    entry.Value = null;
                }
            }
        }
    }

    private async Task<T> Track<T>(Entry entry, Func<Task<T>> read)
    {
        // Never inline: the caller sets the in-flight marker after this returns.
        await Task.Yield();
        try
        {
            T value = await read().ConfigureAwait(false);
            lock (_gate)
            {
                entry.Value = value;
                entry.Has = true;
                entry.At = time.GetUtcNow();
            }

            return value;
        }
        finally
        {
            lock (_gate)
            {
                entry.InFlight = null;
            }
        }
    }
}

/// <summary>Told when a person's session ends, so that the cameras they hold are stopped and let go. Never fails and never waits.</summary>
public interface IPtzSessionEnds
{
    void SessionEnded(string userId);

    /// <summary>A camera is about to be deleted: it is stopped if it may be moving, and what is kept for it is let go. Never throws.</summary>
    Task CameraDeletingAsync(string cameraId);
}

/// <summary>What uses a preset: a patrol, an autotracking return point, a rule, the move home. Each later phase adds its own source.</summary>
public sealed record PtzPresetUse(string Kind, string Description);

/// <summary>Lists what uses a preset, so that it is not deleted or overwritten unawares (spec rule 6).</summary>
public interface IPtzPresetUsers
{
    IReadOnlyList<PtzPresetUse> UsesOf(string cameraId, string presetKey);
}

/// <summary>The one use there is in Phase 1: the home position, and the move home after idle time that goes to it.</summary>
public sealed class HomePresetUsers(SettingsStore settings) : IPtzPresetUsers
{
    public IReadOnlyList<PtzPresetUse> UsesOf(string cameraId, string presetKey)
    {
        if (presetKey != PtzKeys.Home)
        {
            return [];
        }

        var uses = new List<PtzPresetUse> { new("home", "It is this camera's home position.") };
        TimeSpan after = settings.Resolve(cameraId).Settings.PtzReturnHomeAfter;
        if (after > TimeSpan.Zero)
        {
            uses.Add(new("return-home", $"The camera goes home after {(int)after.TotalSeconds} seconds without control, and goes here."));
        }

        return uses;
    }
}

/// <summary>Stops the cameras that may be moving when the host stops: awaited, so that the process does not end under a last stop.</summary>
public sealed class PtzShutdown(PtzService service) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => service.ShutdownAsync().WaitAsync(cancellationToken);
}
