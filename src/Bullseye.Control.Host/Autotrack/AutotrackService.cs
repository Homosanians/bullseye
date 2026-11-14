using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Autotrack;

/// <summary>The events socket's word of a follow (<c>{"type":"autotrack","autotrack":…}</c>): started or ended, with the reason and the person where one did it.</summary>
public sealed record AutotrackChangeModel(
    string CameraId,
    string State,
    string TrackId,
    string Label,
    string StartedBy,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? By,
    DateTimeOffset At);

/// <summary>A text message of the event stream about a follow. Added in 1k; a reader ignores a type it does not know.</summary>
public sealed record AutotrackStreamMessage(string Type, AutotrackChangeModel Autotrack);

/// <summary>A message of a camera's follow socket: the target's box at a detector step.</summary>
public sealed record AutotrackBoxMessage(string Type, string TrackId, string Label, AutotrackBoxModel Box, bool Matched, DateTimeOffset At);

/// <summary>A message of a camera's follow socket: the follow ended, and why.</summary>
public sealed record AutotrackEndMessage(string Type, string Reason);

/// <summary>
/// Server-driven autotrack (1k D1, D5, D7, D9, D10): one loop per followed camera, in the control host. A follow starts from a click on Live (or, in Task 11, a
/// filter): the AI host picks the track at the point and streams its box at every detector step. On each box the loop predicts, runs the controller, sends the
/// move through <see cref="PtzService"/> at autotrack's priority, and tells the AI host the image motion the move should cause, so its tracker keeps the
/// track across our own moves. A tick between boxes runs the lost window and the longest follow on.
/// <para>
/// Leases (D5): autotrack holds the camera below a person and a rule, renewed at every box and tick (its lease is short); a person's command takes the camera
/// at once, and the follow ends as taken over, with the camera left where the person has it. Ends (D9): lost for <c>autotrack.lost_after</c>, the longest
/// follow, detection off and the AI host gone bring the camera back to <c>autotrack.return_preset</c> (home when unset or gone); Stop and a take-over leave it
/// where it is; a camera gone lets it go. In memory (D10): a restart ends every follow and resumes none.
/// </para>
/// </summary>
public sealed class AutotrackService : BackgroundService
{
    /// <summary>How often each follow's loop runs with no box (a plain constant): the detector's step at 5 fps.</summary>
    public static readonly TimeSpan TickEvery = TimeSpan.FromMilliseconds(200);

    /// <summary>How often the lease is renewed while the camera goes back to its return point, a script of up to 10 s (a plain constant).</summary>
    private static readonly TimeSpan RenewDuringReturn = TimeSpan.FromSeconds(1);

    /// <summary>How many calls of a follow in a row the AI host may leave unanswered before it counts as gone (a plain constant; one may be a timeout).</summary>
    private const int AiGoneAfter = 2;

    /// <summary>How many inputs a follow's loop keeps waiting; past it the oldest go (a newer box says more).</summary>
    private const int InboxLength = 16;

    private readonly PtzService _ptz;
    private readonly PtzLeases _leases;
    private readonly PtzStore _store;
    private readonly CameraStore _cameras;
    private readonly SettingsStore _settings;
    private readonly AccountStore? _accounts;
    private readonly IAiHost _ai;
    private readonly AutotrackSignals _signals;
    private readonly IAuditLog? _audit;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<string, Runner> _runners = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _starting = new(1, 1);
    private readonly Lock _listenersGate = new();
    private readonly List<Action<AutotrackChangeModel>> _changes = [];
    private readonly Dictionary<string, List<Action<object>>> _streams = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stopping = new();
    private int _disposed;

    public AutotrackService(
        PtzService ptz,
        PtzLeases leases,
        PtzStore store,
        CameraStore cameras,
        SettingsStore settings,
        IAiHost ai,
        AutotrackSignals signals,
        TimeProvider time,
        ILoggerFactory loggers,
        AccountStore? accounts = null,
        IAuditLog? audit = null)
    {
        ArgumentNullException.ThrowIfNull(loggers);
        _ptz = ptz;
        _leases = leases;
        _store = store;
        _cameras = cameras;
        _settings = settings;
        _accounts = accounts;
        _ai = ai;
        _signals = signals;
        _audit = audit;
        _time = time;
        _logger = loggers.CreateLogger(ControlLog.ApiCategory);
        _signals.Target += Accept;
        _signals.AiGone += AiGone;
        _settings.Changed += Recheck;
        _cameras.Changed += Recheck;
    }

    /// <summary>The cameras followed now.</summary>
    public IReadOnlyCollection<string> Following => [.. _runners.Keys];

    /// <summary>
    /// Starts following the target at (<paramref name="x"/>, <paramref name="y"/>) of the camera's picture. A follow already running on the camera is ended
    /// first (a person's click replaces the target). <paramref name="released"/>, the starter's own hold of the camera (their tab), is let go first, so that it
    /// does not block autotrack, which holds the camera below a person.
    /// </summary>
    /// <exception cref="PtzProblemException">409 <c>ptz-busy</c> while a person or a rule holds the camera; 422 <c>autotrack-nothing-there</c>; 503 <c>autotrack-unavailable</c>.</exception>
    public async Task<AutotrackFollowModel> StartAsync(string cameraId, double x, double y, AutotrackStarter starter, PtzHolder? released, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(cameraId);
        ArgumentNullException.ThrowIfNull(starter);
        await _starting.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_runners.TryGetValue(cameraId, out Runner? running))
            {
                await EndAsync(running, FollowEnd.Stopped, starter.UserName, quiet: true).ConfigureAwait(false);
            }

            if (released is { } own)
            {
                _leases.Release(cameraId, own);
            }

            PtzHolder holder = PtzHolder.Autotrack(cameraId);
            await _ptz.HoldAsync(cameraId, holder, PtzLeases.AutotrackPriority, cancellationToken).ConfigureAwait(false);
            EffectiveSettings settings = _settings.Resolve(cameraId).Settings;
            FollowReply reply;
            try
            {
                reply = await _ai.FollowAsync(
                    new FollowRequest { CameraId = cameraId, X = (float)x, Y = (float)y, AtUnixMs = _time.GetUtcNow().ToUnixTimeMilliseconds(), Labels = { AutotrackFollow.Labels } },
                    cancellationToken).ConfigureAwait(false);
            }
            catch (AiHostUnavailableException)
            {
                _leases.Release(cameraId, holder);
                throw Unavailable();
            }

            if (reply.Refused.Length > 0 || reply.TrackId.Length == 0)
            {
                _leases.Release(cameraId, holder);
                throw reply.Refused == "nothing_there" ? NothingThere() : Unavailable();
            }

            DateTimeOffset now = _time.GetUtcNow();
            var follow = new AutotrackFollow(cameraId, reply, now, AutotrackFollow.TuningFor(settings, _store.Capabilities(cameraId)), AutotrackFollow.LimitsFor(settings), starter);
            var runner = new Runner(follow, holder, CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token));
            _runners[cameraId] = runner;
            runner.Loop = Task.Run(() => LoopAsync(runner), CancellationToken.None);
            string label = follow.SubLabel ?? follow.Label;
            string startedBy = StartedBy(starter);
            string mode = follow.Tuning.Mode == AutotrackMoveKind.Continuous ? "continuous" : "steps";
            ControlLog.AutotrackStarted(_logger, cameraId, reply.TrackId, label, startedBy, mode);
            if (starter.ByPerson)
            {
                Audit(cameraId, starter, $"{starter.UserName} started a follow of a {follow.SubLabel ?? follow.Label} on {CameraName(cameraId)}.");
            }

            Publish(new AutotrackChangeModel(cameraId, "started", reply.TrackId, follow.SubLabel ?? follow.Label, StartedBy(starter), null, starter.UserName, now));
            return new AutotrackFollowModel(reply.TrackId, follow.SubLabel ?? follow.Label);
        }
        finally
        {
            _starting.Release();
        }
    }

    /// <summary>Ends the camera's follow by Stop: the camera stops where it is. False when nothing was followed.</summary>
    public async Task<bool> StopAsync(string cameraId, AutotrackStarter? by, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(cameraId);
        await _starting.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_runners.TryGetValue(cameraId, out Runner? runner))
            {
                return false;
            }

            await EndAsync(runner, FollowEnd.Stopped, by?.UserName, quiet: false, stopper: by).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _starting.Release();
        }
    }

    /// <summary>The camera's follow now: <c>idle</c>, <c>following</c> or <c>lost</c>.</summary>
    public AutotrackStateModel State(string cameraId)
    {
        if (!_runners.TryGetValue(cameraId, out Runner? runner) || runner.Follow.Session.State == FollowState.Ended)
        {
            return new AutotrackStateModel("idle", null, null, null, null, null, null);
        }

        AutotrackFollow follow = runner.Follow;
        PictureBox box = follow.Box;
        return new AutotrackStateModel(
            follow.Session.State == FollowState.Lost ? "lost" : "following",
            follow.TrackId,
            follow.SubLabel ?? follow.Label,
            StartedBy(follow.Starter),
            follow.Starter.UserName,
            follow.Session.StartedAt,
            new AutotrackBoxModel(box.Left, box.Top, box.Width, box.Height));
    }

    /// <summary>Listens to every follow's start and end, for the events socket. Dispose the result to stop.</summary>
    public IDisposable Subscribe(Action<AutotrackChangeModel> listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        lock (_listenersGate)
        {
            _changes.Add(listener);
        }

        return new Unsubscriber(() =>
        {
            lock (_listenersGate)
            {
                _changes.Remove(listener);
            }
        });
    }

    /// <summary>Listens to one camera's follow: its boxes (<see cref="AutotrackBoxMessage"/>) and its end (<see cref="AutotrackEndMessage"/>). Dispose the result to stop.</summary>
    public IDisposable Watch(string cameraId, Action<object> listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        lock (_listenersGate)
        {
            if (!_streams.TryGetValue(cameraId, out List<Action<object>>? listeners))
            {
                listeners = [];
                _streams[cameraId] = listeners;
            }

            listeners.Add(listener);
        }

        return new Unsubscriber(() =>
        {
            lock (_listenersGate)
            {
                if (_streams.TryGetValue(cameraId, out List<Action<object>>? listeners) && listeners.Remove(listener) && listeners.Count == 0)
                {
                    _streams.Remove(cameraId);
                }
            }
        });
    }

    /// <summary>Waits until every follow's loop has taken what it was given so far; for tests, which move a clock of their own.</summary>
    internal async Task SettledAsync()
    {
        foreach (Runner runner in _runners.Values)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (runner.Inbox.Writer.TryWrite(new Input.Mark(done)))
            {
                await Task.WhenAny(done.Task, runner.Ended.Task).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            }
        }
    }

    /// <summary>One box of the AI host's target stream: to its camera's follow, if any.</summary>
    internal void Accept(TargetBox box)
    {
        if (_runners.TryGetValue(box.CameraId, out Runner? runner))
        {
            runner.Inbox.Writer.TryWrite(new Input.Box(box));
        }
    }

    /// <summary>The AI host's watch ended: every follow ends as the AI host gone, and the camera goes back.</summary>
    internal void AiGone()
    {
        foreach (Runner runner in _runners.Values)
        {
            runner.RequestEnd(new Input.End(FollowEnd.AiGone, null, null));
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TickEvery, _time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                foreach (Runner runner in _runners.Values)
                {
                    runner.Inbox.Writer.TryWrite(Input.Tick.Instance);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        // A restart ends every follow and resumes none (D10): the loops end, and autotrack's short lease lets the camera go.
        await _stopping.CancelAsync().ConfigureAwait(false);
        foreach (Runner runner in _runners.Values)
        {
            runner.Inbox.Writer.TryComplete();
        }

        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    public override void Dispose()
    {
        // Registered as itself and as a hosted service: disposed twice.
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _signals.Target -= Accept;
        _signals.AiGone -= AiGone;
        _settings.Changed -= Recheck;
        _cameras.Changed -= Recheck;
        _stopping.Cancel();
        _stopping.Dispose();
        _starting.Dispose();
        base.Dispose();
    }

    private void Recheck()
    {
        foreach (Runner runner in _runners.Values)
        {
            runner.Inbox.Writer.TryWrite(Input.Check.Instance);
        }
    }

    private async Task LoopAsync(Runner runner)
    {
        try
        {
            await foreach (Input input in runner.Inbox.Reader.ReadAllAsync(runner.Cancel.Token).ConfigureAwait(false))
            {
                if (input is Input.Mark mark)
                {
                    mark.Done.TrySetResult();
                    continue;
                }

                if ((runner.PendingEnd ?? await StepAsync(runner, input).ConfigureAwait(false)) is { } end)
                {
                    await FinishAsync(runner, end.Reason, end.By, end.Stopper).ConfigureAwait(false);
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (runner.Cancel.IsCancellationRequested)
        {
            // The box is stopping.
        }
        catch (Exception error)
        {
            // Anything else ends the follow, so that no camera is left marked as followed by a loop that is gone.
            ControlLog.AutotrackFailed(_logger, runner.Follow.CameraId, error.GetType().Name);
            await FinishAsync(runner, FollowEnd.CameraGone, null, null).ConfigureAwait(false);
        }
        finally
        {
            runner.Ended.TrySetResult();
            while (runner.Inbox.Reader.TryRead(out Input? left))
            {
                (left as Input.Mark)?.Done.TrySetResult();
            }
        }
    }

    /// <summary>One input of a follow's loop; the end it comes to, or null to go on.</summary>
    private async Task<Input.End?> StepAsync(Runner runner, Input input)
    {
        AutotrackFollow follow = runner.Follow;
        string cameraId = follow.CameraId;
        if (input is Input.End end)
        {
            return end;
        }

        if (input is Input.Check)
        {
            if (_cameras.Find(cameraId) is null)
            {
                return new Input.End(FollowEnd.CameraGone, null, null);
            }

            EffectiveSettings settings = _settings.Resolve(cameraId).Settings;
            return !settings.DetectionEnabled ? new Input.End(FollowEnd.DetectionOff, null, null)
                : !settings.AutotrackEnabled ? new Input.End(FollowEnd.Stopped, null, null)
                : null;
        }

        // The heartbeat: autotrack's lease is short, and a follow whose target sits in the middle sends nothing for a while.
        if (await HoldAsync(runner).ConfigureAwait(false) is { } lostTo)
        {
            return lostTo;
        }

        DateTimeOffset now = _time.GetUtcNow();
        follow.Controller.Blocked = runner.Blocked;
        AutotrackDecision decision = input is Input.Box box ? follow.Target(box.Target, now) : follow.Tick(now);
        if (decision.AiEnded)
        {
            return new Input.End(FollowEnd.AiGone, null, null);
        }

        if (decision.State == FollowState.Ended)
        {
            return new Input.End(follow.Session.End, null, null);
        }

        if (input is Input.Box { Target: { Lost: false } seen } && string.Equals(seen.TrackId, follow.TrackId, StringComparison.Ordinal))
        {
            PictureBox at = follow.Box;
            Stream(cameraId, new AutotrackBoxMessage("box", follow.TrackId, follow.SubLabel ?? follow.Label, new AutotrackBoxModel(at.Left, at.Top, at.Width, at.Height), seen.Matched, DateTimeOffset.FromUnixTimeMilliseconds(seen.AtUnixMs)));
        }

        if (decision.Command is { } command && await SendAsync(runner, command, decision.Motion).ConfigureAwait(false) is { } failed)
        {
            return failed;
        }

        return decision.Retake ? await RetakeAsync(runner, now).ConfigureAwait(false) : null;
    }

    /// <summary>Renews autotrack's lease; the end as taken over when a person or a rule has the camera.</summary>
    private async Task<Input.End?> HoldAsync(Runner runner)
    {
        string cameraId = runner.Follow.CameraId;
        try
        {
            await _ptz.HoldAsync(cameraId, runner.Holder, PtzLeases.AutotrackPriority, runner.Cancel.Token).ConfigureAwait(false);
            return null;
        }
        catch (PtzProblemException problem) when (problem.Type == Problems.PtzBusy)
        {
            return new Input.End(FollowEnd.TakenOver, HolderName(cameraId), null);
        }
        catch (PtzProblemException)
        {
            return new Input.End(FollowEnd.CameraGone, null, null);
        }
    }

    /// <summary>Sends a move at autotrack's priority and then its image motion to the AI host; the end it comes to, or null.</summary>
    private async Task<Input.End?> SendAsync(Runner runner, AutotrackCommand command, PtzMotion? motion)
    {
        string cameraId = runner.Follow.CameraId;
        CancellationToken token = runner.Cancel.Token;
        try
        {
            switch (command)
            {
                case AutotrackStep step:
                    await _ptz.CenterAsync(cameraId, runner.Holder, step.X, step.Y, null, PtzLeases.AutotrackPriority, token).ConfigureAwait(false);
                    break;
                case AutotrackVelocity velocity:
                    await _ptz.MoveAsync(cameraId, runner.Holder, velocity.Pan, velocity.Tilt, 0, velocity.Timeout, PtzLeases.AutotrackPriority, token).ConfigureAwait(false);
                    break;
                default:
                    await _ptz.StopAsync(cameraId, runner.Holder, false, PtzLeases.AutotrackPriority, token).ConfigureAwait(false);
                    break;
            }
        }
        catch (PtzProblemException problem) when (problem.Type == Problems.PtzBusy)
        {
            // A person's take-over shows here as a 409 on our next command (1k): the follow ends, and the camera stays theirs.
            return new Input.End(FollowEnd.TakenOver, HolderName(cameraId), null);
        }
        catch (PtzProblemException problem)
        {
            ControlLog.AutotrackCommandFailed(_logger, cameraId, problem.Type, problem.Title);
            return new Input.End(FollowEnd.CameraGone, null, null);
        }
        catch (PtzActorDeadException)
        {
            return new Input.End(FollowEnd.CameraGone, null, null);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            // A step's script was stopped: by a person who took the camera, or by our own next command.
            if (_leases.Current(cameraId) is { } held && held.Holder != runner.Holder)
            {
                return new Input.End(FollowEnd.TakenOver, HolderName(cameraId), null);
            }

            return null;
        }

        if (motion is not null && Reached(runner, await SendMotionAsync(motion, token).ConfigureAwait(false)) is { } gone)
        {
            return gone;
        }

        // Where the camera points now, for the end of its range: a move that way would turn nothing (own motion comes from the reported position there).
        if (await _ptz.ReadPlaceAsync(cameraId, token).ConfigureAwait(false) is { } place)
        {
            runner.Blocked = AxisBlocks.At(place.Position, runner.LastPosition, place.Pan, place.Tilt, Axes(cameraId));
            runner.LastPosition = place.Position;
        }

        return null;
    }

    /// <summary>
    /// Tells the AI host the image motion of a command; its segments are checked first, since a refusal comes back as the AI host unavailable. False when the
    /// AI host could not be reached; one motion lost only leaves its tracker unshifted for a moment.
    /// </summary>
    private async Task<bool> SendMotionAsync(PtzMotion motion, CancellationToken cancellationToken)
    {
        if (motion.Segments.Any(segment => segment.ToUnixMs < segment.FromUnixMs || !float.IsFinite(segment.DxPerS) || !float.IsFinite(segment.DyPerS) || !float.IsFinite(segment.ScalePerS)))
        {
            ControlLog.AutotrackMotionNotSent(_logger, motion.CameraId, "bad segment");
            return true;
        }

        try
        {
            await _ai.SetPtzMotionAsync(motion, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (AiHostUnavailableException error)
        {
            string why = (error.InnerException ?? error).GetType().Name;
            ControlLog.AutotrackMotionNotSent(_logger, motion.CameraId, why);
            return false;
        }
    }

    /// <summary>
    /// Counts the AI host not answering a call of this follow: <see cref="AiGoneAfter"/> in a row is the AI host gone (the client reconnects its watch by itself,
    /// so a link that dropped shows here first). An answer starts the count again.
    /// </summary>
    private static Input.End? Reached(Runner runner, bool reached)
    {
        runner.Unreached = reached ? 0 : runner.Unreached + 1;
        return runner.Unreached >= AiGoneAfter ? new Input.End(FollowEnd.AiGone, null, null) : null;
    }

    /// <summary>A new pick where the lost target's path leads: a track the session takes there becomes the target. The end it comes to, or null.</summary>
    private async Task<Input.End?> RetakeAsync(Runner runner, DateTimeOffset now)
    {
        AutotrackFollow follow = runner.Follow;
        (double x, double y) = follow.RetakePoint(now);
        try
        {
            FollowReply reply = await _ai.FollowAsync(
                new FollowRequest { CameraId = follow.CameraId, X = (float)x, Y = (float)y, AtUnixMs = now.ToUnixTimeMilliseconds(), Labels = { follow.Label } },
                runner.Cancel.Token).ConfigureAwait(false);
            string before = follow.TrackId;
            if (follow.Offer(reply, _time.GetUtcNow()) && !string.Equals(before, follow.TrackId, StringComparison.Ordinal))
            {
                ControlLog.AutotrackRetook(_logger, follow.CameraId, before, follow.TrackId);
            }

            return Reached(runner, reached: true);
        }
        catch (AiHostUnavailableException)
        {
            // Tried again at the next retake, a second later; not reached twice in a row, the AI host is gone.
            return Reached(runner, reached: false);
        }
    }

    /// <summary>Ends a follow from outside its loop (Stop, a new start) and waits for its end to be done.</summary>
    private static async Task EndAsync(Runner runner, FollowEnd reason, string? by, bool quiet, AutotrackStarter? stopper = null)
    {
        runner.Quiet = quiet;

        // Kept beside the inbox, which drops its oldest input when full: an end is never dropped. A loop that ended meanwhile has ended.
        runner.RequestEnd(new Input.End(reason, by, stopper));
        await runner.Ended.Task.ConfigureAwait(false);
    }

    /// <summary>The end of a follow: the camera dealt with as the reason says, the AI host told, the end heard, logged and audited. Never throws.</summary>
    private async Task FinishAsync(Runner runner, FollowEnd reason, string? by, AutotrackStarter? stopper)
    {
        AutotrackFollow follow = runner.Follow;
        string cameraId = follow.CameraId;
        DateTimeOffset now = _time.GetUtcNow();
        follow.Session.Stop(reason, now);
        _runners.TryRemove(new KeyValuePair<string, Runner>(cameraId, runner));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30), _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, _stopping.Token);
        CancellationToken token = linked.Token;
        try
        {
            // The AI host stops shifting boxes and following the track; it may be gone already.
            await SendMotionAsync(AutotrackFollow.Cut(cameraId, now), token).ConfigureAwait(false);
            try
            {
                await _ai.FollowAsync(new FollowRequest { CameraId = cameraId, Stop = true }, token).ConfigureAwait(false);
            }
            catch (AiHostUnavailableException)
            {
                // Gone: it follows nothing.
            }

            switch (reason)
            {
                case FollowEnd.TakenOver:
                    // The camera is the person's or the rule's now: nothing is sent, and the lease is no longer ours to let go.
                    break;
                case FollowEnd.Stopped:
                    await Quietly(cameraId, () => _ptz.StopAsync(cameraId, runner.Holder, false, PtzLeases.AutotrackPriority, token)).ConfigureAwait(false);
                    _leases.Release(cameraId, runner.Holder);
                    break;
                case FollowEnd.CameraGone:
                    _leases.Release(cameraId, runner.Holder);
                    break;
                default:
                    if (reason == FollowEnd.AiGone)
                    {
                        // Nothing steers the camera any more: it stops at once, then goes back.
                        await Quietly(cameraId, () => _ptz.StopAsync(cameraId, runner.Holder, false, PtzLeases.AutotrackPriority, token)).ConfigureAwait(false);
                    }

                    await ReturnAsync(runner, token).ConfigureAwait(false);
                    _leases.Release(cameraId, runner.Holder);
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            // The box is stopping, or the return ran past its limit: autotrack's short lease lets the camera go.
        }

        string wire = Reason(reason);
        ControlLog.AutotrackEnded(_logger, cameraId, follow.TrackId, wire, follow.Session.Retakes, (long)(now - follow.Session.StartedAt).TotalSeconds);
        if (stopper is { ByPerson: true })
        {
            Audit(cameraId, stopper, $"{stopper.UserName} stopped the follow on {CameraName(cameraId)}.");
        }

        if (!runner.Quiet)
        {
            Stream(cameraId, new AutotrackEndMessage("end", wire));
        }

        Publish(new AutotrackChangeModel(cameraId, "ended", follow.TrackId, follow.SubLabel ?? follow.Label, StartedBy(follow.Starter), wire, by, now));
    }

    /// <summary>
    /// Brings the camera back to <c>autotrack.return_preset</c> at autotrack's priority, or home when it is unset or no longer a preset of the camera, renewing
    /// the lease while the script runs. A person who takes the camera meanwhile stops it.
    /// </summary>
    private async Task ReturnAsync(Runner runner, CancellationToken cancellationToken)
    {
        string cameraId = runner.Follow.CameraId;
        string? preset = _settings.Resolve(cameraId).Settings.AutotrackReturnPreset;
        using var returned = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task renewing = RenewAsync(runner, returned.Token);
        try
        {
            bool there = false;
            if (preset is not null && _store.Find(cameraId, preset) is { Missing: false })
            {
                there = await Quietly(cameraId, async () => (await _ptz.GoToPresetAsync(cameraId, runner.Holder, preset, cancellationToken).ConfigureAwait(false)).Ok).ConfigureAwait(false);
            }

            if (!there)
            {
                // Unset, or the preset is gone: home.
                await Quietly(cameraId, () => _ptz.GoHomeAsync(cameraId, runner.Holder, PtzLeases.AutotrackPriority, cancellationToken)).ConfigureAwait(false);
            }
        }
        finally
        {
            await returned.CancelAsync().ConfigureAwait(false);
            await renewing.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task RenewAsync(Runner runner, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(RenewDuringReturn, _time, cancellationToken).ConfigureAwait(false);
            try
            {
                await _ptz.HoldAsync(runner.Follow.CameraId, runner.Holder, PtzLeases.AutotrackPriority, cancellationToken).ConfigureAwait(false);
            }
            catch (PtzProblemException)
            {
                // Taken: the person's command has stopped the return.
                return;
            }
        }
    }

    /// <summary>Runs a PTZ call whose failure changes nothing for the end: logged, not thrown.</summary>
    private async Task<bool> Quietly(string cameraId, Func<Task<bool>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (Exception error) when (error is PtzProblemException or PtzActorDeadException || error is OperationCanceledException && !_stopping.IsCancellationRequested)
        {
            ControlLog.AutotrackCommandFailed(_logger, cameraId, error.GetType().Name, error is PtzProblemException problem ? problem.Title : error.Message);
            return false;
        }
    }

    private Task<bool> Quietly(string cameraId, Func<Task<PtzActionResult>> call) => Quietly(cameraId, async () => (await call().ConfigureAwait(false)).Ok);

    private PtzAxes Axes(string cameraId)
    {
        EffectiveSettings settings = _settings.Resolve(cameraId).Settings;
        return new PtzAxes(settings.PtzSwapAxes, settings.PtzInvertPan, settings.PtzInvertTilt);
    }

    /// <summary>Who holds the camera now, in words for an end: the person's name, or "a rule".</summary>
    private string? HolderName(string cameraId) => _leases.Current(cameraId)?.Holder switch
    {
        { Kind: PtzHolderKind.Session } session => _accounts?.FindUser(session.Id)?.Name,
        { Kind: PtzHolderKind.Rule } => "a rule",
        _ => null,
    };

    private string CameraName(string cameraId) => _cameras.Find(cameraId)?.Name ?? cameraId;

    private void Audit(string cameraId, AutotrackStarter person, string description)
    {
        _audit?.Write(new AuditEntry(AuditActions.PtzFollow, "done", "user", person.UserId, person.UserName, cameraId, null, description, null));
    }

    private void Publish(AutotrackChangeModel change)
    {
        Action<AutotrackChangeModel>[] listeners;
        lock (_listenersGate)
        {
            listeners = [.. _changes];
        }

        foreach (Action<AutotrackChangeModel> listener in listeners)
        {
            Safely(change.CameraId, () => listener(change));
        }
    }

    private void Stream(string cameraId, object message)
    {
        Action<object>[] listeners;
        lock (_listenersGate)
        {
            listeners = _streams.TryGetValue(cameraId, out List<Action<object>>? found) ? [.. found] : [];
        }

        foreach (Action<object> listener in listeners)
        {
            Safely(cameraId, () => listener(message));
        }
    }

    /// <summary>A listener (a socket going away meanwhile) never breaks a follow: what it throws is logged.</summary>
    private void Safely(string cameraId, Action call)
    {
        try
        {
            call();
        }
#pragma warning disable CA1031 // A socket's listener is never the follow's to stop.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.AutotrackListenerFailed(_logger, cameraId, error.GetType().Name);
        }
    }

    private static string StartedBy(AutotrackStarter starter) => starter.ByPerson ? "person" : "filter";

    /// <summary>The wire's reason of an end (the follow socket's and the events socket's <c>reason</c>).</summary>
    public static string Reason(FollowEnd end) => end switch
    {
        FollowEnd.Lost => "lost",
        FollowEnd.Timeout => "timeout",
        FollowEnd.Stopped => "stopped",
        FollowEnd.TakenOver => "taken_over",
        FollowEnd.DetectionOff => "detection_off",
        FollowEnd.AiGone => "ai_gone",
        _ => "camera_gone",
    };

    private static PtzProblemException Unavailable() => new(
        StatusCodes.Status503ServiceUnavailable,
        Problems.AutotrackUnavailable,
        "Autotrack can't run now",
        "The camera's analysis is not running, so there is nothing to follow. Try again once detection runs on it.");

    private static PtzProblemException NothingThere() => new(
        StatusCodes.Status422UnprocessableEntity,
        Problems.AutotrackNothingThere,
        "Nothing to follow there",
        "No person or vehicle is at that point of the picture. Click on one.");

    /// <summary>One follow's loop and what it keeps between inputs.</summary>
    private sealed class Runner(AutotrackFollow follow, PtzHolder holder, CancellationTokenSource cancel)
    {
        public AutotrackFollow Follow { get; } = follow;

        public PtzHolder Holder { get; } = holder;

        public CancellationTokenSource Cancel { get; } = cancel;

        public Channel<Input> Inbox { get; } = Channel.CreateBounded<Input>(new BoundedChannelOptions(InboxLength) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

        public Task? Loop { get; set; }

        public TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>The directions the camera cannot turn, from its last reported position.</summary>
        public AxisBlocks Blocked { get; set; }

        public PtzPoint? LastPosition { get; set; }

        /// <summary>How many of the follow's calls in a row the AI host left unanswered.</summary>
        public int Unreached { get; set; }

        /// <summary>The end sends nothing on the follow socket: a new start replaced it.</summary>
        public bool Quiet { get; set; }

        private Input.End? _pendingEnd;

        /// <summary>An end asked for from outside, taken before the next input; the first one asked wins.</summary>
        public Input.End? PendingEnd => Volatile.Read(ref _pendingEnd);

        public void RequestEnd(Input.End end)
        {
            Interlocked.CompareExchange(ref _pendingEnd, end, null);

            // Wakes the loop; with a full inbox the oldest input goes, never the end.
            Inbox.Writer.TryWrite(Input.Check.Instance);
        }
    }

    /// <summary>What a follow's loop is given.</summary>
    private abstract record Input
    {
        public sealed record Box(TargetBox Target) : Input;

        public sealed record Tick : Input
        {
            public static Tick Instance { get; } = new();
        }

        /// <summary>The settings or the cameras changed: detection may be off, the camera gone.</summary>
        public sealed record Check : Input
        {
            public static Check Instance { get; } = new();
        }

        /// <summary>An end from outside the loop: Stop, a new start, the AI host gone (kept on the runner, never in the inbox).</summary>
        public sealed record End(FollowEnd Reason, string? By, AutotrackStarter? Stopper) : Input;

        /// <summary>A test's mark: done once everything before it was taken.</summary>
        public sealed record Mark(TaskCompletionSource Done) : Input;
    }

    private sealed class Unsubscriber(Action dispose) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
            {
                dispose();
            }
        }
    }
}
