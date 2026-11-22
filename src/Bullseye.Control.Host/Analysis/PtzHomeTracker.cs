using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// Tells the AI host whether each PTZ camera is at its home preset and whether it moves (1d D26, Q20), so that it pauses the camera's zones while it is
/// away and keeps detecting. The facts are the commands the box sends (<see cref="PtzService.CommandSent"/>) and, for cameras that report where they point, a
/// read every <see cref="PollEvery"/> that catches moves made by others (the camera's own app, its patrol). Only PTZ cameras with detection on matter to the AI
/// host: only theirs are sent and only they are read. A change goes once; a send that fails is tried once more on the next pass, and every state goes again
/// when the AI host connects.
/// </summary>
public sealed class PtzHomeTracker : BackgroundService
{
    /// <summary>How often a camera that reports its position is read (the plan's D26 constant; no setting holds it).</summary>
    public static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(30);

    /// <summary>How late a wait may fire for the clock having moved while its timer was armed: far below anything the tracker times.</summary>
    private static readonly TimeSpan ArmingSlack = TimeSpan.FromMilliseconds(1);

    private readonly PtzService _ptz;
    private readonly PtzStore _store;
    private readonly PtzLeases _leases;
    private readonly CameraStore _cameras;
    private readonly SettingsStore _settings;
    private readonly IAiHost _ai;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Func<string, CancellationToken, Task<bool?>> _readAtHome;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, PtzHomeState> _states = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PtzCommandFact> _lastMoves = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (bool AtHome, bool Moving)> _sent = new(StringComparer.Ordinal);
    private readonly HashSet<string> _reading = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly SemaphoreSlim _pass = new(1, 1);
    private DateTimeOffset _nextPoll = DateTimeOffset.MinValue;

    /// <summary>The PTZ cameras with detection on, as last read; null when a change may have made it stale. Read from the stores only when needed, not per move.</summary>
    private HashSet<string>? _relevant;

    /// <summary>Counts the changes that made <see cref="_relevant"/> stale: a read of the stores that one overtook is not kept.</summary>
    private long _relevantGeneration;
    private readonly Action? _storesRead;
    private HashSet<string> _relevantBefore = new(StringComparer.Ordinal);

    /// <param name="readAtHome">Where a poll's read comes from; <see cref="PtzService.ReadAtHomeAsync"/> unless a test holds a read back.</param>
    /// <param name="storesRead">Called once the stores are read for the cameras that matter, before the result is kept: a test changes a store there.</param>
    public PtzHomeTracker(
        PtzService ptz,
        PtzStore store,
        PtzLeases leases,
        CameraStore cameras,
        SettingsStore settings,
        IAiHost ai,
        TimeProvider time,
        ILogger logger,
        Func<string, CancellationToken, Task<bool?>>? readAtHome = null,
        Action? storesRead = null)
    {
        _storesRead = storesRead;
        _readAtHome = readAtHome ?? ptz.ReadAtHomeAsync;
        _ptz = ptz;
        _store = store;
        _leases = leases;
        _cameras = cameras;
        _settings = settings;
        _ai = ai;
        _time = time;
        _logger = logger;
        _ptz.CommandSent += Record;
        _ai.Connected += Reconnected;

        // A camera whose detection is switched on while the link is up gets its state on this wake, with no reconnection; one deleted is forgotten.
        _settings.Changed += Restudy;
        _cameras.Changed += Restudy;
        if (_ptz.Parking is { } parking)
        {
            parking.Changed += Restudy;
        }
    }

    /// <summary>Whether the box knows the camera is away from home or moving now: what switching its PTZ controls off has to undo first.</summary>
    public bool Away(string cameraId)
    {
        lock (_gate)
        {
            return _states.TryGetValue(cameraId, out PtzHomeState? state) && state.At(_time.GetUtcNow()) is not (true, false);
        }
    }

    /// <summary>
    /// A fact from the box's own PTZ commands. Called on the sending thread: a move only notes the fact, with no read of the store, since a joystick send
    /// waits for it (Task 89), and wakes the loop only when the AI host has yet to hear the camera's state. A go-home is rare and reads whether the camera
    /// reports its position, which its read-back depends on.
    /// </summary>
    public void Record(PtzCommandFact fact)
    {
        ArgumentNullException.ThrowIfNull(fact);
        bool? reports = fact.Kind == PtzCommandKind.HomeReached ? _store.Capabilities(fact.CameraId)?.CanReportPosition == true : null;
        bool wake;
        lock (_gate)
        {
            PtzHomeState state = StateOf(fact.CameraId, reports);
            switch (fact.Kind)
            {
                case PtzCommandKind.Move when fact.Holds is { } holds:
                    state.MoveHeld(fact.At, holds);
                    _lastMoves[fact.CameraId] = fact;
                    break;
                case PtzCommandKind.Move:
                    state.MoveSent(fact.At);
                    _lastMoves[fact.CameraId] = fact;
                    break;
                case PtzCommandKind.Stop:
                    state.MoveEnded(fact.At);
                    break;
                default:
                    state.HomeReached(fact.At, fact.HomeMatches);

                    // A home set or gone to may follow a self-test that changed what the camera is: the next pass reads the stores afresh.
                    InvalidateLocked();
                    break;
            }

            // A stop or a move that ends by itself moves the end of the settle the loop waits for; a joystick refresh matters only when it changes what was sent.
            bool matters = _relevant is not { } relevant || relevant.Contains(fact.CameraId);
            bool refresh = fact.Kind == PtzCommandKind.Move && fact.Holds is not null;
            wake = matters && (!refresh || !_sent.TryGetValue(fact.CameraId, out (bool, bool) sent) || sent != state.At(fact.At));
        }

        if (wake)
        {
            Wake();
        }
    }

    /// <summary>The last move the box sent a camera, with its origin (block 1k tells its own moves by it); null before any.</summary>
    public PtzCommandFact? LastMove(string cameraId)
    {
        lock (_gate)
        {
            return _lastMoves.GetValueOrDefault(cameraId);
        }
    }

    /// <summary>
    /// The camera's last move is autotrack's own (1k D4): a step or a continuous move it sent under its lease, whose image motion it told the AI host, so the
    /// end of the move keeps the tracks. Its return home or to its return preset is not: no motion was planned for it, and D26 ends the tracks as for any move.
    /// </summary>
    public bool OwnMove(string cameraId) =>
        LastMove(cameraId) is { Holder.Kind: PtzHolderKind.Autotrack, Operation: PtzOperation.Move or PtzOperation.Center or PtzOperation.Stop };

    /// <summary>
    /// The cameras the next poll reads: PTZ with detection on, reporting where they point, with a home to compare with, and neither moving nor held by anyone
    /// (a read in the middle of an operator's moves would only compete with them). A camera whose last read has yet to answer stays one: the poll itself
    /// starts no second read of it, so that which cameras qualify never depends on a read in flight.
    /// </summary>
    public IReadOnlyList<string> PollTargets()
    {
        DateTimeOffset now = _time.GetUtcNow();
        var targets = new List<string>();
        foreach (string camera in Relevant())
        {
            if (_store.Capabilities(camera)?.CanReportPosition != true || _ptz.HomePosition(camera) is null || _leases.Current(camera) is not null)
            {
                continue;
            }

            lock (_gate)
            {
                if (_states.TryGetValue(camera, out PtzHomeState? state) && state.At(now).Moving)
                {
                    continue;
                }
            }

            targets.Add(camera);
        }

        return targets;
    }

    /// <summary>
    /// One pass: the poll's reads when it is due, each started on its own (a camera that does not answer holds back no other), then every change since the last
    /// pass to the AI host. The loop runs it on each wake; a test calls it.
    /// </summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        StartDuePolls(cancellationToken);
        await _pass.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SendChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _pass.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (true)
        {
            bool failed = false;
            try
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                ControlLog.PtzHomePassFailed(_logger, error.GetType().Name);
                failed = true;
            }

            // A pass that failed waits for the next poll or change, never runs again at once.
            DateTimeOffset deadline = failed ? NextPoll() : NextDue();
            if (failed && deadline <= _time.GetUtcNow())
            {
                deadline = _time.GetUtcNow() + PollEvery;
            }

            using CancellationTokenSource? due = Arm(deadline);
            if (due is null)
            {
                continue;
            }

            using var either = CancellationTokenSource.CreateLinkedTokenSource(due.Token, stoppingToken);
            try
            {
                await _wake.WaitAsync(either.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
            {
                // The poll or the end of a move is due.
            }
        }
    }

    /// <summary>
    /// A token that fires at <paramref name="deadline"/>, or null when it has come. A timer counts from when it is armed, not from the read of the clock its
    /// wait came from: a clock that moved on in between makes it fire that much late, past a deadline nothing else wakes the loop for. So it is armed again
    /// until the clock stood still, within <see cref="ArmingSlack"/>, while it was armed.
    /// </summary>
    private CancellationTokenSource? Arm(DateTimeOffset deadline)
    {
        while (true)
        {
            DateTimeOffset read = _time.GetUtcNow();
            TimeSpan wait = deadline - read;
            if (wait <= TimeSpan.Zero)
            {
                return null;
            }

            var due = new CancellationTokenSource(wait, _time);
            if (_time.GetUtcNow() - read <= ArmingSlack)
            {
                return due;
            }

            due.Dispose();
        }
    }

    public override void Dispose()
    {
        _ptz.CommandSent -= Record;
        _ai.Connected -= Reconnected;
        _settings.Changed -= Restudy;
        _cameras.Changed -= Restudy;
        _wake.Dispose();
        _pass.Dispose();
        base.Dispose();
    }

    private void StartDuePolls(CancellationToken cancellationToken)
    {
        DateTimeOffset now = _time.GetUtcNow();
        bool due;
        lock (_gate)
        {
            due = now >= _nextPoll;
        }

        // Each poll also reads the stores afresh: a camera tested since now reports its position. A camera that has just come to matter is read at once.
        if (due)
        {
            Invalidate();
        }

        _ = Relevant();
        lock (_gate)
        {
            if (now < _nextPoll)
            {
                return;
            }

            _nextPoll = now + PollEvery;
        }

        foreach (string camera in PollTargets())
        {
            lock (_gate)
            {
                if (!_reading.Add(camera))
                {
                    continue;
                }
            }

            _ = ReadAsync(camera, cancellationToken);
        }
    }

    /// <summary>One camera's read, on its own: its result is noted under the lock and wakes the loop. Never throws, and logs nothing per poll.</summary>
    private async Task ReadAsync(string camera, CancellationToken cancellationToken)
    {
        try
        {
            if (await _readAtHome(camera, cancellationToken).ConfigureAwait(false) is not { } matches)
            {
                // Can't tell is not away: the state stays as it was.
                return;
            }

            bool reports = _store.Capabilities(camera)?.CanReportPosition == true;
            bool changed;
            lock (_gate)
            {
                PtzHomeState state = StateOf(camera, reports);
                (bool, bool) before = state.At(_time.GetUtcNow());
                bool wasKnown = state.Known;
                state.PositionRead(_time.GetUtcNow(), matches);
                changed = !wasKnown || before != state.At(_time.GetUtcNow());
            }

            if (changed)
            {
                Wake();
            }
        }
        catch (Exception)
        {
            // A camera that does not answer, or the box shutting down: it is read again on the next poll.
        }
        finally
        {
            lock (_gate)
            {
                _reading.Remove(camera);
            }
        }
    }

    private async Task SendChangesAsync(CancellationToken cancellationToken)
    {
        HashSet<string> relevant = Relevant();
        DateTimeOffset now = _time.GetUtcNow();
        var due = new List<(string Camera, (bool AtHome, bool Moving) State, bool? WasHome)>();
        lock (_gate)
        {
            // A camera that no longer matters is forgotten as sent, so that it goes again once it does.
            foreach (string gone in _sent.Keys.Where(camera => !relevant.Contains(camera)).ToList())
            {
                _sent.Remove(gone);
            }

            foreach (string camera in relevant)
            {
                if (!_states.TryGetValue(camera, out PtzHomeState? state) || !state.Known)
                {
                    continue;
                }

                (bool AtHome, bool Moving) current = state.At(now);
                bool known = _sent.TryGetValue(camera, out (bool AtHome, bool Moving) last);
                if (!known || last != current)
                {
                    due.Add((camera, current, known ? last.AtHome : null));

                    // Noted as sent before it goes, so that a fact that changes nothing meanwhile does not wake the loop for it.
                    _sent[camera] = current;
                }
            }
        }

        foreach ((string camera, (bool AtHome, bool Moving) state, bool? wasHome) in due)
        {
            try
            {
                await _ai.SetPtzStateAsync(camera, state.AtHome, state.Moving, OwnMove(camera), cancellationToken).ConfigureAwait(false);
                if (wasHome is { } before && before != state.AtHome)
                {
                    ControlLog.PtzHomeChanged(_logger, camera, state.AtHome ? "home" : "away");
                }
            }
            catch (AiHostUnavailableException)
            {
                // Normal while no camera uses the detector, the AI host is down, or a call timed out on a live link. No log: it is tried once more
                // on the next pass (a change, a poll, a move ending), never in a loop, and a reconnection sends every state again.
                Unsent(camera, state);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                ControlLog.PtzHomeSendFailed(_logger, camera, error.GetType().Name);
                Unsent(camera, state);
            }
        }
    }

    private void Unsent(string camera, (bool AtHome, bool Moving) tried)
    {
        lock (_gate)
        {
            if (_sent.TryGetValue(camera, out (bool, bool) noted) && noted == tried)
            {
                _sent.Remove(camera);
            }
        }
    }

    /// <summary>
    /// The PTZ cameras with detection on: what the AI host treats as PTZ is what the pusher sends it (a capability that says the camera moves). Read afresh
    /// after a change of settings or cameras and at each poll; a camera deleted since is forgotten then, and one that has just come to matter is polled at once.
    /// </summary>
    private HashSet<string> Relevant()
    {
        while (true)
        {
            long generation;
            lock (_gate)
            {
                if (_relevant is { } cached)
                {
                    return cached;
                }

                generation = _relevantGeneration;
            }

            StoredSettings stored = _settings.Snapshot();
            IReadOnlyList<CameraRecord> all = _cameras.List();
            HashSet<string> relevant = new(
                all.Where(camera => _store.Capabilities(camera.Id)?.CanMove == true && stored.Resolve(camera.Id).Settings is { DetectionEnabled: true } resolved && (resolved.PtzEnabled || _ptz.SwitchingOff(camera.Id))).Select(camera => camera.Id),
                StringComparer.Ordinal);
            var present = new HashSet<string>(all.Select(camera => camera.Id), StringComparer.Ordinal);
            _storesRead?.Invoke();
            lock (_gate)
            {
                // A change that came while the stores were read may not be in what was read: kept, it would hide that change until the next poll.
                if (_relevantGeneration != generation)
                {
                    continue;
                }

                foreach (string gone in _states.Keys.Where(camera => !present.Contains(camera)).ToList())
                {
                    _states.Remove(gone);
                    _lastMoves.Remove(gone);
                    _sent.Remove(gone);
                }

                if (relevant.Any(camera => !_relevantBefore.Contains(camera)))
                {
                    _nextPoll = DateTimeOffset.MinValue;
                }

                _relevantBefore = relevant;
                _relevant = relevant;
            }

            return relevant;
        }
    }

    private void Invalidate()
    {
        lock (_gate)
        {
            InvalidateLocked();
        }
    }

    private void InvalidateLocked()
    {
        _relevant = null;
        _relevantGeneration++;
    }

    private void Restudy()
    {
        Invalidate();
        Wake();
    }

    private DateTimeOffset NextPoll()
    {
        lock (_gate)
        {
            return _nextPoll;
        }
    }

    /// <summary>The next poll, or sooner the end of a move the AI host was told of: "no longer moving" has no command of its own.</summary>
    private DateTimeOffset NextDue()
    {
        lock (_gate)
        {
            DateTimeOffset next = _nextPoll;
            foreach ((string camera, (bool _, bool moving)) in _sent)
            {
                if (moving && _states.TryGetValue(camera, out PtzHomeState? state) && state.SettlesAt is { } settles && settles < next)
                {
                    next = settles;
                }
            }

            return next;
        }
    }

    /// <summary>The camera's state, made on its first fact. <paramref name="reportsPosition"/>, when read, updates it: a camera tested after its first move.</summary>
    private PtzHomeState StateOf(string camera, bool? reportsPosition)
    {
        if (!_states.TryGetValue(camera, out PtzHomeState? state))
        {
            state = new PtzHomeState(reportsPosition ?? false);
            _states[camera] = state;
        }

        if (reportsPosition is { } reports)
        {
            state.ReportsPosition = reports;
        }

        return state;
    }

    private void Reconnected()
    {
        lock (_gate)
        {
            _sent.Clear();
        }

        Wake();
    }

    private void Wake()
    {
        try
        {
            if (_wake.CurrentCount == 0)
            {
                _wake.Release();
            }
        }
        catch (Exception error) when (error is SemaphoreFullException or ObjectDisposedException)
        {
            // Already woken, or shutting down.
        }
    }
}
