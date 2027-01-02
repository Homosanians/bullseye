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
/// The stream of events for programs. It reads the journal from the program's cursor on and sends each event that changed, as it is now; then
/// it waits for the next change. The bus only wakes it: nothing is queued, so a program that falls behind costs no memory and misses nothing,
/// and it is the journal that says what is sent and in which order. What was written of the past is never sent; the journal settled what is
/// when it was written.
/// <para>
/// What had changed when the stream opened is marked as replayed, and <c>live</c> comes once after it: a program acts on nothing before that.
/// </para>
/// </summary>
internal sealed class IntegrationStream(EventStore store, EventSubjects subjects, EventCursors cursors, ProgramReads reads, IEventBus bus, TimeProvider time, IOptions<JsonOptions> json, ILoggerFactory loggers)
{
    /// <summary>The most a stream is silent: a heartbeat is sent then, with the cursor as far as the journal was read.</summary>
    public static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Closes the stream of an added module whose key is good and that may not read now: a person can change that at any time, so it is to ask
    /// again later. <see cref="VideoRelay.SessionEndedCode"/> says that the key is no good, which asking again does not mend.
    /// </summary>
    public const int NotNowCode = 4403;

    /// <summary>How many changes are read at once.</summary>
    public const int PageSize = 200;

    private readonly EventStore _store = store;
    private readonly EventSubjects _subjects = subjects;
    private readonly EventCursors _cursors = cursors;
    private readonly ProgramReads _reads = reads;
    private readonly IEventBus _bus = bus;
    private readonly TimeProvider _time = time;
    private readonly JsonSerializerOptions _json = json.Value.SerializerOptions;
    private readonly ILogger _logger = loggers.CreateLogger(ControlLog.ApiCategory);

    /// <summary>Serves the socket until the token, the program or the host ends it, and closes it with the reason.</summary>
    /// <param name="start">The program's cursor.</param>
    /// <param name="boundary">The journal's last number when the stream was asked for: up to it is what was missed, after it is live.</param>
    /// <param name="aborted">Cancelled when the line is gone.</param>
    public async Task ServeAsync(WebSocket socket, IProgramWatch watch, EventCursor start, long boundary, CancellationToken aborted, CancellationToken stopping)
    {
        (int code, string reason) = await ProgramLine.ServeAsync(
            socket,
            line => new Pass(this, line, watch, start, boundary).RunAsync(),
            () => watch.Reason is { } ended ? (ended is TokenWatch.Expired or TokenWatch.Revoked ? VideoRelay.SessionEndedCode : NotNowCode, ended) : null,
            error => ControlLog.ProgramStreamFailed(_logger, error.GetType().Name),
            _time,
            watch.Ended,
            aborted,
            stopping).ConfigureAwait(false);
        ControlLog.EventStreamEnded(_logger, reason.Length > 0 ? reason : "closed", code);
    }

    /// <summary>One stream's way through the journal.</summary>
    private sealed class Pass(IntegrationStream stream, ProgramLine line, IProgramWatch watch, EventCursor start, long boundary)
    {
        private TaskCompletionSource _changed = NewSignal();
        private long _cursor = start.Change;
        private bool _live;
        private long _sentAt;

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
                    // The journal is read on the thread that asks. Where the token may see nothing, nothing is sent that would wait, and a long
                    // walk would keep the thread from everything else the server does.
                    await Task.Yield();
                }

                try
                {
                    TimeSpan left = Heartbeat - stream._time.GetElapsedTime(_sentAt);
                    await changed.Task.WaitAsync(left > TimeSpan.Zero ? left : TimeSpan.Zero, stream._time, line.Done).ConfigureAwait(false);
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
            EventPage page = await NextPageAsync().ConfigureAwait(false);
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

        /// <summary>
        /// Reads the next page. While there is something the program missed it takes a turn for that, and gives it back before anything of the
        /// page is sent: a program that is slow to take its events holds up no other.
        /// </summary>
        private async Task<EventPage> NextPageAsync()
        {
            using IDisposable? turn = !_live && _cursor < boundary ? await stream._reads.EnterCatchUpAsync(line.Done).ConfigureAwait(false) : null;
            _ = watch.Look();

            // Looked at for each page, not only by what is sent: a program that hung up, a token that is refused or a server that stops ends the
            // reading here.
            line.Done.ThrowIfCancellationRequested();
            return stream._store.ChangedAfter(_cursor, PageSize, live: true);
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
            line.Done.ThrowIfCancellationRequested();
            _sentAt = stream._time.GetTimestamp();
            var message = new IntegrationMessage(
                type, stream._time.GetUtcNow(), stream._cursors.Seal(start with { Change = cursor }), told, told is not null && !_live ? true : null);

            await line.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message, stream._json)).ConfigureAwait(false);
        }

        private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
