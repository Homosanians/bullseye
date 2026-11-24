using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Bullseye.Contracts.Ai;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// The box's one analysis replay at a time (analysis replay D10, D11, D14): who runs it, its call to the AI host, and the queue of
/// messages its socket sends. <see cref="TryReserve"/> takes the box's place, <see cref="StartAsync"/> starts the AI host's call and
/// waits for its first batch (so a request the AI host refuses is refused before the 201), and <see cref="Bind"/> gives the queue to
/// the one socket the starting session opens for it. The replay ends when the AI host ends it, when it is cancelled
/// (<see cref="Cancel"/>: the DELETE, the bound socket closing or stalling), when no socket binds within <see cref="BindWithin"/>,
/// or when its read grant lapses. Each replay ends once: the first end wins. Nothing of it is stored. May be used from several
/// threads at once.
/// </summary>
public sealed class ReplaySessions : IDisposable
{
    /// <summary>A replay no socket binds within this long after its 201 is dropped (D11).</summary>
    public static readonly TimeSpan BindWithin = TimeSpan.FromSeconds(10);

    /// <summary>How long a replay waits for the AI host to start with a model in force, and for its first batch (D14).</summary>
    public static readonly TimeSpan StartWithin = TimeSpan.FromSeconds(60);

    /// <summary>How long a new replay waits for the call of the one before to finish on the AI host, which frees its own place.</summary>
    public static readonly TimeSpan PreviousWithin = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How many messages wait for the socket. A full queue waits rather than closing the socket (D11): the wait backs up the AI host's
    /// stream, which slows the replay. A reader that stops for good is cut off by the socket's own send limit.
    /// </summary>
    public const int QueueLength = 8;

    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(1);

    private readonly IAiHost _ai;
    private readonly AnalysisSupervisorMarker _marker;
    private readonly TimeProvider _time;
    private readonly JsonSerializerOptions _json;
    private readonly Lock _gate = new();
    private Replay? _current;
    private Replay? _unbound;
    private Task _previous = Task.CompletedTask;
    private bool _markerHeld;

    public ReplaySessions(IAiHost ai, AnalysisSupervisorMarker marker, TimeProvider time, JsonSerializerOptions json)
    {
        _ai = ai ?? throw new ArgumentNullException(nameof(ai));
        _marker = marker ?? throw new ArgumentNullException(nameof(marker));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _json = json ?? throw new ArgumentNullException(nameof(json));
    }

    /// <summary>The replay that holds the box now, or null.</summary>
    public Replay? Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <summary>
    /// Takes the box's one place for a replay of <paramref name="cameraId"/> by <paramref name="userName"/>, or answers who holds it:
    /// null and <paramref name="replayingUser"/> set when another user's replay holds it. The same user asking again replaces their own
    /// replay, started or still starting, which ends <c>cancelled</c>: "Replay again" (whose cancel of the one before may arrive after
    /// it), a panel closed while its replay was starting (no replay id yet to cancel), a reload, another tab or browser. The AI host
    /// stays held across the change.
    /// </summary>
    /// <param name="sessionToken">The session that asks: only it may bind the replay's socket. Kept as a hash.</param>
    public Replay? TryReserve(string cameraId, string userId, string userName, string? sessionToken, out string? replayingUser)
    {
        ArgumentException.ThrowIfNullOrEmpty(cameraId);
        ArgumentException.ThrowIfNullOrEmpty(userId);
        string? key = KeyOf(sessionToken);
        Replay fresh = new(Guid.NewGuid().ToString("N"), cameraId, userId, userName, key);
        Replay? replaced;
        lock (_gate)
        {
            if (_current is { } running && running.UserId != userId)
            {
                replayingUser = running.UserName;
                return null;
            }

            replaced = _current;
            if (replaced is not null && replaced.TryEnd())
            {
                replaced.Final = Message(replaced, end: new ReplayEnd { State = ReplayEndStates.Cancelled });
            }

            // The new replay takes the old one's hold on the AI host in the same step, so the marker never drops in between.
            fresh.HoldsMarker = replaced?.HoldsMarker == true;
            fresh.TookOver = replaced is not null;
            _current = fresh;
            _unbound = null;
            SyncMarker();
        }

        replaced?.Stop(keepBinding: false);
        replayingUser = null;
        return fresh;
    }

    /// <summary>
    /// Holds the AI host for the replay (the supervisor marker, D14) and waits up to <see cref="StartWithin"/> for it to answer with a
    /// model in force. Null when it did not: the API's 503.
    /// </summary>
    /// <returns>The model in force, which the request names.</returns>
    public async Task<string?> WaitForAiHostAsync(Replay replay, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(replay);
        using var timeout = new CancellationTokenSource(StartWithin, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeout.Token, replay.Stopping);
        lock (_gate)
        {
            if (ReferenceEquals(_current, replay))
            {
                replay.HoldsMarker = true;
                SyncMarker();
            }
        }

        try
        {
            while (true)
            {
                AiStatusReply? status = await _ai.StatusAsync(linked.Token).ConfigureAwait(false);
                if (status is { Model.Length: > 0 })
                {
                    return status.Model;
                }

                await Task.Delay(Poll, _time, linked.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>
    /// Starts the AI host's call and waits for its first batch: a request the AI host refuses throws here, before the 201. The call
    /// before's end is awaited first (up to <see cref="PreviousWithin"/>), so the AI host's own place is free. A started replay is
    /// cancelled when <paramref name="lifetime"/> (its read grant's) runs out.
    /// </summary>
    /// <returns>True when the replay runs; false when the AI host said another replay runs there (the API's 409).</returns>
    /// <exception cref="ReplayRefusedException">The AI host refused the request (the API's 422).</exception>
    /// <exception cref="AiHostUnavailableException">The AI host did not answer, or did not start the replay in time (the API's 503).</exception>
    public async Task<bool> StartAsync(Replay replay, ReplayRequest request, TimeSpan lifetime, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(replay);
        ArgumentNullException.ThrowIfNull(request);
        if (request.Grant.Length == 0)
        {
            // Never forward a replay without the control host's grant: the AI host reads nothing without one.
            throw new InvalidOperationException("A replay is never sent without its read grant.");
        }

        Task previous;
        lock (_gate)
        {
            previous = _previous;
        }

        await Task.WhenAny(previous, Task.Delay(PreviousWithin, _time, cancellation)).ConfigureAwait(false);

        // The call before may still be ending on the AI host (a replay of the same user's taken over, cancelled a moment ago): its own
        // "busy" is asked again, each second, for as long as the call before is given to end.
        long asked = _time.GetTimestamp();
        IAsyncEnumerator<ReplayBatch> batches;
        bool first;
        while (true)
        {
            batches = _ai.ReplayAsync(request, replay.Stopping).GetAsyncEnumerator(replay.Stopping);
            Task<bool> moving = batches.MoveNextAsync().AsTask();
            lock (_gate)
            {
                // From its first step, not its first batch: a replay taken over while still starting is waited for by the next one.
                _previous = moving.ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }

            try
            {
                // The AI host says a word as soon as it takes a replay: silent for ProgressSilence, it has not, and StartWithin is the
                // ceiling whatever the limits say.
                using var timeout = new CancellationTokenSource(ReplayLimits.ProgressSilence < StartWithin ? ReplayLimits.ProgressSilence : StartWithin, _time);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeout.Token);
                try
                {
                    first = await moving.WaitAsync(linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellation.IsCancellationRequested)
                {
                    throw new AiHostUnavailableException("The AI host did not start the replay in time.");
                }
            }
            catch (Exception error) when (replay.Stopping.IsCancellationRequested && !cancellation.IsCancellationRequested
                && error is OperationCanceledException or AiHostUnavailableException)
            {
                // Taken over by the same user's next start, or released: this start is over, and the next one holds the box.
                await DisposeQuietlyAsync(batches).ConfigureAwait(false);
                return false;
            }
            catch
            {
                // A call still waiting for its first batch ends when the caller releases the replay (its stop token); only a finished
                // step may be disposed.
                if (moving.IsCompleted)
                {
                    await DisposeQuietlyAsync(batches).ConfigureAwait(false);
                }

                throw;
            }

            if (!first || batches.Current.End is not { Reason: ReplayEndReasons.Busy })
            {
                break;
            }

            await DisposeQuietlyAsync(batches).ConfigureAwait(false);
            if (!replay.TookOver || _time.GetElapsedTime(asked) >= PreviousWithin)
            {
                return false;
            }

            await Task.Delay(Poll, _time, cancellation).ConfigureAwait(false);
        }

        replay.Started = true;
        replay.ArmTimers(_time, BindWithin, lifetime, () => Cancel(replay.Id, replay.CameraId));
        Task pump = PumpAsync(replay, batches, first);
        lock (_gate)
        {
            _previous = pump;
        }

        return true;
    }

    /// <summary>
    /// Gives the replay's queue to its socket: only the session that started it, once. A short replay that ended before its socket came
    /// keeps its messages until then (within <see cref="BindWithin"/>). Null when there is no such replay, it is another session's, or a
    /// socket has it already.
    /// </summary>
    public Replay? Bind(string replayId, string? sessionToken)
    {
        lock (_gate)
        {
            Replay? replay = _current?.Id == replayId ? _current : _unbound?.Id == replayId ? _unbound : null;
            if (replay is null || !replay.Started || replay.SessionKey is null || replay.SessionKey != KeyOf(sessionToken) || !replay.TryBind())
            {
                return null;
            }

            if (ReferenceEquals(_unbound, replay))
            {
                _unbound = null;
            }

            return replay;
        }
    }

    /// <summary>
    /// Cancels the replay <paramref name="replayId"/> of <paramref name="cameraId"/>: the AI host's call is cancelled and the socket is
    /// sent a <c>cancelled</c> end (the AI host sends none), unless it has its end already. False when no such replay holds the box or
    /// waits for its socket, or when <paramref name="userId"/> is given and the replay is not that user's.
    /// </summary>
    /// <param name="userId">The user who asks (the DELETE): only their own replay; null for the box's own cancels (socket, timers).</param>
    public bool Cancel(string replayId, string cameraId, string? userId = null)
    {
        Replay replay;
        lock (_gate)
        {
            if (_unbound is { } ended && ended.Id == replayId && ended.CameraId == cameraId && (userId is null || ended.UserId == userId))
            {
                // Ended before its socket came: what it queued goes nowhere now.
                _unbound = null;
                ended.Stop(keepBinding: false);
                return true;
            }

            if (_current is not { } current || current.Id != replayId || current.CameraId != cameraId || (userId is not null && current.UserId != userId))
            {
                return false;
            }

            replay = current;
            if (replay.TryEnd())
            {
                replay.Final = Message(replay, end: new ReplayEnd { State = ReplayEndStates.Cancelled });
            }
        }

        Release(replay);
        return true;
    }

    /// <summary>Frees the box from <paramref name="replay"/>: its call stops, its queue ends, the marker is let go. Nothing when it holds the box no more.</summary>
    public void Release(Replay replay) => Release(replay, keepForSocket: false);

    public void Dispose()
    {
        if (Current is { } replay)
        {
            Release(replay);
        }
    }

    /// <param name="keepForSocket">
    /// The replay ended by itself: the box is free, and one whose socket has not come yet keeps its messages for that socket until
    /// its bind deadline.
    /// </param>
    private void Release(Replay replay, bool keepForSocket)
    {
        ArgumentNullException.ThrowIfNull(replay);
        lock (_gate)
        {
            if (!ReferenceEquals(_current, replay))
            {
                return;
            }

            _current = null;
            _unbound = keepForSocket && !replay.IsBound ? replay : null;
            replay.HoldsMarker = false;
            SyncMarker();
        }

        replay.Stop(keepBinding: keepForSocket);
    }

    /// <summary>
    /// The marker follows the replay that holds the box, under the gate: a release and a new start never interleave, so a running replay
    /// never finds the AI host let go.
    /// </summary>
    private void SyncMarker()
    {
        bool want = _current?.HoldsMarker == true;
        if (want != _markerHeld)
        {
            _markerHeld = want;
            _marker.UpdateReplay(want);
        }
    }

    private async Task PumpAsync(Replay replay, IAsyncEnumerator<ReplayBatch> batches, bool first)
    {
        try
        {
            bool more = first;
            bool footage = false;
            while (more)
            {
                ReplayBatch batch = batches.Current;
                replay.Reached = Math.Max(replay.Reached, batch.ReachedUnixMs);
                bool ends = batch.End is not null;
                if (ends && !replay.TryEnd())
                {
                    // Cancelled meanwhile: that end was the first, and this one is dropped.
                    return;
                }

                await replay.Queue.Writer.WriteAsync(Message(replay, batch), replay.Stopping).ConfigureAwait(false);
                if (ends)
                {
                    return;
                }

                footage |= batch.Progress is null;
                Task<bool> moving = batches.MoveNextAsync().AsTask();
                if (!footage)
                {
                    // Only words of what it waits for so far: the AI host repeats them every ReplayLimits.ProgressEvery, and one silent for
                    // ProgressSilence has not started the replay (a hung host never shows a wait for ever).
                    try
                    {
                        more = await moving.WaitAsync(ReplayLimits.ProgressSilence, _time, replay.Stopping).ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        EndWith(replay, ReplayEndReasons.NotStarted);
                        Release(replay, keepForSocket: true);
                        await QuietlyAsync(moving).ConfigureAwait(false);
                        return;
                    }

                    continue;
                }

                more = await moving.ConfigureAwait(false);
            }

            // The stream closed without an end: the web is told, never left waiting.
            EndWith(replay, ReplayEndReasons.Unavailable);
        }
        catch (Exception error) when (error is OperationCanceledException or ChannelClosedException && replay.Stopping.IsCancellationRequested)
        {
            // Cancelled: the end is the cancel's.
        }
        catch (Exception error) when (error is AiHostUnavailableException or ReplayRefusedException or OperationCanceledException)
        {
            EndWith(replay, ReplayEndReasons.Unavailable);
        }
#pragma warning disable CA1031 // Whatever broke the forwarding, the web gets an end and the box is freed.
        catch (Exception)
#pragma warning restore CA1031
        {
            EndWith(replay, ReplayEndReasons.Pipeline);
        }
        finally
        {
            await DisposeQuietlyAsync(batches).ConfigureAwait(false);
            Release(replay, keepForSocket: true);
        }
    }

    private void EndWith(Replay replay, string reason)
    {
        if (replay.TryEnd())
        {
            replay.Final = Message(replay, end: new ReplayEnd { State = ReplayEndStates.Failed, Reason = reason });
        }
    }

    // A step of the AI host's call that was given up on: it ends once the call is cancelled, whatever it ends with.
    private static async Task QuietlyAsync(Task<bool> moving)
    {
        try
        {
            await moving.ConfigureAwait(false);
        }
        catch (Exception error) when (error is OperationCanceledException or AiHostUnavailableException or ReplayRefusedException or ObjectDisposedException
            or InvalidOperationException)
        {
            // Cancelled with the replay.
        }
    }

    private static async Task DisposeQuietlyAsync(IAsyncEnumerator<ReplayBatch> batches)
    {
        try
        {
            await batches.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception error) when (error is OperationCanceledException or AiHostUnavailableException or ReplayRefusedException or ObjectDisposedException
            or InvalidOperationException or NotSupportedException)
        {
            // The call is over either way.
        }
    }

    private byte[] Message(Replay replay, ReplayBatch? batch = null, ReplayEnd? end = null) =>
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(ReplayTraceMessage.Of(replay.Id, batch, end, replay.Reached), _json));

    private static string? KeyOf(string? sessionToken) =>
        sessionToken is null ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sessionToken)));

    /// <summary>
    /// One replay: its id, camera and user, the session that may bind its socket, and its queue. <see cref="Stopping"/> is cancelled
    /// when it is released, which cancels the AI host's call.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001", Justification = "The stop source is never disposed, so a token handed to the AI host's call and the socket stays usable after the replay ends.")]
    public sealed class Replay
    {
        private readonly CancellationTokenSource _stop = new();
        private int _bound;
        private int _ended;
        private ITimer? _binding;
        private ITimer? _lifetime;
        private byte[]? _final;

        internal Replay(string id, string cameraId, string userId, string userName, string? sessionKey)
        {
            Id = id;
            CameraId = cameraId;
            UserId = userId;
            UserName = userName;
            SessionKey = sessionKey;
            Queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(QueueLength) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true, SingleWriter = true });
        }

        public string Id { get; }

        public string CameraId { get; }

        public string UserId { get; }

        public string UserName { get; }

        /// <summary>True once the AI host's call runs: from then its end, not the request, frees the box.</summary>
        public bool Started { get; internal set; }

        /// <summary>True once its socket bound it.</summary>
        public bool IsBound => Volatile.Read(ref _bound) != 0;

        /// <summary>Cancelled when the replay is released: its call to the AI host stops.</summary>
        public CancellationToken Stopping => _stop.Token;

        /// <summary>The messages for the socket, in order; completed when the replay ends.</summary>
        public ChannelReader<byte[]> Messages => Queue.Reader;

        /// <summary>The message the socket sends after the queue: the end the control host wrote itself (cancelled, or a broken call).</summary>
        public byte[]? Final
        {
            get => Volatile.Read(ref _final);
            internal set => Volatile.Write(ref _final, value);
        }

        internal string? SessionKey { get; }

        internal Channel<byte[]> Queue { get; }

        /// <summary>It replaced its user's replay before it: the AI host's "busy" may be that call still ending, and is asked again.</summary>
        internal bool TookOver { get; set; }

        /// <summary>Whether it holds the AI host (D14); read and written under the sessions' gate.</summary>
        internal bool HoldsMarker { get; set; }

        internal long Reached { get; set; }

        /// <summary>Claims the replay's one end: true for the first caller only.</summary>
        internal bool TryEnd() => Interlocked.Exchange(ref _ended, 1) == 0;

        internal bool TryBind()
        {
            if (Interlocked.Exchange(ref _bound, 1) != 0)
            {
                return false;
            }

            Interlocked.Exchange(ref _binding, null)?.Dispose();
            return true;
        }

        /// <summary>The bind deadline, and the grant's lifetime after which the replay is cancelled whatever its socket does.</summary>
        internal void ArmTimers(TimeProvider time, TimeSpan bindWithin, TimeSpan lifetime, Action drop)
        {
            Interlocked.Exchange(ref _lifetime, time.CreateTimer(_ => drop(), null, lifetime, Timeout.InfiniteTimeSpan))?.Dispose();
            ITimer timer = time.CreateTimer(_ => drop(), null, bindWithin, Timeout.InfiniteTimeSpan);
            if (Volatile.Read(ref _bound) != 0 || Interlocked.CompareExchange(ref _binding, timer, null) is not null)
            {
                timer.Dispose();
            }
        }

        internal void Stop(bool keepBinding)
        {
            if (!keepBinding)
            {
                Interlocked.Exchange(ref _binding, null)?.Dispose();
                Interlocked.Exchange(ref _lifetime, null)?.Dispose();
            }

            try
            {
                _stop.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Stopped already.
            }

            Queue.Writer.TryComplete();
        }
    }
}

/// <summary>How a replay ended, as the AI host and the web say it (<c>ReplayEnd.state</c>).</summary>
public static class ReplayEndStates
{
    public const string Done = "done";
    public const string Cancelled = "cancelled";
    public const string Failed = "failed";
}

/// <summary>The end reasons the control host reads or writes itself (<c>ReplayEnd.reason</c>).</summary>
public static class ReplayEndReasons
{
    /// <summary>Another replay runs on the AI host.</summary>
    public const string Busy = "busy";

    /// <summary>The AI host could not run it, or its call broke.</summary>
    public const string Unavailable = "unavailable";

    /// <summary>
    /// The AI host said what the replay waited for, then went silent for <see cref="ReplayLimits.ProgressSilence"/> before any footage:
    /// the replay did not start.
    /// </summary>
    public const string NotStarted = "not_started";

    /// <summary>The replay broke in the forwarding itself (the AI host's word for its own pipeline failing, reused).</summary>
    public const string Pipeline = "pipeline";
}
