using System.Threading.Channels;

namespace Bullseye.Control.Host.Ptz;

/// <summary>A continuous move as the person asked for it: -1..1 for each axis (pan right, tilt up, zoom in are positive).</summary>
public readonly record struct PtzVelocity(double Pan, double Tilt, double Zoom)
{
    public bool IsZero => Pan == 0 && Tilt == 0 && Zoom == 0;
}

/// <summary>What a script of the actor may use of it: a token that a take-over cancels, and the end of the script.</summary>
public sealed class PtzScriptHandle : IDisposable
{
    private readonly TaskCompletionSource _release;

    internal PtzScriptHandle(CancellationTokenSource cancel, TaskCompletionSource release, CancellationToken caller)
    {
        Cancel = cancel;
        _release = release;
        Link = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token, caller);
    }

    internal CancellationTokenSource Cancel { get; }

    private CancellationTokenSource Link { get; }

    /// <summary>Cancelled by the caller's own token and by a stop posted to the camera (a person's take-over, a sign-out, a lease that ran out).</summary>
    public CancellationToken Token => Link.Token;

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
/// Moves that queue are coalesced to the newest; a zoom joins the pan and tilt in one velocity. A script (a centering, a preset, home, the test) takes the loop
/// for as long as it runs, having had the camera stopped first; a stop posted meanwhile cancels it, and the camera is stopped when it ends.
/// </para>
/// </summary>
public sealed class PtzCameraActor : IDisposable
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
    private int _tickQueued;
    private int _disposed;
    private ScriptCommand? _runningScript;

    // The state below belongs to the loop.
    private PtzVelocity _velocity;
    private bool _wantedStopped = true;
    private DateTimeOffset _until;
    private long _epoch;
    private bool _sentMoving;
    private int _extraStops;
    private DateTimeOffset _retryAt;
    private int _failures;
    private ITimer? _tick;

    public PtzCameraActor(
        string cameraId,
        PtzOptions options,
        TimeProvider time,
        Func<string, PtzVelocity, TimeSpan, CancellationToken, Task> sendMove,
        Func<string, CancellationToken, Task> sendStop,
        Action<string, string> log)
    {
        _cameraId = cameraId;
        _options = options;
        _time = time;
        _sendMove = sendMove;
        _sendStop = sendStop;
        _log = log;
        _loop = Task.Run(RunAsync);
    }

    /// <summary>True while the last thing sent to the camera may have left it moving. For tests.</summary>
    public bool MayBeMoving => Volatile.Read(ref _mayBeMoving);

    private bool _mayBeMoving;

    // ---- what the service says to the actor

    /// <summary>
    /// A continuous move. True when it was sent, false when a newer one took its place before it went out. Throws what the send threw (the camera's refusal
    /// or silence); the camera is then stopped. <paramref name="epoch"/> is the epoch of the lease it was made under.
    /// </summary>
    public Task<bool> MoveAsync(PtzVelocity velocity, TimeSpan timeout, long epoch, CancellationToken cancellationToken) =>
        PostMotionAsync(new MotionCommand(velocity.Pan, velocity.Tilt, velocity.Zoom, timeout, epoch), cancellationToken);

    /// <summary>A zoom alone: it sets the zoom of the velocity and leaves pan and tilt as they are. A zoom of zero ends the zoom only.</summary>
    public Task<bool> ZoomAsync(double velocity, TimeSpan timeout, long epoch, CancellationToken cancellationToken) =>
        PostMotionAsync(new MotionCommand(null, null, velocity, timeout, epoch), cancellationToken);

    private async Task<bool> PostMotionAsync(MotionCommand command, CancellationToken cancellationToken)
    {
        Post(command);
        try
        {
            // The loop picks it up at once unless a script has it: then the wait is the script wait, and then it is turned away.
            await command.Started.Task.WaitAsync(_options.ScriptWait, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            command.Abandoned = true;
            throw Busy();
        }

        return await command.Done.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Wants the camera stopped, now and for good, and has it stopped. A script that runs is cancelled. Waits until the stop has gone out; throws if it
    /// could not be sent (it is tried again all the same).
    /// </summary>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        var command = new StopCommand(true);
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
    /// Takes the loop for a script. Waits up to the script wait for the one before it (the answer is then 409), and the camera has been stopped when this returns.
    /// Dispose the handle when the script is over.
    /// </summary>
    public async Task<PtzScriptHandle> BeginScriptAsync(CancellationToken cancellationToken)
    {
        var command = new ScriptCommand();
        Post(command);
        try
        {
            await command.Started.Task.WaitAsync(_options.ScriptWait, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            command.Abandoned = true;
            throw Busy();
        }
        catch (OperationCanceledException)
        {
            command.Abandoned = true;
            throw;
        }

        return new PtzScriptHandle(command.Cancel, command.Release, cancellationToken);
    }

    /// <summary>Stops the camera if it may be moving, then ends the loop.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        var command = new DisposeCommand();
        CancelScript();
        _channel.Writer.TryWrite(command);
        try
        {
            _loop.Wait(_options.SendTimeout * 2 + TimeSpan.FromSeconds(1));
        }
        catch (AggregateException)
        {
            // The loop never ends with an error.
        }
    }

    private void Post(Command command)
    {
        if (!_channel.Writer.TryWrite(command))
        {
            command.Reject();
        }
    }

    private void CancelScript()
    {
        lock (_scriptGate)
        {
            try
            {
                _runningScript?.Cancel.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // It ended as this was called.
            }
        }
    }

    private static PtzProblemException Busy() => new(
        StatusCodes.Status409Conflict,
        Api.Problems.PtzBusy,
        "Another PTZ action is running on this camera",
        "Wait for it to finish, then try again.",
        new Dictionary<string, object?> { ["heldBy"] = "system", ["retryAfterSeconds"] = 5 });

    // ---- the loop

    private async Task RunAsync()
    {
        ChannelReader<Command> reader = _channel.Reader;
        try
        {
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                var batch = new List<Command>();
                while (reader.TryRead(out Command? next))
                {
                    batch.Add(next);
                }

                var motions = new List<MotionCommand>();
                foreach (Command command in batch)
                {
                    if (command is MotionCommand motion)
                    {
                        motion.Started.TrySetResult();
                        if (!motion.Abandoned)
                        {
                            Apply(motion);
                            motions.Add(motion);
                        }

                        continue;
                    }

                    await FlushAsync(motions).ConfigureAwait(false);
                    if (await HandleAsync(command).ConfigureAwait(false))
                    {
                        return;
                    }
                }

                await FlushAsync(motions).ConfigureAwait(false);
                await ReconcileAsync().ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // Nothing a message does may end the loop silently; a failure that gets here is logged and the camera is stopped on the way out.
            string kind = error.GetType().Name;
            _log(_cameraId, kind);
        }
        catch (OperationCanceledException)
        {
            _log(_cameraId, "loop-cancelled");
        }
        finally
        {
            StopTick();
            _channel.Writer.TryComplete();
            while (_channel.Reader.TryRead(out Command? left))
            {
                left.Reject();
            }
        }
    }

    /// <summary>Applies one move or zoom to what is wanted.</summary>
    private void Apply(MotionCommand command)
    {
        DateTimeOffset now = _time.GetUtcNow();
        if (command.Pan is { } pan && command.Tilt is { } tilt)
        {
            _velocity = new PtzVelocity(pan, tilt, command.Zoom);
            _until = now + command.Timeout + _options.WatchdogGrace;
        }
        else
        {
            _velocity = _velocity with { Zoom = command.Zoom };
            if (command.Zoom != 0 && now + command.Timeout + _options.WatchdogGrace is var deadline && deadline > _until)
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

        // It may land whether or not the answer comes.
        MarkMoving(true);
        using var limit = new CancellationTokenSource(_options.SendTimeout, _time);
        try
        {
            await _sendMove(_cameraId, _velocity, newest.Timeout, limit.Token).ConfigureAwait(false);
            newest.Done.TrySetResult(true);
        }
        catch (Exception error)
        {
            // Refused, unanswered or given up on: the person is told, and the camera is stopped (twice if it was not answered, since the request can still arrive).
            _wantedStopped = true;
            if (error is OperationCanceledException)
            {
                _extraStops = 1;
            }

            newest.Done.TrySetException(error);
        }

        TimeSpan pause = _options.MinInterval - _time.GetElapsedTime(started);
        if (pause > TimeSpan.Zero)
        {
            await Task.Delay(pause, _time).ConfigureAwait(false);
        }
    }

    /// <returns>True when the loop is to end.</returns>
    private async Task<bool> HandleAsync(Command command)
    {
        switch (command)
        {
            case StopCommand stop:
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
                _wantedStopped = true;
                _velocity = default;
                _retryAt = default;
                await ReconcileAsync().ConfigureAwait(false);
                dispose.Done.TrySetResult();
                return true;

            default:
                return false;
        }
    }

    private async Task RunScriptAsync(ScriptCommand script)
    {
        if (script.Abandoned)
        {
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
        await script.Release.Task.ConfigureAwait(false);
        lock (_scriptGate)
        {
            _runningScript = null;
        }

        if (script.Cancel.IsCancellationRequested)
        {
            // Given up on while it moved the camera: it may still be moving.
            MarkMoving(true);
            _wantedStopped = true;
            _retryAt = default;
        }

        script.Cancel.Dispose();
    }

    /// <summary>
    /// If the camera may be moving and is wanted stopped, or the last move's time has passed, sends a stop. Returns what the send threw, if it did.
    /// </summary>
    private async Task<Exception?> ReconcileAsync()
    {
        if (!_sentMoving)
        {
            StopTick();
            return null;
        }

        DateTimeOffset now = _time.GetUtcNow();
        if (!_wantedStopped && now <= _until)
        {
            return null;
        }

        if (now < _retryAt)
        {
            return new TimeoutException("The stop is being tried again shortly.");
        }

        using var limit = new CancellationTokenSource(_options.SendTimeout, _time);
        try
        {
            await _sendStop(_cameraId, limit.Token).ConfigureAwait(false);
            _failures = 0;
            _wantedStopped = true;
            _velocity = default;
            if (_extraStops > 0)
            {
                // A move given up on can still arrive after this stop: one more, a tick later.
                _extraStops--;
                _retryAt = now + _options.TickInterval;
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
            TimeSpan back = TimeSpan.FromMilliseconds(Math.Min(_options.StopBackoffMax.TotalMilliseconds, _options.TickInterval.TotalMilliseconds * Math.Pow(2, Math.Min(_failures - 1, 4))));
            _retryAt = now + back;
            string kind = error is PtzProblemException problem ? problem.Type : error.GetType().Name;
            _log(_cameraId, kind);
            return error;
        }
    }

    private void MarkMoving(bool moving)
    {
        _sentMoving = moving;
        Volatile.Write(ref _mayBeMoving, moving);
        if (moving)
        {
            _tick ??= _time.CreateTimer(_ => PostTick(), null, _options.TickInterval, _options.TickInterval);
        }
    }

    private void StopTick()
    {
        _tick?.Dispose();
        _tick = null;
    }

    private void PostTick()
    {
        if (Interlocked.Exchange(ref _tickQueued, 1) == 0)
        {
            Post(new TickCommand());
        }
    }

    // ---- the messages

    private abstract class Command
    {
        /// <summary>The actor is gone: whoever waits for this is told.</summary>
        public virtual void Reject()
        {
        }
    }

    private sealed class MotionCommand(double? pan, double? tilt, double zoom, TimeSpan timeout, long epoch) : Command
    {
        public double? Pan { get; } = pan;

        public double? Tilt { get; } = tilt;

        public double Zoom { get; } = zoom;

        public TimeSpan Timeout { get; } = timeout;

        public long Epoch { get; } = epoch;

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<bool> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public volatile bool Abandoned;

        public override void Reject()
        {
            Started.TrySetResult();
            Done.TrySetResult(false);
        }
    }

    private sealed class StopCommand(bool force) : Command
    {
        public bool Force { get; } = force;

        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override void Reject() => Done.TrySetResult();
    }

    private sealed class LeaseExpiredCommand(long epoch) : Command
    {
        public long Epoch { get; } = epoch;
    }

    private sealed class TickCommand : Command;

    private sealed class DisposeCommand : Command
    {
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override void Reject() => Done.TrySetResult();
    }

    private sealed class ScriptCommand : Command
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationTokenSource Cancel { get; } = new();

        public volatile bool Abandoned;

        public override void Reject()
        {
            Started.TrySetResult();
        }
    }
}
