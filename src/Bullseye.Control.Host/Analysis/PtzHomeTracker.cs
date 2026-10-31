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
/// host: only theirs are sent and only they are read. A change goes once; an AI host that is not dialled now is not asked again until it connects, when every
/// state goes again.
/// </summary>
public sealed class PtzHomeTracker : BackgroundService
{
    /// <summary>How often a camera that reports its position is read (the plan's D26 constant; no setting holds it).</summary>
    public static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(30);

    private readonly PtzService _ptz;
    private readonly PtzStore _store;
    private readonly PtzLeases _leases;
    private readonly CameraStore _cameras;
    private readonly SettingsStore _settings;
    private readonly IAiHost _ai;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, PtzHomeState> _states = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PtzCommandFact> _lastMoves = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (bool AtHome, bool Moving)> _sent = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly SemaphoreSlim _pass = new(1, 1);
    private DateTimeOffset _nextPoll = DateTimeOffset.MinValue;

    public PtzHomeTracker(PtzService ptz, PtzStore store, PtzLeases leases, CameraStore cameras, SettingsStore settings, IAiHost ai, TimeProvider time, ILogger logger)
    {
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

        // A camera whose detection is switched on while the link is up gets its state on this wake, with no reconnection.
        _settings.Changed += Wake;
    }

    /// <summary>
    /// A fact from the box's own PTZ commands. Called on the sending thread: a move only notes the fact and wakes the loop, with no read of the store, since a
    /// joystick send waits for it (Task 89). A go-home is rare and reads whether the camera reports its position, which its read-back depends on.
    /// </summary>
    public void Record(PtzCommandFact fact)
    {
        ArgumentNullException.ThrowIfNull(fact);
        bool? reports = fact.Kind == PtzCommandKind.Move ? null : _store.Capabilities(fact.CameraId)?.CanReportPosition == true;
        lock (_gate)
        {
            PtzHomeState state = StateOf(fact.CameraId, reports);
            if (fact.Kind == PtzCommandKind.Move)
            {
                state.MoveSent(fact.At);
                _lastMoves[fact.CameraId] = fact;
            }
            else
            {
                state.HomeReached(fact.At, fact.HomeMatches);
            }
        }

        Wake();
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
    /// The cameras the next poll reads: PTZ with detection on, reporting where they point, with a home to compare with, and neither moving nor held by
    /// anyone (a read in the middle of an operator's moves would only compete with them).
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

    /// <summary>One pass: the poll when it is due, then every change since the last pass to the AI host. The loop runs it on each wake; a test calls it.</summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        await _pass.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_time.GetUtcNow() >= _nextPoll)
            {
                _nextPoll = _time.GetUtcNow() + PollEvery;
                await PollAsync(cancellationToken).ConfigureAwait(false);
            }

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
            TimeSpan wait = (failed ? _nextPoll : NextDue()) - _time.GetUtcNow();
            if (failed && wait <= TimeSpan.Zero)
            {
                wait = PollEvery;
            }
            if (wait <= TimeSpan.Zero)
            {
                continue;
            }

            using var due = new CancellationTokenSource(wait, _time);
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

    public override void Dispose()
    {
        _ptz.CommandSent -= Record;
        _ai.Connected -= Reconnected;
        _settings.Changed -= Wake;
        _wake.Dispose();
        _pass.Dispose();
        base.Dispose();
    }

    private async Task PollAsync(CancellationToken cancellationToken)
    {
        foreach (string camera in PollTargets())
        {
            bool? atHome;
            try
            {
                atHome = await _ptz.ReadAtHomeAsync(camera, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // One camera's read never stops the others, and nothing is logged per poll: it is read again on the next one.
                atHome = null;
            }

            if (atHome is not { } matches)
            {
                // Can't tell is not away: the state stays as it was.
                continue;
            }

            bool reports = _store.Capabilities(camera)?.CanReportPosition == true;
            lock (_gate)
            {
                StateOf(camera, reports).PositionRead(_time.GetUtcNow(), matches);
            }
        }
    }

    private async Task SendChangesAsync(CancellationToken cancellationToken)
    {
        HashSet<string> relevant = [.. Relevant()];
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

                    // Noted as sent before it goes: a send that fails is not tried again in a loop, but with the next change or reconnection.
                    _sent[camera] = current;
                }
            }
        }

        foreach ((string camera, (bool atHome, bool moving), bool? wasHome) in due)
        {
            try
            {
                await _ai.SetPtzStateAsync(camera, atHome, moving, cancellationToken).ConfigureAwait(false);
                if (wasHome is { } before && before != atHome)
                {
                    ControlLog.PtzHomeChanged(_logger, camera, atHome ? "home" : "away");
                }
            }
            catch (AiHostUnavailableException)
            {
                // Normal while no camera uses the detector or the AI host is down: the reconnection sends every state again.
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                ControlLog.PtzHomeSendFailed(_logger, camera, error.GetType().Name);
            }
        }
    }

    /// <summary>The PTZ cameras with detection on: what the AI host treats as PTZ is what the pusher sends it (a capability that says the camera moves).</summary>
    private List<string> Relevant()
    {
        StoredSettings stored = _settings.Snapshot();
        return [.. _cameras.List()
            .Where(camera => _store.Capabilities(camera.Id)?.CanMove == true && stored.Resolve(camera.Id).Settings.DetectionEnabled)
            .Select(camera => camera.Id)];
    }

    /// <summary>The next poll, or sooner the end of a move the AI host was told of: "no longer moving" has no command of its own.</summary>
    private DateTimeOffset NextDue()
    {
        DateTimeOffset next = _nextPoll;
        lock (_gate)
        {
            foreach ((string camera, (bool _, bool moving)) in _sent)
            {
                if (moving && _states.TryGetValue(camera, out PtzHomeState? state) && state.SettlesAt is { } settles && settles < next)
                {
                    next = settles;
                }
            }
        }

        return next;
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
