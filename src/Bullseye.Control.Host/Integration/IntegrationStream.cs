using System.Net.WebSockets;
using System.Text.Json;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;

namespace Bullseye.Control.Host.Integration;

/// <summary>
/// How many event streams each token has open, at most <see cref="PerToken"/>: each one reads the journal at every change, and a program that
/// forgets to close its own would otherwise open as many as it likes. In memory; a token with none is forgotten. Threads: any.
/// </summary>
public sealed class ProgramStreams
{
    /// <summary>The most event streams one token has open at once.</summary>
    public const int PerToken = 4;

    private readonly Dictionary<string, int> _open = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    /// <summary>The streams open now, of every token.</summary>
    public int Open
    {
        get
        {
            lock (_gate)
            {
                return _open.Values.Sum();
            }
        }
    }

    /// <summary>A place for one more stream of the token, to be disposed when it is closed; null when it has <see cref="PerToken"/> already.</summary>
    public IDisposable? TryEnter(string tokenId)
    {
        ArgumentException.ThrowIfNullOrEmpty(tokenId);
        lock (_gate)
        {
            int count = _open.GetValueOrDefault(tokenId);
            if (count >= PerToken)
            {
                return null;
            }

            _open[tokenId] = count + 1;
        }

        return new Place(this, tokenId);
    }

    private void Leave(string tokenId)
    {
        lock (_gate)
        {
            if (--_open[tokenId] == 0)
            {
                _open.Remove(tokenId);
            }
        }
    }

    private sealed class Place(ProgramStreams streams, string tokenId) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                streams.Leave(tokenId);
            }
        }
    }
}

/// <summary>
/// How a program's socket is asked whether the line still stands. It is there to find dead lines only: one that dies without a word would
/// otherwise hold its place among the token's streams for as long as TCP hopes.
/// </summary>
/// <param name="Timeout">
/// How long the answer may take. It is long, because a ping waits its turn behind every message on the way, and many programs answer it only
/// when they have read that far: one that works on each event and reads on may well take half a minute. A program that has stopped reading is
/// found sooner by <see cref="IntegrationStream.SendWithin"/>, and is told why.
/// </param>
public sealed record StreamPing(TimeSpan Interval, TimeSpan Timeout)
{
    public static readonly StreamPing Default = new(TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(2));

    public WebSocketAcceptContext ToAcceptContext() => new() { KeepAliveInterval = Interval, KeepAliveTimeout = Timeout };
}

/// <summary>
/// The stream of events for programs. It reads the journal from the program's cursor on and sends each event that changed, as it is now; then
/// it waits for the next change. The bus only wakes it: nothing is queued, so a program that falls behind costs no memory and misses nothing,
/// and it is the journal that says what is sent and in which order. What was written of the past is never sent; the journal settled what is
/// when it was written.
/// <para>
/// What had changed when the stream opened is marked as replayed, and <c>live</c> comes once after it: a program acts on nothing before that.
/// </para>
/// </summary>
internal sealed class IntegrationStream(EventStore store, EventSubjects subjects, EventCursors cursors, IEventBus bus, TimeProvider time, IOptions<JsonOptions> json, ILoggerFactory loggers)
{
    /// <summary>The most a stream is silent: a heartbeat is sent then, with the cursor as far as the journal was read.</summary>
    public static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(30);

    /// <summary>How long a program may take over one message before it is let go as too slow.</summary>
    public static readonly TimeSpan SendWithin = TimeSpan.FromSeconds(10);

    /// <summary>How many changes are read at once.</summary>
    public const int PageSize = 200;

    private readonly EventStore _store = store;
    private readonly EventSubjects _subjects = subjects;
    private readonly EventCursors _cursors = cursors;
    private readonly IEventBus _bus = bus;
    private readonly TimeProvider _time = time;
    private readonly JsonSerializerOptions _json = json.Value.SerializerOptions;
    private readonly ILogger _logger = loggers.CreateLogger(ControlLog.ApiCategory);

    /// <summary>Serves the socket until the token, the program or the host ends it, and closes it with the reason.</summary>
    /// <param name="start">The program's cursor.</param>
    /// <param name="boundary">The journal's last number when the stream was asked for: up to it is what was missed, after it is live.</param>
    /// <param name="aborted">Cancelled when the line is gone.</param>
    public async Task ServeAsync(WebSocket socket, TokenWatch watch, EventCursor start, long boundary, CancellationToken aborted, CancellationToken stopping)
    {
        using var done = CancellationTokenSource.CreateLinkedTokenSource(aborted, stopping, watch.Ended);

        // The program's side is read on a token of its own: cancelling a read aborts the socket, and the close must still go out. So the
        // server's stop does not cancel it either: the program is told, and the reading ends with its answer or a moment later.
        using var stopListening = CancellationTokenSource.CreateLinkedTokenSource(aborted);
        Task listening = ListenAsync();
        var pass = new Pass(this, socket, watch, start, boundary, done.Token, stopListening.Token);
        bool failed = false;
        try
        {
            await pass.RunAsync().ConfigureAwait(false);
        }
        catch (Exception error) when (error is OperationCanceledException or WebSocketException || pass.TooSlow)
        {
            // Ended: the token, the host, the program, or a message it did not take in time.
        }
#pragma warning disable CA1031 // Whatever failed, the program is told that the stream is over and comes again with its cursor.
        catch (Exception error)
#pragma warning restore CA1031
        {
            // A line that is gone fails a send in other ways too, and that is no failure of ours.
            failed = !done.IsCancellationRequested;
            if (failed)
            {
                ControlLog.ProgramStreamFailed(_logger, error.GetType().Name);
            }
        }

        (int code, string reason) = await EventsApi.CloseAsync(
            socket,
            pass.Sending,
            listening,
            stopListening,
            _time,
            () => pass.TooSlow ? (EventsApi.TooSlowCode, "too slow")
                : watch.Reason is { } ended ? (VideoRelay.SessionEndedCode, ended)
                : stopping.IsCancellationRequested ? (VideoRelay.GoingAway, "going away")
                : failed ? ((int)WebSocketCloseStatus.InternalServerError, "internal error")
                : ((int)WebSocketCloseStatus.NormalClosure, string.Empty),
            aborted).ConfigureAwait(false);
        ControlLog.EventStreamEnded(_logger, reason.Length > 0 ? reason : "closed", code);

        // However the reading ends, a line found dead included, there is nobody to send to any more.
        async Task ListenAsync()
        {
            await EventsApi.ListenAsync(socket, done, stopListening.Token).ConfigureAwait(false);
            await done.CancelAsync().ConfigureAwait(false);
        }
    }

    /// <summary>One stream's way through the journal.</summary>
    /// <param name="done">Cancelled when the stream is to end.</param>
    /// <param name="cut">Cancelled when a send may be broken off: that aborts the socket, and the close must still go out.</param>
    private sealed class Pass(IntegrationStream stream, WebSocket socket, TokenWatch watch, EventCursor start, long boundary, CancellationToken done, CancellationToken cut)
    {
        private TaskCompletionSource _changed = NewSignal();
        private long _cursor = start.Change;
        private bool _live;
        private long _sentAt;

        /// <summary>The last message, taken or not; null before the first.</summary>
        public Task? Sending { get; private set; }

        /// <summary>The program did not take a message within <see cref="SendWithin"/>.</summary>
        public bool TooSlow { get; private set; }

        public async Task RunAsync()
        {
            using IDisposable listening = stream._bus.Subscribe("integration stream", (_, _) =>
            {
                Volatile.Read(ref _changed).TrySetResult();
                return ValueTask.CompletedTask;
            });

            // The cursor the program came with, not the end of what it missed: cut after this message, it has been given nothing yet.
            await SendAsync("hello", _cursor).ConfigureAwait(false);
            while (true)
            {
                // Set before the journal is read: a change that comes while it is read ends the wait below.
                TaskCompletionSource changed = NewSignal();
                Volatile.Write(ref _changed, changed);
                while (await ReadPageAsync().ConfigureAwait(false))
                {
                }

                try
                {
                    TimeSpan left = Heartbeat - stream._time.GetElapsedTime(_sentAt);
                    await changed.Task.WaitAsync(left > TimeSpan.Zero ? left : TimeSpan.Zero, stream._time, done).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    // Quiet for as long as it may be. The journal is read all the same: a write nobody told of is found then.
                }
            }
        }

        /// <summary>Sends a page of what changed; true when there is another.</summary>
        private async Task<bool> ReadPageAsync()
        {
            _ = watch.Look();
            EventPage page = stream._store.ChangedAfter(_cursor, PageSize, live: true);
            EventTeller teller = stream._subjects.Now();
            foreach ((BoxEvent e, long change) in page.Items)
            {
                if (change > boundary)
                {
                    await GoLiveAsync(boundary).ConfigureAwait(false);
                }

                // Asked for each event: a program may take minutes over a page, and its token lose a camera meanwhile.
                if (teller.Tell(watch.Current ?? throw new OperationCanceledException(watch.Ended), e) is { } told)
                {
                    await SendAsync("event", change, told).ConfigureAwait(false);
                }
            }

            _cursor = page.Scanned;
            if (_cursor >= boundary)
            {
                await GoLiveAsync(_cursor).ConfigureAwait(false);
            }

            // Between pages too: the token may see nothing of many of them.
            if (stream._time.GetElapsedTime(_sentAt) >= Heartbeat)
            {
                await SendAsync("heartbeat", _cursor).ConfigureAwait(false);
            }

            return page.More;
        }

        private async Task GoLiveAsync(long cursor)
        {
            if (!_live)
            {
                await SendAsync("live", cursor).ConfigureAwait(false);
                _live = true;
            }
        }

        private async Task SendAsync(string type, long cursor, IntegrationEvent? told = null)
        {
            done.ThrowIfCancellationRequested();
            _sentAt = stream._time.GetTimestamp();
            var message = new IntegrationMessage(
                type, stream._time.GetUtcNow(), stream._cursors.Seal(start with { Change = cursor }), told, told is not null && !_live ? true : null);

            // Neither the end of the stream nor the limit cancels the send: that would abort the socket, and the close must still go out.
            Sending = socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message, stream._json), WebSocketMessageType.Text, true, cut);
            try
            {
                await Sending.WaitAsync(SendWithin, stream._time, done).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                TooSlow = true;
                throw;
            }
        }

        private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
