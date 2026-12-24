using System.Threading.Channels;

namespace Bullseye.Control.Host.Ptz;

/// <summary>A continuous move as the person asked for it: -1..1 for each axis (pan right, tilt up, zoom in are positive).</summary>
public readonly record struct PtzVelocity(double Pan, double Tilt, double Zoom)
{
    public bool IsZero => Pan == 0 && Tilt == 0 && Zoom == 0;
}

/// <summary>How long a move waited in the camera's queue (from the post to the start of its send) and how long its send to the camera took.</summary>
public readonly record struct PtzSendTiming(TimeSpan Queue, TimeSpan Send);

/// <summary>The actor of a camera has ended (its loop is gone). Whoever posted to it makes a new one and posts again; nothing posted to a dead actor is taken for done.</summary>
public sealed class PtzActorDeadException : Exception
{
    public PtzActorDeadException()
        : base("The camera's PTZ loop has ended.")
    {
    }

    public PtzActorDeadException(string message)
        : base(message)
    {
    }

    public PtzActorDeadException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>What a script of the actor may use of it: a token that a take-over cancels, and the end of the script.</summary>
public sealed class PtzScriptHandle : IDisposable
{
    private readonly TaskCompletionSource _release;

    private readonly Func<bool> _timedOut;

    private readonly Action _moved;

    private readonly Action<Task> _mayStillLand;

    internal PtzScriptHandle(CancellationTokenSource cancel, TaskCompletionSource release, CancellationToken caller, Func<bool>? timedOut = null, Action? moved = null, Action<Task>? mayStillLand = null)
    {
        _release = release;
        _timedOut = timedOut ?? (() => false);
        _moved = moved ?? (() => { });
        _mayStillLand = mayStillLand ?? (_ => { });

        // A script that ended before its caller got the handle (its limit, an end of the actor) has had its source disposed: that is a script that is over.
        CancellationToken source;
        try
        {
            source = cancel.Token;
        }
        catch (ObjectDisposedException)
        {
            source = new CancellationToken(canceled: true);
        }

        Link = CancellationTokenSource.CreateLinkedTokenSource(source, caller);
        Token = Link.Token;
    }

    private CancellationTokenSource Link { get; }

    /// <summary>Cancelled by the caller's own token and by a stop posted to the camera (a person's take-over, a sign-out, a lease that ran out), and when the script ran too long or was over before it began.</summary>
    public CancellationToken Token { get; }

    /// <summary>True when the script was cancelled because it ran past its own limit, not because a stop or a newer action took over.</summary>
    public bool TimedOut => _timedOut();

    /// <summary>
    /// The camera answered a move this script sent it (a preset, home, a click to move, a step). When the script ends, that move is the camera's last word:
    /// a stop still owed for a move before the script is not sent after it, where it would stop this move short.
    /// </summary>
    public void Moved() => _moved();

    /// <summary>
    /// A move this script gave up on (sent, not answered in time) may still land after the script's own stop; <paramref name="landing"/> completes when the
    /// camera answers it, or when it can no longer be expected. When the script ends with it still open, the camera loop stops the camera then and once more
    /// when it completes, unless the camera was moved since. A script may hand over more than one.
    /// </summary>
    public void MayStillLand(Task landing) => _mayStillLand(landing);

    public void Dispose()
    {
        _release.TrySetResult();
        Link.Dispose();
    }
}

/// <summary>
/// Everything that moves one camera, in one place. A single loop reads a queue of messages, so the camera's motion state needs no lock and no
/// generation: only the loop touches it. The state is what the camera is <i>wanted</i> to do (<c>desired</c>: stopped, or moving until some time) and
/// whether the last thing sent may have left it moving (<c>sentMoving</c>, which is true as long as that is not known to be false).
/// <para>
/// After every message and on a tick (every quarter second, while it may be moving) the loop reconciles: if the camera may be moving and it is wanted
/// stopped, or the last move's time (its timeout and a little over) has passed, it sends a stop. A stop that fails is tried again, with a pause of up to
/// a second. A move that was not answered, or failed, counts as sent: it may have landed, so it is followed by a stop (and one more, since a request given up on can still
/// arrive). A person who lets go, a client that is lost, a lease that ran out and a session that ended all come to the same thing: the camera is wanted stopped.
/// </para>
/// <para>
/// Moves that queue are coalesced to the newest, and dropped when a stop follows them; a zoom joins the pan and tilt in one velocity. A script (a centering, a preset,
/// home, the test) takes the loop for as long as it runs, but never for longer than its limit, having had the camera stopped first; a stop posted meanwhile cancels it,
/// and the camera is stopped when it ends.
/// </para>
/// <para>
/// Every send to the camera is bounded twice: by a token the camera's code is given and by a timer that does not care whether it honours it, so nothing a camera does
/// can hold the loop. The camera's session is made ready before a send, with a limit of its own (the call limit), and no send's time counts it; a move that waits for it
/// is never sent if a stop is decided meanwhile. The worst case for a lost client whose last move is in flight over an open session is the move's limit
/// (<see cref="PtzOptions.SendTimeout"/>, 3 s) and then the stop's (<see cref="PtzOptions.StopSendTimeout"/>, 2.5 s): about 5.5 s before the first stop is given up on and tried again. A message that goes wrong is failed on its own and the loop goes on. If the loop ends all the same, the actor tries one last stop, is marked dead,
/// and refuses every post with <see cref="PtzActorDeadException"/>.
/// </para>
/// </summary>
public sealed class PtzCameraActor : IDisposable, IAsyncDisposable
{
    private readonly string _cameraId;
    private readonly PtzOptions _options;
    private readonly TimeProvider _time;
    private readonly Func<string, PtzVelocity, TimeSpan, CancellationToken, Task> _sendMove;
    private readonly Func<string, CancellationToken, Task> _sendStop;
    private readonly Action<string, string> _log;
    private readonly Channel<Command> _channel = Channel.CreateUnbounded<Command>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _loop;
    private readonly Lock _scriptGate = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<ScriptCommand, byte> _pendingScripts = new();
    private int _tickQueued;
    private int _disposed;
    private int _dead;
    private ScriptCommand? _runningScript;
    private bool _mayBeMoving;
    private bool _finalStopTried;
    private PtzCameraActor? _predecessor;
    private readonly TaskCompletionSource _taken = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // The state below belongs to the loop.
    private PtzVelocity _velocity;
    private bool _wantedStopped = true;

    /// <summary>The moves sent so far (the loop's own and the scripts' that the camera answered): a late landing stops the camera only if none came since.</summary>
    private long _movesSent;
    private long _until;
    private long _epoch;
    private bool _sentMoving;
    private int _extraStops;
    private long _retryAt;
    private int _failures;
    private long _failingSince;
    private bool _alerted;
    private readonly Action<string, int>? _recovered;
    private readonly PtzStopAlerts? _alerts;
    private readonly Func<string, CancellationToken, Task>? _prepare;
    private readonly Action<string, string, TimeSpan>? _sent;

    /// <summary>Told when a run of failed stops ends because the camera answered a script's move instead (with the tries made).</summary>
    private readonly Action<string, int>? _superseded;
    private PtzVelocity _lastSent;
    private long? _lastSentAt;
    private TimeSpan _lastSentTimeout;

    /// <summary>When the send of the last move the camera took began: the camera's own timeout runs from no earlier than this.</summary>
    private long _lastSendStartedAt;

    /// <summary>The last move the camera took was a held one (sent with the held timeout).</summary>
    private bool _lastSentHeld;

    /// <summary>A turn took over from a move the camera was slow to answer, which may still land after the new one: the move after the new one is sent, not held back.</summary>
    private bool _turned;

    /// <summary>The next same move is sent to the camera whatever its refresh says (the old direction of a turn may have landed after the last send).</summary>
    private bool _refreshDue;
    private ITimer? _deadline;
    private TaskCompletionSource? _interrupt;
    private long _stopSeq;
    private long _batchStopSeq;
    private ITimer? _tick;

    /// <summary>The move being sent now, cancelled by a stop or a turn posted meanwhile (written by the loop, cancelled by any thread).</summary>
    private SendingMove? _sendingMove;

    /// <summary>When the camera was first sent a move after it was last stopped: a person's stop keeps it moving for the minimum from here. Belongs to the loop.</summary>
    private long? _runStartedAt;

    public PtzCameraActor(
        string cameraId,
        PtzOptions options,
        TimeProvider time,
        Func<string, PtzVelocity, TimeSpan, CancellationToken, Task> sendMove,
        Func<string, CancellationToken, Task> sendStop,
        Action<string, string> log,
        PtzCameraActor? predecessor = null,
        Action<string, int>? recovered = null,
        PtzStopAlerts? alerts = null,
        Func<string, CancellationToken, Task>? prepare = null,
        Action<string, string, TimeSpan>? sent = null,
        Action<string, int>? superseded = null)
    {
        _sent = sent;
        _superseded = superseded;
        _cameraId = cameraId;
        _options = options;
        _time = time;
        _sendMove = sendMove;
        _sendStop = sendStop;
        _log = log;
        _recovered = recovered;
        _alerts = alerts;
        _prepare = prepare;

        _predecessor = predecessor;
        _loop = Task.Run(RunAsync);
    }

    private long Now => _time.GetTimestamp();

    /// <summary>A point on the clock's monotonic timeline, not its wall time, so that a step of the wall clock neither shortens nor lengthens a move.</summary>
    private long After(TimeSpan span) => Now + (long)(span.TotalSeconds * _time.TimestampFrequency);

    /// <summary>True while the last thing sent to the camera may have left it moving. For tests.</summary>
    public bool MayBeMoving => Volatile.Read(ref _mayBeMoving);

    /// <summary>True once the loop has ended: nothing posted to the actor is taken any more.</summary>
    public bool IsDead => Volatile.Read(ref _dead) != 0;

    /// <summary>For tests: completes when the loop has ended.</summary>
    internal Task LoopEnded => _loop;

    /// <summary>For tests: called with the kind of each message just before the loop handles it; whatever it throws is that message's failure.</summary>
    internal Action<string>? FaultInjection { get; set; }

    // ---- what the service says to the actor

    /// <summary>
    /// A continuous move. True when it was sent, false when a newer one took its place before it went out. Throws what the send threw (the camera's refusal
    /// or silence); the camera is then stopped. <paramref name="epoch"/> is the epoch of the lease it was made under.
    /// </summary>
    public async Task<bool> MoveAsync(PtzVelocity velocity, TimeSpan timeout, long epoch, CancellationToken cancellationToken, TimeSpan? grace = null) =>
        (await MoveTimedAsync(velocity, timeout, epoch, cancellationToken, grace).ConfigureAwait(false)).Sent;

    /// <summary>
    /// The same, with how long the move waited and how long its send took (zero for a move that was not sent). <paramref name="grace"/> replaces the watchdog's
    /// grace for this move: a nudge, which is to end by itself, takes none.
    /// </summary>
    public async Task<(bool Sent, PtzSendTiming Timing)> MoveTimedAsync(PtzVelocity velocity, TimeSpan timeout, long epoch, CancellationToken cancellationToken, TimeSpan? grace = null)
    {
        var command = new MotionCommand(velocity.Pan, velocity.Tilt, velocity.Zoom, timeout, epoch, grace, Now);
        bool sent = await PostMotionAsync(command, cancellationToken).ConfigureAwait(false);
        return (sent, command.Timing);
    }

    /// <summary>A zoom alone: it sets the zoom of the velocity and leaves pan and tilt as they are. A zoom of zero ends the zoom only.</summary>
    public Task<bool> ZoomAsync(double velocity, TimeSpan timeout, long epoch, CancellationToken cancellationToken) =>
        PostMotionAsync(new MotionCommand(null, null, velocity, timeout, epoch, null, Now), cancellationToken);

    private async Task<bool> PostMotionAsync(MotionCommand command, CancellationToken cancellationToken)
    {
        // A person who takes the joystick takes over from a step, a centring or a preset travel in progress: those scripts yield to a move.
        CancelScript(onlyYielding: true);
        Post(command);
        try
        {
            // The loop picks it up at once unless a script has it: then the wait is the script wait, and then it is turned away. A loop that is only behind a
            // slow camera does not turn it away: the move is let go of (latest wins; the next one is on its way) and never answered as "someone else".
            await _taken.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            await command.Started.Task.WaitAsync(_options.ScriptWait, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            command.Abandoned = true;
            if (ScriptHolds)
            {
                throw Busy();
            }

            return false;
        }
        catch (OperationCanceledException)
        {
            // Nobody waits for it any more: it is not sent.
            command.Abandoned = true;
            throw;
        }

        return await command.Done.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Wants the camera stopped, now and for good, and has it stopped. A script that runs is cancelled. Waits until the stop has gone out; throws if it
    /// could not be sent (it is tried again all the same).
    /// </summary>
    public Task StopAsync(CancellationToken cancellationToken) => StopAsync(TimeSpan.Zero, cancellationToken);

    /// <summary>
    /// A person letting go: the same stop, but a camera that began to move less than <paramref name="minimum"/> ago moves until then, so that a tap
    /// shorter than that still makes a visible move; and a tap whose move and stop come together still sends the move.
    /// </summary>
    public Task StopAsync(TimeSpan minimum, CancellationToken cancellationToken)
    {
        var command = new StopCommand(true, minimum);
        CancelScript();
        Post(command);
        return command.Done.Task.WaitAsync(cancellationToken);
    }

    /// <summary>The same without waiting: for a sign-out, a take-over, a lease that ran out. Each camera has its own loop, so these never wait for one another.</summary>
    public void PostStop()
    {
        CancelScript();
        Post(new StopCommand(true));
    }

    /// <summary>The lease of <paramref name="epoch"/> ran out: stops the camera unless a move under a newer lease is what it is doing.</summary>
    public void PostLeaseExpired(long epoch) => Post(new LeaseExpiredCommand(epoch));

    /// <summary>
    /// Takes the loop for a script of at most <paramref name="limit"/> (the options' script limit when null). Waits up to the script wait for the one before it
    /// (the answer is then 409), and the camera has been stopped when this returns. Dispose the handle when the script is over; if it is not, the loop goes on
    /// without it after the limit.
    /// </summary>
    public async Task<PtzScriptHandle> BeginScriptAsync(CancellationToken cancellationToken, TimeSpan? limit = null, bool yieldsToMoves = false)
    {
        var command = new ScriptCommand(limit ?? _options.ScriptLimit) { YieldsToMoves = yieldsToMoves };
        if (yieldsToMoves)
        {
            // Latest wins among a person's steps, centrings and preset travels: the newer one takes over from the one that runs and the
            // ones that wait, as a move does, instead of waiting behind them and being turned away as busy.
            foreach (ScriptCommand waiting in _pendingScripts.Keys.Where(script => script.YieldsToMoves))
            {
                LetGo(waiting);
            }

            CancelScript(onlyYielding: true);
        }

        _pendingScripts.TryAdd(command, 0);
        try
        {
            Post(command);
        }
        catch (PtzActorDeadException)
        {
            _pendingScripts.TryRemove(command, out _);
            throw;
        }

        try
        {
            await _taken.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            await command.Started.Task.WaitAsync(_options.ScriptWait, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is TimeoutException or OperationCanceledException)
        {
            // Whether or not the loop had just started it: nobody holds it, so it is let go and the loop does not wait for it.
            LetGo(command);
            if (error is TimeoutException)
            {
                throw Busy();
            }

            throw;
        }

        return new PtzScriptHandle(command.Cancel, command.Release, cancellationToken, () => command.TimedOut, () => command.Moved = true, command.Landings.Enqueue);
    }

    /// <summary>For tests: completes when every message posted before it has been handled and the camera reconciled.</summary>
    internal Task WhenIdleAsync()
    {
        var command = new IdleCommand();
        Post(command);
        return command.Done.Task;
    }

    /// <summary>For tests: ends the loop as a failure of its own would.</summary>
    internal void KillLoop() => Post(new KillCommand());

    /// <summary>
    /// Cancels every script (the one that runs and the ones that wait), sends a last stop if the camera may be moving (tried again within
    /// <see cref="PtzOptions.DisposeBound"/>, including the one more that a move given up on calls for), and ends the loop. Waits for the loop to be gone, for no longer than
    /// that, however the loop ended and whatever the camera does.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            foreach (ScriptCommand script in _pendingScripts.Keys)
            {
                LetGo(script);
            }

            CancelScript();
            _ = _channel.Writer.TryWrite(new DisposeCommand());
        }

        try
        {
            await _loop.WaitAsync(_options.DisposeBound + _options.SendTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // The loop is stuck beyond what it is allowed: it is left, and marked dead.
            Volatile.Write(ref _dead, 1);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Log(error.GetType().Name);
        }
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    private void Post(Command command)
    {
        if (Volatile.Read(ref _dead) != 0 || !_channel.Writer.TryWrite(command))
        {
            throw new PtzActorDeadException();
        }

        // A person's stop for a camera that is not moving yet is the end of a tap: the tap's move, waiting for the session or the gap, is let go out first.
        bool tapEnd = command is StopCommand { Minimum.Ticks: > 0 } && !Volatile.Read(ref _mayBeMoving);
        if (tapEnd)
        {
            return;
        }

        if (command is StopCommand or DisposeCommand or LeaseExpiredCommand or ScriptCommand)
        {
            // A move that waits for the camera's session is let go of: the stop that decides it is not to wait behind a send that is no longer wanted.
            Interlocked.Increment(ref _stopSeq);
            Volatile.Read(ref _interrupt)?.TrySetResult();
        }

        if (command is StopCommand or DisposeCommand or ScriptCommand)
        {
            // Stop pre-empts: a move still waiting for a slow camera's answer is given up on, so that the stop goes out now and not after it. It may
            // still land, so the loop sends one more stop after this one.
            CancelQuietly(Volatile.Read(ref _sendingMove)?.Cancel);
        }

        if (command is MotionCommand motion && Volatile.Read(ref _sendingMove) is { } sending && Turns(sending.Velocity, motion))
        {
            // A turn pre-empts too: a person who turns the joystick is not kept waiting for a slow camera's answer to the old
            // direction. The new one goes out at once; if the old one lands after it, the page's resend of the held move (every 300 ms) puts it right.
            sending.ByMove = true;
            CancelQuietly(sending.Cancel);
        }
    }

    /// <summary>True when <paramref name="next"/> goes another way than <paramref name="sent"/> on some axis (a sign that differs, or an axis that starts or stops); a change of speed alone is no turn.</summary>
    private static bool Turns(PtzVelocity sent, MotionCommand next)
    {
        static bool Differ(double a, double b) => Math.Sign(a) != Math.Sign(b);
        return Differ(sent.Zoom, next.Zoom) || (next.Pan is { } pan && next.Tilt is { } tilt && (Differ(sent.Pan, pan) || Differ(sent.Tilt, tilt)));
    }

    /// <summary>A move being sent now: its cancellation (by a stop or a turn posted meanwhile), what it asks for, and whether a turn cancelled it.</summary>
    private sealed class SendingMove(CancellationTokenSource cancel, PtzVelocity velocity)
    {
        public CancellationTokenSource Cancel { get; } = cancel;

        public PtzVelocity Velocity { get; } = velocity;

        public volatile bool ByMove;
    }

    /// <summary>True while a script that does not yield to moves runs or waits: a move that is not taken in time is then turned away as busy.</summary>
    private bool ScriptHolds
    {
        get
        {
            lock (_scriptGate)
            {
                if (_runningScript is { YieldsToMoves: false })
                {
                    return true;
                }
            }

            return _pendingScripts.Keys.Any(script => !script.YieldsToMoves && !script.Abandoned);
        }
    }

    /// <summary>
    /// Waits until the camera's session is ready, which is not part of any send's time: opening it has a limit of its own. A move that waits (<paramref name="interruptible"/>)
    /// is let go of when a stop, a lease's end or a script is posted meanwhile; it is then never sent. Returns false in that case. Throws what the opening threw.
    /// </summary>
    private async Task<bool> WaitReadyAsync(bool interruptible, CancellationToken outer)
    {
        if (_prepare is null)
        {
            return true;
        }

        var interrupt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (interruptible)
        {
            Volatile.Write(ref _interrupt, interrupt);
            if (Interlocked.Read(ref _stopSeq) != _batchStopSeq)
            {
                interrupt.TrySetResult();
            }
        }

        try
        {
            Task ready = _prepare(_cameraId, CancellationToken.None);
            Task first = await Task.WhenAny(ready, interrupt.Task).WaitAsync(outer).ConfigureAwait(false);
            if (ReferenceEquals(first, ready))
            {
                await ready.ConfigureAwait(false);
                return true;
            }

            _ = ready.ContinueWith(static task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return false;
        }
        finally
        {
            Volatile.Write(ref _interrupt, null);
        }
    }

    private void CancelScript(bool onlyYielding = false)
    {
        ScriptCommand? script;
        lock (_scriptGate)
        {
            script = _runningScript;
        }

        if (onlyYielding && script is { YieldsToMoves: false })
        {
            return;
        }

        // The token's callbacks run in Cancel: not under the lock.
        if (script is not null)
        {
            CancelQuietly(script.Cancel);
        }
    }

    /// <summary>
    /// Gives a script up from outside the loop: it is told first (its token), and only then does the loop go on without it. The other way round the loop
    /// could end the script as one that finished by itself, and dispose of its token, before it was told: its holder would then never hear that it was
    /// taken over, and would go on calling the camera next to the newer script.
    /// </summary>
    private static void LetGo(ScriptCommand script)
    {
        script.Abandoned = true;
        CancelQuietly(script.Cancel);
        script.Release.TrySetResult();
    }

    private static void CancelQuietly(CancellationTokenSource? source)
    {
        try
        {
            source?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It ended as this was called.
        }
    }

    /// <summary>Another action of the box runs on the camera (a preset being saved, the test). <c>heldBy</c> is <c>action</c>: no person and no rule holds it.</summary>
    private static PtzProblemException Busy() => new(
        StatusCodes.Status409Conflict,
        Api.Problems.PtzBusy,
        "Another PTZ action is running on this camera",
        "Wait for it to finish, then try again.",
        new Dictionary<string, object?> { ["heldBy"] = "action", ["retryAfterSeconds"] = 3 });

    private void Log(string kind)
    {
        try
        {
            _log(_cameraId, kind);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // A logger that fails must not end the loop.
        }
    }

    // ---- the loop

    private async Task RunAsync()
    {
        ChannelReader<Command> reader = _channel.Reader;
        try
        {
            if (_predecessor is { } before)
            {
                _predecessor = null;
                await TakeOverAsync(before).ConfigureAwait(false);
            }

            _taken.TrySetResult();

            if (_sentMoving)
            {
                await ReconcileAsync().ConfigureAwait(false);
            }

            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                var batch = new List<Command>();
                _batchStopSeq = Interlocked.Read(ref _stopSeq);
                while (reader.TryRead(out Command? next))
                {
                    batch.Add(next);
                }

                if (await ProcessBatchAsync(batch).ConfigureAwait(false))
                {
                    return;
                }
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // Nothing a message does ends the loop (each is failed on its own); this is for what is not a message.
            Log(error.GetType().Name);
        }
        catch (OperationCanceledException)
        {
            Log("loop-cancelled");
        }
        finally
        {
            Volatile.Write(ref _dead, 1);
            _taken.TrySetResult();
            _channel.Writer.TryComplete();
            while (_channel.Reader.TryRead(out Command? left))
            {
                left.Fail(new PtzActorDeadException());
            }

            StopTick();

            // However it ended, the camera is not left moving if it can be helped (unless a disposal has just tried).
            if (!_finalStopTried)
            {
                try
                {
                    await FinalStopAsync(_options.SendTimeout).ConfigureAwait(false);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    Log(error.GetType().Name);
                }
            }
        }
    }

    /// <summary>
    /// One writer at a time: this actor does not touch the camera until the loop of the one before it is gone (for no longer than
    /// <see cref="PtzOptions.HandoverBound"/>; whatever is posted meanwhile waits in the channel). That one may have left the camera moving, or may still be
    /// sending: either way this one starts by stopping it.
    /// </summary>
    private async Task TakeOverAsync(PtzCameraActor before)
    {
        bool ended = true;
        try
        {
            await before.LoopEnded.WaitAsync(_options.HandoverBound).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            ended = false;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Log(error.GetType().Name);
        }

        if (ended)
        {
            // A run of failed stops goes on across the hand-over: the one line was logged, and the minute of the alert is counted from the first failure.
            (_failures, _failingSince, _alerted) = before.FailureRun;
        }

        if (!ended || before.MayBeMoving)
        {
            MarkMoving(true);
        }
    }

    /// <summary>The run of failed stops this actor is in, for the actor that takes over. Read only after the loop has ended.</summary>
    private (int Failures, long Since, bool Alerted) FailureRun => (_failures, _failingSince, _alerted);

    /// <summary>The camera is no longer driven (disposal): a run of failed stops ends with one line, and its alert goes.</summary>
    private void EndRun()
    {
        if (_failures > 0)
        {
            Log(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"stop-not-sent-after-{_failures}-tries"));
            _failures = 0;
        }

        if (_alerted)
        {
            _alerted = false;
            _alerts?.Clear(_cameraId);
        }
    }

    /// <returns>True when the loop is to end.</returns>
    private async Task<bool> ProcessBatchAsync(List<Command> batch)
    {
        // A stop that follows makes the moves before it pointless, except a tap's: a person's stop (one with a minimum) that comes with the move of a camera at rest
        // lets that move go out first, and then ends it no sooner than the minimum.
        int lastStop = batch.FindLastIndex(command => command is StopCommand or DisposeCommand);
        int tap = lastStop > 0 && batch[lastStop] is StopCommand { Minimum.Ticks: > 0 } && !_sentMoving
            ? batch.FindLastIndex(lastStop - 1, command => command is MotionCommand { Abandoned: false, Pan: not null })
            : -1;
        var motions = new List<MotionCommand>();
        var idles = new List<IdleCommand>();
        bool end = false;
        int index = 0;
        for (; index < batch.Count && !end; index++)
        {
            int i = index;
            Command command = batch[i];
            try
            {
                FaultInjection?.Invoke(command.GetType().Name);
                if (command is MotionCommand motion)
                {
                    motion.Started.TrySetResult();
                    if (motion.Abandoned || (i < lastStop && i != tap))
                    {
                        motion.Done.TrySetResult(false);
                    }
                    else
                    {
                        Apply(motion);
                        motions.Add(motion);
                    }

                    continue;
                }

                await FlushAsync(motions).ConfigureAwait(false);
                if (command is IdleCommand idle)
                {
                    idles.Add(idle);
                }
                else
                {
                    end = await HandleAsync(command).ConfigureAwait(false);
                }
            }
            catch (Exception error)
            {
                // The message that went wrong is failed; the rest of the batch and the loop go on.
                if (command is TickCommand)
                {
                    Interlocked.Exchange(ref _tickQueued, 0);
                }

                command.Fail(error);
                Log(error.GetType().Name);
            }
        }

        // The loop is ending: what had been read and was not reached is told so, as what was left in the queue is.
        for (int left = index; left < batch.Count; left++)
        {
            batch[left].Fail(new PtzActorDeadException());
        }

        try
        {
            await FlushAsync(motions).ConfigureAwait(false);
            if (!end)
            {
                await ReconcileAsync().ConfigureAwait(false);
            }
        }
        catch (Exception error)
        {
            foreach (MotionCommand motion in motions)
            {
                motion.Fail(error);
            }

            Log(error.GetType().Name);
        }

        foreach (IdleCommand idle in idles)
        {
            idle.Done.TrySetResult();
        }

        return end;
    }

    /// <summary>When the camera is wanted stopped if nothing newer comes: the move's time and the watchdog's grace (or the move's own), counted from now.</summary>
    private long DeadlineOf(MotionCommand command) => After(command.Timeout + (command.Grace ?? _options.WatchdogGrace));

    /// <summary>Applies one move or zoom to what is wanted.</summary>
    private void Apply(MotionCommand command)
    {
        long deadline = DeadlineOf(command);
        if (command.Pan is { } pan && command.Tilt is { } tilt)
        {
            _velocity = new PtzVelocity(pan, tilt, command.Zoom);
            _until = deadline;
        }
        else
        {
            _velocity = _velocity with { Zoom = command.Zoom };
            if (command.Zoom != 0 && deadline > _until)
            {
                _until = deadline;
            }
        }

        _epoch = command.Epoch;
        _wantedStopped = _velocity.IsZero;
    }

    /// <summary>Sends what is wanted once for all the moves that queued: the newest. The others are answered as superseded.</summary>
    private async Task FlushAsync(List<MotionCommand> motions)
    {
        if (motions.Count == 0)
        {
            return;
        }

        MotionCommand newest = motions[^1];
        for (int i = 0; i < motions.Count - 1; i++)
        {
            motions[i].Done.TrySetResult(false);
        }

        motions.Clear();
        if (_wantedStopped)
        {
            // A zoom let go with nothing else moving: the stop that follows is the answer.
            newest.Done.TrySetResult(true);
            return;
        }

        long started = _time.GetTimestamp();

        // The same move again within the minimum interval (a held control resending) is not sent: the camera has it, and what it came for is a longer time,
        // which the watchdog below keeps. A move that differs is not held back by more than the short gap that keeps a flood of changes from reaching the camera.
        // A held move the camera already has is not sent again until its refresh is due (counted from the start of its send, which is no later than the camera's
        // own timeout began): the page's resends only keep the watchdog alive, and the camera moves on its long timeout without a gap.
        if (_lastSentAt is { } lastSentAt && _sentMoving)
        {
            TimeSpan since = _time.GetElapsedTime(lastSentAt, started);
            bool heldGoingOn = newest.Held && _lastSentHeld && !_refreshDue && _time.GetElapsedTime(_lastSendStartedAt, started) < _options.HeldRefresh;
            // Never after a turn the camera was slow to answer (PR 246): the old move may land after this one, so what it was last told is sent again.
            if (_velocity == _lastSent && !_turned && (heldGoingOn || (newest.Timeout <= _lastSentTimeout && since < _options.MinInterval)))
            {
                _until = Math.Max(_until, DeadlineOf(newest));
                ArmDeadline();
                newest.Done.TrySetResult(true);
                return;
            }

            TimeSpan gap = _options.DirectionGap - since;
            if (_velocity != _lastSent && gap > TimeSpan.Zero)
            {
                await Task.Delay(gap, _time).ConfigureAwait(false);

                // A stop, a lease's end or a script posted meanwhile decides it: this move is not sent.
                if (Interlocked.Read(ref _stopSeq) != _batchStopSeq || _wantedStopped)
                {
                    newest.Done.TrySetResult(false);
                    return;
                }
            }
        }

        // The session first, which no send's time counts: a stop decided meanwhile lets this move go unsent.
        try
        {
            if (!await WaitReadyAsync(interruptible: true, CancellationToken.None).ConfigureAwait(false))
            {
                newest.Done.TrySetResult(false);
                return;
            }
        }
        catch (Exception error)
        {
            _wantedStopped = true;
            newest.Done.TrySetException(error);
            return;
        }

        // The refresh of a held move the camera already has: if it goes unanswered, the camera still has the move before it.
        bool refresh = _sentMoving && _lastSentHeld && newest.Held && _velocity == _lastSent;

        // It may land whether or not the answer comes.
        if (!_sentMoving)
        {
            _runStartedAt = _time.GetTimestamp();
        }

        MarkMoving(true);
        _movesSent++;
        long sendStarted = _time.GetTimestamp();
        PtzVelocity sending = _velocity;
        TimeSpan cameraTimeout = newest.Held && newest.Timeout < _options.HeldCameraTimeout ? _options.HeldCameraTimeout : newest.Timeout;
        using var preempt = new CancellationTokenSource();
        var current = new SendingMove(preempt, sending);
        Volatile.Write(ref _sendingMove, current);
        if (Interlocked.Read(ref _stopSeq) != _batchStopSeq)
        {
            // A stop was posted while this was being decided: it is not to wait for this move's answer either.
            preempt.Cancel();
        }

        try
        {
            await SendBoundedAsync(token => _sendMove(_cameraId, sending, cameraTimeout, token), _options.SendTimeout, preempt.Token).ConfigureAwait(false);
            TimeSpan send = _time.GetElapsedTime(sendStarted);
            newest.Timing = new PtzSendTiming(_time.GetElapsedTime(newest.Created, sendStarted), send);
            ReportSent("move", send);

            // The camera has it now, and its own timeout runs from here: the watchdog counts from the answer, not from the start of a send that may have taken seconds.
            _lastSent = sending;
            _lastSentAt = _time.GetTimestamp();
            _lastSentTimeout = newest.Timeout;
            _lastSendStartedAt = sendStarted;
            _lastSentHeld = newest.Held;

            // After a turn, the page's next resend puts the camera right if the old direction landed late (latest wins): it is sent, not held back.
            _refreshDue = _turned;
            _turned = false;
            if (!_wantedStopped)
            {
                _until = Math.Max(_until, DeadlineOf(newest));
                ArmDeadline();
            }

            newest.Done.TrySetResult(true);
        }
        catch (Exception error) when (preempt.IsCancellationRequested && error is OperationCanceledException or TimeoutException)
        {
            // A stop or a turn took its place while the camera was slow to answer: the move is superseded, not failed. After a stop, the stop is sent
            // twice, since the move can still arrive after the first; after a turn, the newer move goes out next, and the camera may still be moving.
            if (!current.ByMove || Interlocked.Read(ref _stopSeq) != _batchStopSeq)
            {
                _extraStops = 1;
            }
            else
            {
                _turned = true;

                // The camera may still be told the old move after this one, and what it was last told is not what it has: the next move is sent, and the
                // resend after it too.
                _refreshDue = true;
            }

            newest.Done.TrySetResult(false);
        }
        catch (Exception error) when (refresh && error is OperationCanceledException or TimeoutException)
        {
            // A refresh the camera was slow to answer (a Dahua's spikes of several seconds): the hold goes on, since the camera still has the move before it for the
            // rest of its long timeout, and the next resend of the page tries the refresh again. The stop at the end is sent twice, since this one can still arrive.
            _extraStops = 1;

            // The camera's timeout runs from the move before it, so the very next resend is sent, never held back as one the camera has (PR 246).
            _refreshDue = true;
            if (!_wantedStopped)
            {
                _until = Math.Max(_until, DeadlineOf(newest));
                ArmDeadline();
            }

            newest.Done.TrySetResult(true);
        }
        catch (Exception error)
        {
            // Refused, unanswered or given up on: the person is told, and the camera is stopped (twice if it was not answered, since the request can still arrive).
            _wantedStopped = true;
            if (error is OperationCanceledException or TimeoutException)
            {
                _extraStops = 1;
            }

            newest.Done.TrySetException(error);
        }
        finally
        {
            Volatile.Write(ref _sendingMove, null);
        }
    }

    /// <summary>
    /// Wakes the loop when the move's time is up, so that a short move (a nudge) ends when it should and not at the next quarter second. A move whose time is
    /// longer than a tick is left to the ticks until the last one before it is up, which arms this then.
    /// </summary>
    private void ArmDeadline()
    {
        TimeSpan wait = TimeSpan.FromSeconds(Math.Max(0, (_until - Now) / (double)_time.TimestampFrequency)) + TimeSpan.FromMilliseconds(1);
        // The 1 ms above is a margin for the comparison with the deadline, not part of the length: a 250 ms nudge is a short move.
        if (wait - TimeSpan.FromMilliseconds(1) > _options.TickInterval)
        {
            return;
        }

        if (_deadline is null)
        {
            _deadline = _time.CreateTimer(_ => PostTick(), null, wait, Timeout.InfiniteTimeSpan);
        }
        else
        {
            _deadline.Change(wait, Timeout.InfiniteTimeSpan);
        }
    }

    private void ReportSent(string kind, TimeSpan took)
    {
        try
        {
            _sent?.Invoke(_cameraId, kind, took);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // A logger that fails must not end the loop.
        }
    }

    /// <summary>
    /// One send to the camera, bounded by the send timeout whether or not the camera's code honours the token it is given. A send that is given up on
    /// is cancelled, and whatever it ends with later is not looked at. Throws <see cref="TimeoutException"/> then.
    /// </summary>
    private async Task SendBoundedAsync(Func<CancellationToken, Task> send, TimeSpan limit, CancellationToken outer)
    {
        using var cancel = new CancellationTokenSource();
        Task sending = send(cancel.Token);
        try
        {
            await sending.WaitAsync(limit, _time, outer).ConfigureAwait(false);
        }
        catch (Exception error) when (error is TimeoutException or OperationCanceledException)
        {
            CancelQuietly(cancel);
            _ = sending.ContinueWith(static task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }

    /// <returns>True when the loop is to end.</returns>
    private async Task<bool> HandleAsync(Command command)
    {
        switch (command)
        {
            case StopCommand stop:
                if (stop.Minimum > TimeSpan.Zero && _sentMoving && _runStartedAt is { } began)
                {
                    // A tap: the camera moves for the minimum, counted from the first send, before it is stopped.
                    TimeSpan left = stop.Minimum - _time.GetElapsedTime(began);
                    if (left > TimeSpan.Zero)
                    {
                        await Task.Delay(left, _time).ConfigureAwait(false);
                    }
                }

                _wantedStopped = true;
                _velocity = default;
                if (stop.Force)
                {
                    MarkMoving(true);
                    _retryAt = default;
                }

                Exception? failure = await ReconcileAsync().ConfigureAwait(false);
                if (failure is null)
                {
                    stop.Done.TrySetResult();
                }
                else
                {
                    stop.Done.TrySetException(failure);
                }

                return false;

            case LeaseExpiredCommand expired:
                if (expired.Epoch >= _epoch)
                {
                    _wantedStopped = true;
                    _velocity = default;
                }

                await ReconcileAsync().ConfigureAwait(false);
                return false;

            case TickCommand:
                Interlocked.Exchange(ref _tickQueued, 0);
                await ReconcileAsync().ConfigureAwait(false);
                return false;

            case ScriptCommand script:
                await RunScriptAsync(script).ConfigureAwait(false);
                return false;

            case DisposeCommand dispose:
                Volatile.Write(ref _dead, 1);
                try
                {
                    await FinalStopAsync(_options.DisposeBound).ConfigureAwait(false);
                }
                finally
                {
                    EndRun();
                    dispose.Done.TrySetResult();
                }

                return true;

            case KillCommand:
                return true;

            case LandedCommand landed:
                if (landed.Since == _movesSent)
                {
                    // The move a script gave up on landed, and nothing moved the camera since: one more stop.
                    _wantedStopped = true;
                    _velocity = default;
                    _retryAt = default;
                    MarkMoving(true);
                    await ReconcileAsync().ConfigureAwait(false);
                }

                return false;

            default:
                return false;
        }
    }

    private async Task RunScriptAsync(ScriptCommand script)
    {
        if (script.Abandoned)
        {
            _pendingScripts.TryRemove(script, out _);
            script.Started.TrySetResult();
            return;
        }

        // The camera is stopped before a script moves it, whatever was moving it.
        _wantedStopped = true;
        _velocity = default;
        await ReconcileAsync().ConfigureAwait(false);
        lock (_scriptGate)
        {
            _runningScript = script;
        }

        script.Started.TrySetResult();
        try
        {
            await script.Release.Task.WaitAsync(script.Limit, _time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // It ran too long (or its holder forgot it): it is cancelled and the loop goes on without it. Its holder is told it timed out, not that it was taken over.
            script.TimedOut = !script.Cancel.IsCancellationRequested;
            CancelQuietly(script.Cancel);
            Log("script-limit");
        }

        lock (_scriptGate)
        {
            _runningScript = null;
        }

        _pendingScripts.TryRemove(script, out _);
        if (script.Moved)
        {
            _movesSent++;
        }

        Task[] landings = [.. script.Landings];
        if (landings.Length > 0)
        {
            // A move the script gave up on may still land after the script's own stop (a camera that takes a pulse seconds late, 2026-11-16): the camera is
            // stopped now, and once more when that move is over, unless something moved it since. One over already may have landed after the script's stop too.
            MarkMoving(true);
            _wantedStopped = true;
            _velocity = default;
            _retryAt = default;
            long since = _movesSent;
            foreach (Task landing in landings)
            {
                _ = landing.ContinueWith(
                    _ =>
                    {
                        try
                        {
                            Post(new LandedCommand(since));
                        }
                        catch (PtzActorDeadException)
                        {
                            // The actor is gone; its last stop was sent on the way out.
                        }
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
        else if (script.Cancel.IsCancellationRequested)
        {
            // Given up on while it moved the camera: it may still be moving.
            MarkMoving(true);
            _wantedStopped = true;
            _retryAt = default;
        }
        else if (script.Moved && _sentMoving)
        {
            // The camera answered the script's own move (a preset travel, a step), which took the place of the move before it: a stop still owed for that
            // one (one more after a move given up on, or one that failed and waits to be tried again) would now stop the script's move short of where it
            // was sent. It is not sent; the camera answered, so a run of failed stops is over too.
            _wantedStopped = true;
            _velocity = default;
            _extraStops = 0;
            _retryAt = default;
            _lastSentAt = null;
            if (_failures > 0)
            {
                // The run of failed stops was logged when it began; this line ends it.
                int tries = _failures;
                _failures = 0;
                try
                {
                    _superseded?.Invoke(_cameraId, tries);
                }
                catch (Exception callback) when (callback is not OperationCanceledException)
                {
                    // A logger that fails must not end the loop.
                }
            }

            if (_alerted)
            {
                _alerted = false;
                _alerts?.Clear(_cameraId);
            }

            MarkMoving(false);
            StopTick();
        }

        script.Cancel.Dispose();
    }

    /// <summary>
    /// If the camera may be moving and is wanted stopped, or the last move's time has passed, sends a stop. Returns what the send threw, if it did.
    /// </summary>
    private async Task<Exception?> ReconcileAsync(CancellationToken outer = default)
    {
        if (!_sentMoving)
        {
            StopTick();
            return null;
        }

        long now = Now;
        if (!_wantedStopped && now <= _until)
        {
            // The last tick before a timed move's time is up wakes the loop at that time (the PTZ timeout brief, 2026-10-29): a tap longer than a tick is stopped
            // at its length, not at the next tick up to a quarter second later. The camera was told a timeout rounded up to whole seconds, so this stop is
            // what ends the move.
            if (!_lastSentHeld)
            {
                ArmDeadline();
            }

            return null;
        }

        if (now < _retryAt)
        {
            return new TimeoutException("The stop is being tried again shortly.");
        }

        try
        {
            await WaitReadyAsync(interruptible: false, outer).ConfigureAwait(false);
            long stopStarted = _time.GetTimestamp();
            await SendBoundedAsync(token => _sendStop(_cameraId, token), _options.StopSendTimeout, outer).ConfigureAwait(false);
            ReportSent("stop", _time.GetElapsedTime(stopStarted));
            _lastSentAt = null;
            if (_failures > 0)
            {
                int tries = _failures + 1;
                _failures = 0;
                if (_alerted)
                {
                    _alerted = false;
                    _alerts?.Clear(_cameraId);
                }

                try
                {
                    _recovered?.Invoke(_cameraId, tries);
                }
                catch (Exception callback) when (callback is not OperationCanceledException)
                {
                    // A logger that fails must not end the loop.
                }
            }

            _wantedStopped = true;
            _velocity = default;
            if (_extraStops > 0)
            {
                // A move given up on can still arrive after this stop: one more, a tick later.
                _extraStops--;
                _retryAt = After(_options.TickInterval);
            }
            else
            {
                MarkMoving(false);
                StopTick();
            }

            return null;
        }
        catch (Exception error)
        {
            _failures++;
            if (_failures == 1)
            {
                _failingSince = Now;
            }

            TimeSpan back = TimeSpan.FromMilliseconds(Math.Min(_options.StopBackoffMax.TotalMilliseconds, _options.TickInterval.TotalMilliseconds * Math.Pow(2, Math.Min(_failures - 1, 10))));
            _retryAt = After(back);
            if (_failures == 1)
            {
                // One line for the whole run of failures; the count comes with the line that says it ended.
                string kind = error is PtzProblemException problem ? problem.Type : error.GetType().Name;
                Log(kind);
            }

            if (!_alerted && !outer.IsCancellationRequested && _time.GetElapsedTime(_failingSince) >= _options.StopAlertAfter)
            {
                _alerted = true;
                _alerts?.Raise(_cameraId, _time.GetUtcNow() - _time.GetElapsedTime(_failingSince));
            }

            return error;
        }
    }

    /// <summary>
    /// A last stop, tried again for as long as <paramref name="bound"/> (on the wall clock: this is a shutdown) while the camera may be moving, with the
    /// one more that a move given up on calls for.
    /// </summary>
    private async Task FinalStopAsync(TimeSpan bound)
    {
        _finalStopTried = true;
        _wantedStopped = true;
        _velocity = default;
        using var overall = new CancellationTokenSource(bound);
        while (_sentMoving && !overall.IsCancellationRequested)
        {
            _retryAt = default;
            await ReconcileAsync(overall.Token).ConfigureAwait(false);
            if (!_sentMoving)
            {
                break;
            }

            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(50, _options.TickInterval.TotalMilliseconds)), overall.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void MarkMoving(bool moving)
    {
        if (!moving)
        {
            _runStartedAt = null;
        }

        _sentMoving = moving;
        Volatile.Write(ref _mayBeMoving, moving);
        if (moving)
        {
            _tick ??= _time.CreateTimer(_ => PostTick(), null, _options.TickInterval, _options.TickInterval);
        }
    }

    private void StopTick()
    {
        _deadline?.Dispose();
        _deadline = null;
        _tick?.Dispose();
        _tick = null;
    }

    private void PostTick()
    {
        if (Interlocked.Exchange(ref _tickQueued, 1) == 0)
        {
            try
            {
                Post(new TickCommand());
            }
            catch (PtzActorDeadException)
            {
                // The loop is gone; so is the need.
            }
        }
    }

    // ---- the messages

    private abstract class Command
    {
        /// <summary>The message cannot be handled (the actor is gone, or handling it threw): whoever waits for it is told.</summary>
        public virtual void Fail(Exception error)
        {
        }
    }

    private sealed class MotionCommand(double? pan, double? tilt, double zoom, TimeSpan timeout, long epoch, TimeSpan? grace, long created) : Command
    {
        public TimeSpan? Grace { get; } = grace;

        /// <summary>
        /// A move a person holds (no grace of its own; a pulse such as a nudge has one): the page resends it to keep the box's watchdog alive, and the camera is sent it
        /// with <see cref="PtzOptions.HeldCameraTimeout"/>, refreshed every <see cref="PtzOptions.HeldRefresh"/>, so that it moves without a break until the stop.
        /// </summary>
        public bool Held => Grace is null;

        /// <summary>The clock's timestamp when the move was posted.</summary>
        public long Created { get; } = created;

        public PtzSendTiming Timing { get; set; }

        public double? Pan { get; } = pan;

        public double? Tilt { get; } = tilt;

        public double Zoom { get; } = zoom;

        public TimeSpan Timeout { get; } = timeout;

        public long Epoch { get; } = epoch;

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<bool> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public volatile bool Abandoned;

        public override void Fail(Exception error)
        {
            Started.TrySetException(error);
            Done.TrySetException(error);
        }
    }

    private sealed class StopCommand(bool force, TimeSpan minimum = default) : Command
    {
        public bool Force { get; } = force;

        /// <summary>A person's stop: the camera is not stopped sooner than this after it began to move.</summary>
        public TimeSpan Minimum { get; } = minimum;

        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override void Fail(Exception error) => Done.TrySetException(error);
    }

    private sealed class LeaseExpiredCommand(long epoch) : Command
    {
        public long Epoch { get; } = epoch;
    }

    private sealed class TickCommand : Command;

    private sealed class KillCommand : Command;

    /// <summary>A move a script gave up on was answered at last; <see cref="Since"/> is the count of moves when the script ended.</summary>
    private sealed class LandedCommand(long since) : Command
    {
        public long Since { get; } = since;
    }

    private sealed class IdleCommand : Command
    {
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override void Fail(Exception error) => Done.TrySetResult();
    }

    private sealed class DisposeCommand : Command
    {
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override void Fail(Exception error) => Done.TrySetResult();
    }

    private sealed class ScriptCommand(TimeSpan limit) : Command
    {
        public TimeSpan Limit { get; } = limit;

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationTokenSource Cancel { get; } = new();

        /// <summary>A step, a centring or a preset travel: a person's move cancels it (and the camera is stopped) instead of waiting for it.</summary>
        public bool YieldsToMoves { get; init; }

        public volatile bool Abandoned;

        /// <summary>Cancelled by its own limit rather than by a stop or a take-over.</summary>
        public volatile bool TimedOut;

        /// <summary>The camera answered a move the script sent it (<see cref="PtzScriptHandle.Moved"/>).</summary>
        public volatile bool Moved;

        /// <summary>The moves the script gave up on that may still land (<see cref="PtzScriptHandle.MayStillLand"/>).</summary>
        public System.Collections.Concurrent.ConcurrentQueue<Task> Landings { get; } = new();

        public override void Fail(Exception error) => Started.TrySetException(error);
    }
}
