using System.Net.WebSockets;
using System.Threading.Channels;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;

namespace Bullseye.Media.Delivery;

/// <summary>
/// How one live session ended, for the host to log and count.
/// </summary>
/// <param name="CloseCode">The code the session closed with, or would have, had the socket still been open: one of
/// <see cref="LiveSession"/>'s codes, 1001 (the stream ended, the viewer left, or the host stops) or 1011.</param>
/// <param name="ViewerGone">The viewer left, its connection broke or a send timed out, before the session ended by itself.</param>
/// <param name="Fault">What failed in the session's own code, when that ended it (a frame its writer refused, a bug); null otherwise.</param>
public readonly record struct LiveSessionOutcome(int CloseCode, bool ViewerGone, Exception? Fault);

/// <summary>
/// Serves one live viewer over a WebSocket: the backlog at once, then frames as they come, each
/// as the messages <see cref="LiveFragmenter"/> makes. Ends when the subscription ends, when the
/// viewer closes or goes away, when a send takes longer than the send timeout, or when
/// cancelled; then closes the socket with a code that tells the viewer what to do.
/// <para>
/// A session runs on the thread pool, apart from the stream's receive thread and from every
/// other viewer: whatever goes wrong in it, in its writer or on its socket, ends this session
/// and nothing else. It holds one fragment at a time besides what its subscription holds.
/// </para>
/// </summary>
public static class LiveSession
{
    /// <summary>The frames stopped joining up (a new ingest session, a break, other parameter sets): connect again now.</summary>
    public const int CloseRestarted = 4001;

    /// <summary>This viewer did not take its frames fast enough: connect again, at the live edge.</summary>
    public const int CloseTooSlow = 4002;

    /// <summary>No such stream, or nothing to start from yet, or no room: try again shortly. Sent by whoever found no subscription.</summary>
    public const int CloseNoStream = 4004;

    /// <summary>How long one message may take to send before the viewer is given up on.</summary>
    public static readonly TimeSpan DefaultSendTimeout = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// A viewer that has been sent nothing for this long is sent <see cref="LiveFragmenter.Alive"/>:
    /// the connection is fine, the camera just has no frame (a smart codec sends none while the
    /// picture stands still). Shorter than the browser's shortest stall limit.
    /// </summary>
    public static readonly TimeSpan DefaultAliveInterval = TimeSpan.FromSeconds(1);

    /// <summary>A move of the camera's clock smaller than this is not worth a message.</summary>
    private static readonly TimeSpan ClockStep = TimeSpan.FromMilliseconds(1);

    /// <summary>
    /// Runs until the session is over and the socket closed or given up on. Does not throw for
    /// anything the viewer, the stream or the socket does. The subscription is disposed when
    /// this returns; the socket stays the caller's.
    /// </summary>
    /// <param name="socket">The viewer's connection, open. Nothing else sends on it or reads from it.</param>
    /// <param name="subscription">The viewer's place in the stream, from <see cref="LiveHub.Subscribe"/>.</param>
    /// <param name="cancellation">The host stops: the viewer is closed with 1001.</param>
    /// <param name="sendTimeout">How long one message may take to send; <see cref="DefaultSendTimeout"/> when null.</param>
    /// <param name="start">How the viewer starts: null to start from the cached group at once (see <see cref="LiveStart"/>).</param>
    /// <param name="aliveInterval">How long the viewer may be sent nothing before it is told the connection is alive; <see cref="DefaultAliveInterval"/> when null.</param>
    /// <returns>How the session ended: the code it closed with, or would have closed with had the socket still been open, and what failed if something did.</returns>
    public static async Task<LiveSessionOutcome> RunAsync(WebSocket socket, LiveSubscription subscription, CancellationToken cancellation, TimeSpan? sendTimeout = null, LiveStart? start = null, TimeSpan? aliveInterval = null)
    {
        ArgumentNullException.ThrowIfNull(socket);
        ArgumentNullException.ThrowIfNull(subscription);
        TimeSpan sendLimit = sendTimeout ?? DefaultSendTimeout;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(sendLimit, TimeSpan.Zero, nameof(sendTimeout));
        TimeSpan alive = aliveInterval ?? DefaultAliveInterval;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(alive, TimeSpan.Zero, nameof(aliveInterval));

        // Two tokens, because cancelling a socket operation in flight aborts the socket, and an
        // aborted socket cannot be closed with a code. "leaving" stops the sending, which mostly
        // waits for a frame and not on the socket. "watching" stops the reading, and only once
        // the close has been said and answered, or not answered in time.
        using var leaving = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        using var watching = new CancellationTokenSource();
        Task viewerLeft = WatchForCloseAsync(socket, leaving, watching.Token);
        var code = WebSocketCloseStatus.EndpointUnavailable;
        Exception? fault = null;
        bool viewerGone = false;
        try
        {
            code = await PumpAsync(socket, subscription, sendLimit, start, alive, leaving.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or CodecConfigurationChangedException)
        {
            // The stream changed under this viewer in a way its writer cannot follow. A new connection starts clean.
            code = (WebSocketCloseStatus)CloseRestarted;
            fault = error;
        }
        catch (Exception error) when (error is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException)
        {
            // The viewer left, the send timed out, or the host stops.
            viewerGone = !cancellation.IsCancellationRequested;
        }
#pragma warning disable CA1031 // One viewer's bug ends that viewer's session and nothing else: not the endpoint that runs it, not the stream.
        catch (Exception error)
#pragma warning restore CA1031
        {
            code = WebSocketCloseStatus.InternalServerError;
            fault = error;
        }
        finally
        {
            // Before the close, which may take seconds: the frames and the place are free now.
            subscription.Dispose();
        }

        try
        {
            await CloseAsync(socket, code, viewerLeft).ConfigureAwait(false);
        }
        finally
        {
            // Whatever the close did: the reader is stopped and has ended before the token
            // sources it uses are disposed.
            await watching.CancelAsync().ConfigureAwait(false);
            await viewerLeft.ConfigureAwait(false);
        }

        return new LiveSessionOutcome((int)code, viewerGone, fault);
    }

    /// <summary>Sends until the subscription ends. Returns the code to close with.</summary>
    private static async Task<WebSocketCloseStatus> PumpAsync(WebSocket socket, LiveSubscription subscription, TimeSpan sendLimit, LiveStart? start, TimeSpan aliveInterval, CancellationToken leaving)
    {
        IReadOnlyList<AccessUnit> backlog = subscription.Backlog;
        ChannelReader<AccessUnit> frames = subscription.Frames;

        // Frames read from the subscription before the first is sent: while waiting for an
        // asked-for keyframe. Unlike the backlog they count against the viewer's cap until taken.
        var late = new List<AccessUnit>();
        KeyframeWait waited = KeyframeWait.None;
        if (start is { KeyframeAsked: true } && backlog.Count > 1 && backlog[^1].Time.Since(backlog[0].Time) >= start.WorthWaitingFrom)
        {
            int fresh = await WaitForKeyframeAsync(subscription, late, start, leaving).ConfigureAwait(false);
            if (fresh >= 0)
            {
                // The viewer starts at the new keyframe: the cached group and what came before the keyframe are not sent.
                for (int i = 0; i < fresh; i++)
                {
                    subscription.Taken(late[i]);
                }

                late.RemoveRange(0, fresh);
                backlog = [];
                waited = KeyframeWait.Fresh;
            }
            else
            {
                waited = KeyframeWait.Missed;
            }
        }

        // How far what is sent at once reaches: the viewer starts its picture there, at the live moment.
        AccessUnit? first = backlog.Count > 0 ? backlog[0] : late.Count > 0 ? late[0] : null;
        AccessUnit? newest = late.Count > 0 ? late[^1] : backlog.Count > 0 ? backlog[^1] : null;
        TimeSpan? reach = first is null || newest is null ? null : newest.Time.Since(first.Time);
        TimeSpan? told = subscription.CameraOffset;
        var fragmenter = new LiveFragmenter(subscription.Configuration, told, reach, waited);

        // Once the subscription has ended, nothing more is sent: what is still queued is behind
        // the live edge the viewer is about to reconnect to.
        for (int i = 0; i < backlog.Count && subscription.End == LiveEnd.None; i++)
        {
            await SendAsync(socket, fragmenter.Push(backlog[i]), sendLimit, leaving).ConfigureAwait(false);
        }

        backlog = [];
        subscription.ReleaseBacklog();
        foreach (AccessUnit unit in late)
        {
            if (subscription.End != LiveEnd.None)
            {
                break;
            }

            subscription.Taken(unit);
            await SendAsync(socket, fragmenter.Push(unit), sendLimit, leaving).ConfigureAwait(false);
        }

        late.Clear();
        using var idle = new IdleTimer(leaving);
        while (subscription.End == LiveEnd.None)
        {
            // A camera may have no frame to send for seconds (a smart codec while the picture
            // stands still). The viewer is told the connection is fine, or it cannot tell that
            // from a dead one (see LiveFragmenter.Alive). Only the wait is cancelled, not the channel.
            bool ready;
            try
            {
                ready = await frames.WaitToReadAsync(idle.Arm(aliveInterval)).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!leaving.IsCancellationRequested)
            {
                idle.Disarm();
                await SendAsync(socket, [LiveFragmenter.Alive], sendLimit, leaving).ConfigureAwait(false);
                continue;
            }

            idle.Disarm();
            if (!ready)
            {
                break;
            }

            while (subscription.End == LiveEnd.None && frames.TryRead(out AccessUnit? unit))
            {
                subscription.Taken(unit);

                // The camera's clock, when it is first known or has moved by a millisecond or more.
                if (subscription.CameraOffset is { } offset && (told is not { } said || (offset - said).Duration() >= ClockStep))
                {
                    told = offset;
                    await SendAsync(socket, [LiveFragmenter.Clock(offset)], sendLimit, leaving).ConfigureAwait(false);
                }

                await SendAsync(socket, fragmenter.Push(unit), sendLimit, leaving).ConfigureAwait(false);
            }
        }

        return subscription.End switch
        {
            LiveEnd.TooSlow => (WebSocketCloseStatus)CloseTooSlow,
            LiveEnd.Restarted => (WebSocketCloseStatus)CloseRestarted,
            _ => WebSocketCloseStatus.EndpointUnavailable,
        };
    }

    /// <summary>
    /// One timeout source for a whole session, armed for each wait for a frame and reset after it,
    /// instead of a new linked source and timer per frame. Cancelled as well when the session is.
    /// </summary>
    private sealed class IdleTimer : IDisposable
    {
        private readonly CancellationToken _leaving;
        private readonly CancellationTokenRegistration _link;
        private readonly object _gate = new();
        private CancellationTokenSource _source = new();

        public IdleTimer(CancellationToken leaving)
        {
            _leaving = leaving;
            _link = leaving.Register(static state => ((IdleTimer)state!).Cancel(), this);
        }

        public CancellationToken Arm(TimeSpan after)
        {
            lock (_gate)
            {
                _source.CancelAfter(after);
                return _source.Token;
            }
        }

        public void Disarm()
        {
            lock (_gate)
            {
                _source.CancelAfter(Timeout.InfiniteTimeSpan);
                if (!_source.TryReset())
                {
                    // It fired (or the session was cancelled): a new one, cancelled at once if the session is.
                    _source.Dispose();
                    _source = new CancellationTokenSource();
                    if (_leaving.IsCancellationRequested)
                    {
                        _source.Cancel();
                    }
                }
            }
        }

        public void Dispose()
        {
            _link.Dispose();
            lock (_gate)
            {
                _source.Dispose();
            }
        }

        private void Cancel()
        {
            lock (_gate)
            {
                _source.Cancel();
            }
        }
    }

    /// <summary>
    /// Reads the viewer's frames into <paramref name="late"/> until a keyframe comes, for at most
    /// <see cref="LiveStart.Wait"/> on <see cref="LiveStart.Time"/>. Returns the keyframe's index
    /// in <paramref name="late"/>, or -1 when none came in time or the subscription ended first.
    /// A viewer that leaves meanwhile throws, as it would while sending.
    /// </summary>
    private static async Task<int> WaitForKeyframeAsync(LiveSubscription subscription, List<AccessUnit> late, LiveStart start, CancellationToken leaving)
    {
        using var timer = new CancellationTokenSource(start.Wait, start.Time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(leaving, timer.Token);
        ChannelReader<AccessUnit> frames = subscription.Frames;
        try
        {
            while (subscription.End == LiveEnd.None)
            {
                AccessUnit unit = await frames.ReadAsync(linked.Token).ConfigureAwait(false);
                late.Add(unit);
                if (unit.IsKeyframe)
                {
                    return late.Count - 1;
                }
            }
        }
        catch (OperationCanceledException) when (!leaving.IsCancellationRequested)
        {
            // Not in time: the cached group it is.
        }
        catch (ChannelClosedException)
        {
            // The subscription ended; its end says how.
        }

        return -1;
    }

    internal static async Task SendAsync(WebSocket socket, IReadOnlyList<LiveMessage> messages, TimeSpan sendLimit, CancellationToken leaving)
    {
        foreach (LiveMessage message in messages)
        {
            // The system timer, not a TimeProvider: it bounds a socket operation.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(leaving);
            timeout.CancelAfter(sendLimit);
            await socket.SendAsync(
                message.Payload,
                message.IsText ? WebSocketMessageType.Text : WebSocketMessageType.Binary,
                endOfMessage: true,
                timeout.Token).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The viewer sends nothing but its close. Reading is the only way to learn of it, and of a
    /// connection that broke. Whatever else the viewer sends is read and dropped. Never throws.
    /// </summary>
    internal static async Task WatchForCloseAsync(WebSocket socket, CancellationTokenSource leaving, CancellationToken watching)
    {
        byte[] buffer = new byte[256];
        try
        {
            while (true)
            {
                ValueWebSocketReceiveResult received = await socket.ReceiveAsync(buffer.AsMemory(), watching).ConfigureAwait(false);
                if (received.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }
            }
        }
#pragma warning disable CA1031 // Gone one way or another; which way does not matter, and the session must still end in order.
        catch (Exception)
#pragma warning restore CA1031
        {
        }

        // The caller disposes "leaving" only after this task has ended.
        await leaving.CancelAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Says the close with its code and waits a little for the viewer's answer, which the watcher
    /// reads. A socket that is no longer open is left as it is.
    /// </summary>
    internal static async Task CloseAsync(WebSocket socket, WebSocketCloseStatus code, Task viewerLeft)
    {
        if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived))
        {
            return;
        }

        // The viewer closed first: this is the answer, not a verdict.
        WebSocketCloseStatus status = socket.State == WebSocketState.CloseReceived ? WebSocketCloseStatus.NormalClosure : code;
        using var timeout = new CancellationTokenSource(CloseTimeout);
        try
        {
            await socket.CloseOutputAsync(status, statusDescription: null, timeout.Token).ConfigureAwait(false);
            await viewerLeft.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Nobody is listening for the close, or the socket failed at it in some other way; the connection is dropped instead, and the session still ends in order.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}
