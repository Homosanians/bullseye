using System.Buffers;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;

namespace Bullseye.Control.Host.Media;

/// <summary>How a relayed socket ended.</summary>
public enum RelayEnd
{
    /// <summary>The media core closed, with the code it gave (4001, 4002, 4004, 1001 …); the browser got that code.</summary>
    Core,

    /// <summary>The browser closed; the media core was told at once, with the browser's code.</summary>
    Browser,

    /// <summary>This side ended it: the preview's adoption ended, or the host is stopping. Both were told 1001.</summary>
    Ended,

    /// <summary>The browser's connection broke or the browser stopped reading; the media core's connection was dropped at once.</summary>
    BrowserLost,

    /// <summary>The media core's connection broke without a close; the browser was told 1001.</summary>
    CoreLost,

    /// <summary>The session that opened the socket ended (sign-out, password change, expiry); the browser was told <see cref="VideoRelay.SessionEndedCode"/>.</summary>
    SessionEnded,
}

/// <summary>How a relayed socket ended, the close code the first closing side gave (1006 for a broken connection), and the bytes relayed to the browser.</summary>
public readonly record struct RelayOutcome(RelayEnd End, int Code, long BytesToBrowser);

/// <summary>How the relay of one segment file ended.</summary>
public enum CopyEnd
{
    /// <summary>All of the media core's answer reached the browser.</summary>
    Done,

    /// <summary>The browser went away; the media core's answer was let go of, which drops its connection.</summary>
    BrowserLeft,

    /// <summary>The media core's answer broke off; the browser's response was aborted, so a short body never looks complete.</summary>
    CoreBroke,
}

/// <summary>
/// Pipes video from the media core to a browser without looking at it (but for a look at a live
/// stream's description, its first message, when the caller asks for one). One hop on the loopback
/// interface: the cost is a copy per message, the gain is that the browser has one origin and
/// the media core never sees a user (decision D6).
/// <para>
/// Nothing is buffered here beyond one message part: the next message is read from one side only
/// after the last was handed to the other side. A browser that reads slowly therefore slows the
/// media core's sending to it, which is how the media core finds a viewer too slow (4002) and
/// how its send time limit works. A send that the other side does not take within
/// <see cref="SendTimeout"/> (longer than the media core's own five seconds and its two for the
/// close) gives up on that side.
/// </para>
/// <para>
/// Closing: whichever side closes first, its code goes to the other side at once and is answered,
/// so the media core's 4001, 4002, 4004 and 1001 reach the browser as they were sent and the
/// browser's close reaches the media core while it waits for it. Each side then has
/// <see cref="CloseTimeout"/> to answer before its connection is dropped. A browser whose
/// connection breaks has the media core's dropped at once.
/// </para>
/// </summary>
public static class VideoRelay
{
    /// <summary>The close code for "going away": the host stops, the preview's adoption ended, or the media core's connection broke.</summary>
    public const int GoingAway = 1001;

    /// <summary>
    /// The close code for "your session ended": signed out, the password changed, or the session lapsed. The socket
    /// stops at once; connecting again is refused with 401 until the user signs in again.
    /// </summary>
    public const int SessionEndedCode = 4401;

    /// <summary>The longest one message part may take to be handed on.</summary>
    public static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(10);

    /// <summary>How long a side has to answer a close before its connection is dropped; the media core waits as long.</summary>
    public static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(2);

    private const int DownBufferBytes = 64 * 1024;
    private const int UpBufferBytes = 4 * 1024;
    private const int FileBufferBytes = 64 * 1024;

    /// <summary>
    /// Relays messages both ways, as they are (text or binary, part by part), until both sides
    /// have closed or a connection broke. <paramref name="aborted"/> is the browser's connection
    /// going away (the request's <c>RequestAborted</c>): both are dropped at once.
    /// <paramref name="ending"/> ends the relay from this side: both are told 1001.
    /// <paramref name="sessionEnded"/> ends it because the browser's session ended: the browser is told
    /// <see cref="SessionEndedCode"/>, the media core a normal close.
    /// </summary>
    public static Task<RelayOutcome> PumpAsync(WebSocket browser, WebSocket upstream, TimeProvider time, CancellationToken aborted, CancellationToken ending, CancellationToken sessionEnded = default) =>
        PumpAsync(browser, upstream, time, null, aborted, ending, sessionEnded);

    /// <summary>The header of a both-tracks recording view (D19): the running count of the file's fragments the browser has, its next <c>after</c>.</summary>
    public const string FragmentsHeader = "Bullseye-Fragments";

    /// <summary>The header of a both-tracks recording view whose audio is silence (<c>silent</c>), relayed as it comes.</summary>
    public const string AudioHeader = "Bullseye-Audio";

    /// <summary>As the other overload, and shows <paramref name="described"/> the stream's description as it passes.</summary>
    /// <param name="described">
    /// Shown the media core's first message, when it is text that fits in one read: a live
    /// stream's description. It is passed on unchanged; this only looks.
    /// </param>
    public static async Task<RelayOutcome> PumpAsync(WebSocket browser, WebSocket upstream, TimeProvider time, Described? described, CancellationToken aborted, CancellationToken ending, CancellationToken sessionEnded, RelaySocketStats? stats = null)
    {
        ArgumentNullException.ThrowIfNull(browser);
        ArgumentNullException.ThrowIfNull(upstream);
        ArgumentNullException.ThrowIfNull(time);
        using var pair = new SocketPair(browser, upstream, time) { OnDescribed = described, Stats = stats };
        return await pair.RunAsync(aborted, ending, sessionEnded).ConfigureAwait(false);
    }

    /// <summary>
    /// Copies the media core's answer for a segment to the browser: its status, the headers that
    /// matter for video (<c>Content-Type</c>, <c>Content-Length</c>, <c>Content-Range</c>,
    /// <c>Accept-Ranges</c>, <c>Cache-Control</c>, and a both-tracks view's <see cref="FragmentsHeader"/>) unchanged, and
    /// the body, streamed through one buffer at the browser's pace. Nothing else of the media core's answer is passed on.
    /// </summary>
    /// <param name="relayed">Told, once, however the copy ends, how many bytes of the body were handed to the browser's connection.</param>
    /// <param name="readerMayPause">
    /// A player pauses its reads for as long as it holds enough, so Kestrel's least response rate is turned off for it; an answer
    /// read whole at once (trick play's keyframes) keeps it, so a reader that stops is cut off.
    /// </param>
    public static async Task<CopyEnd> CopyAsync(HttpResponseMessage upstream, HttpResponse response, CancellationToken cancellation, Action<long>? relayed = null, bool readerMayPause = true)
    {
        ArgumentNullException.ThrowIfNull(upstream);
        ArgumentNullException.ThrowIfNull(response);
        HttpContext context = response.HttpContext;

        // The 416 and the bodiless answers are the media core's, exactly: no status page is written into them.
        if (context.Features.Get<IStatusCodePagesFeature>() is { } pages)
        {
            pages.Enabled = false;
        }

        // A player that holds enough stops reading for as long as it is paused, and relies on that
        // backpressure; Kestrel's least response rate would cut it off after a few seconds. The
        // feature is there on HTTP/1.1; HTTP/2 has no per-request rate to turn off.
        if (readerMayPause && context.Features.Get<IHttpMinResponseDataRateFeature>() is { } rate)
        {
            try
            {
                rate.MinDataRate = null;
            }
            catch (NotSupportedException)
            {
                // Not on this protocol.
            }
        }

        // The headers as the media core wrote them (NonValidated): a parsed header is written back in an order of its own.
        response.StatusCode = (int)upstream.StatusCode;
        if (upstream.Content.Headers.NonValidated.TryGetValues("Content-Type", out HeaderStringValues contentType))
        {
            response.ContentType = contentType.ToString();
        }

        response.ContentLength = upstream.Content.Headers.ContentLength;
        if (upstream.Content.Headers.NonValidated.TryGetValues("Content-Range", out HeaderStringValues contentRange))
        {
            response.Headers.ContentRange = contentRange.ToString();
        }

        if (upstream.Headers.NonValidated.TryGetValues("Accept-Ranges", out HeaderStringValues acceptRanges))
        {
            response.Headers.AcceptRanges = acceptRanges.ToString();
        }

        // A both-tracks view's running count of fragments (D19): the browser's next request starts after it.
        if (upstream.Headers.NonValidated.TryGetValues(FragmentsHeader, out HeaderStringValues fragments))
        {
            response.Headers[FragmentsHeader] = fragments.ToString();
        }

        if (upstream.Headers.NonValidated.TryGetValues(AudioHeader, out HeaderStringValues audio))
        {
            response.Headers[AudioHeader] = audio.ToString();
        }

        // The media core says no-store while the segment grows and private, max-age once it is closed.
        response.Headers.CacheControl = upstream.Headers.NonValidated.TryGetValues("Cache-Control", out HeaderStringValues cache) ? cache.ToString() : "no-store";

        Stream body;
        try
        {
            body = await upstream.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return CopyEnd.BrowserLeft;
        }
        catch (Exception error) when (error is IOException or HttpRequestException)
        {
            context.Abort();
            return CopyEnd.CoreBroke;
        }

        byte[] buffer = ArrayPool<byte>.Shared.Rent(FileBufferBytes);
        long handedOn = 0;
        try
        {
            while (true)
            {
                // Asked each time: a read the media core's connection can answer from what it holds, and a
                // write to an HTTP/2 stream the browser reset, both finish without looking at the token, and
                // the relay would go on pulling the file from the media core for nobody.
                if (cancellation.IsCancellationRequested)
                {
                    return CopyEnd.BrowserLeft;
                }

                int read;
                try
                {
                    read = await body.ReadAsync(buffer.AsMemory(0, FileBufferBytes), cancellation).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    return CopyEnd.BrowserLeft;
                }
                catch (Exception error) when (error is IOException or HttpRequestException or ObjectDisposedException)
                {
                    if (cancellation.IsCancellationRequested)
                    {
                        return CopyEnd.BrowserLeft;
                    }

                    context.Abort();
                    return CopyEnd.CoreBroke;
                }

                if (read == 0)
                {
                    return CopyEnd.Done;
                }

                try
                {
                    // The pipe says at once that its reader has gone (the browser left); RequestAborted follows a moment
                    // later from the thread pool, and a loop the disk or the core does not slow would read on meanwhile.
                    System.IO.Pipelines.FlushResult written = await response.BodyWriter.WriteAsync(buffer.AsMemory(0, read), cancellation).ConfigureAwait(false);
                    handedOn += read;
                    if (written.IsCompleted || written.IsCanceled)
                    {
                        return CopyEnd.BrowserLeft;
                    }
                }
                catch (InvalidOperationException)
                {
                    // Not the browser: the media core sent more than its Content-Length said. The response is
                    // cut, so the browser does not take what it got for the whole file, and the fault is logged.
                    context.Abort();
                    return CopyEnd.CoreBroke;
                }
                catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException)
                {
                    // A write that fails is the browser leaving, even before RequestAborted says so.
                    return CopyEnd.BrowserLeft;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            relayed?.Invoke(handedOn);
        }
    }

    /// <summary>Looks at a live stream's description as it passes (see <see cref="PumpAsync"/>).</summary>
    public delegate void Described(ReadOnlySpan<byte> description);

    /// <summary>One relay: the two sockets, one sender at a time on each, and how it ended.</summary>
    private sealed class SocketPair(WebSocket browser, WebSocket upstream, TimeProvider time) : IDisposable
    {
        /// <summary>Shown the media core's first message if it is a whole text message; then forgotten.</summary>
        public Described? OnDescribed { get; set; }

        public RelaySocketStats? Stats { get; init; }

        private readonly SemaphoreSlim _browserSend = new(1, 1);
        private readonly SemaphoreSlim _upstreamSend = new(1, 1);
        private readonly Lock _gate = new();
        private bool _browserCloseSent;
        private bool _upstreamCloseSent;
        private RelayEnd? _end;
        private int _code;
        private long _bytesToBrowser;
        private ITimer? _closeTimer;

        public async Task<RelayOutcome> RunAsync(CancellationToken aborted, CancellationToken ending, CancellationToken sessionEnded)
        {
            Task? endingTask = null;
            Task? sessionTask = null;
            try
            {
                using CancellationTokenRegistration lost = aborted.Register(() =>
                {
                    Ended(RelayEnd.BrowserLost, 1006);
                    DropBoth();
                });
                Task down = CopyAsync(fromUpstream: true);
                Task up = CopyAsync(fromUpstream: false);
                CancellationTokenRegistration end = ending.Register(() => endingTask = EndAsync(RelayEnd.Ended, GoingAway, null));
                CancellationTokenRegistration session = sessionEnded.Register(() => sessionTask = EndAsync(RelayEnd.SessionEnded, SessionEndedCode, "session ended"));
                try
                {
                    await Task.WhenAll(down, up).ConfigureAwait(false);
                }
                finally
                {
                    // Waits for a callback that is running; none starts after it.
                    await end.DisposeAsync().ConfigureAwait(false);
                    await session.DisposeAsync().ConfigureAwait(false);
                }

                if (endingTask is not null)
                {
                    await endingTask.ConfigureAwait(false);
                }

                if (sessionTask is not null)
                {
                    await sessionTask.ConfigureAwait(false);
                }
            }
            finally
            {
                ITimer? timer;
                lock (_gate)
                {
                    timer = _closeTimer;
                    _closeTimer = null;
                }

                timer?.Dispose();
            }

            lock (_gate)
            {
                return new RelayOutcome(_end ?? RelayEnd.Core, _code, _bytesToBrowser);
            }
        }

        /// <summary>After <see cref="RunAsync"/>: nothing sends any more by then.</summary>
        public void Dispose()
        {
            _browserSend.Dispose();
            _upstreamSend.Dispose();
        }

        private async Task CopyAsync(bool fromUpstream)
        {
            WebSocket from = fromUpstream ? upstream : browser;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(fromUpstream ? DownBufferBytes : UpBufferBytes);
            int size = fromUpstream ? DownBufferBytes : UpBufferBytes;

            // One time limit for this direction's sends, armed for each send and reset after it.
            using var limit = new CancellationTokenSource(Timeout.InfiniteTimeSpan, time);
            try
            {
                while (true)
                {
                    ValueWebSocketReceiveResult received;
                    try
                    {
                        // Never cancelled: a cancelled receive drops the socket, and a socket still to be closed must not be.
                        received = await from.ReceiveAsync(buffer.AsMemory(0, size), CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception error) when (error is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
                    {
                        await LostAsync(fromUpstream).ConfigureAwait(false);
                        return;
                    }

                    if (received.MessageType == WebSocketMessageType.Close)
                    {
                        await CloseReceivedAsync(fromUpstream, from.CloseStatus, from.CloseStatusDescription).ConfigureAwait(false);
                        return;
                    }

                    if (fromUpstream && OnDescribed is { } described)
                    {
                        // The first message only, and only a whole text one: the description.
                        OnDescribed = null;
                        if (received.MessageType == WebSocketMessageType.Text && received.EndOfMessage)
                        {
                            Look(described, buffer.AsSpan(0, received.Count));
                        }
                    }

                    long sendStarted = time.GetTimestamp();
                    if (fromUpstream)
                    {
                        Stats?.SendStarted(time.GetUtcNow());
                    }

                    bool sent = await SendAsync(toUpstream: !fromUpstream, buffer.AsMemory(0, received.Count), received.MessageType, received.EndOfMessage, limit).ConfigureAwait(false);
                    if (fromUpstream)
                    {
                        Stats?.SendEnded(received.Count, sent, time.GetElapsedTime(sendStarted));
                    }

                    if (!sent)
                    {
                        await LostAsync(!fromUpstream).ConfigureAwait(false);
                        return;
                    }

                    if (fromUpstream)
                    {
                        lock (_gate)
                        {
                            _bytesToBrowser += received.Count;
                        }
                    }
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        /// <summary>Whatever the look does, the relay goes on.</summary>
        private static void Look(Described described, ReadOnlySpan<byte> message)
        {
            try
            {
                described(message);
            }
#pragma warning disable CA1031 // A look at the description is never worth a viewer's video.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }

        /// <summary>Hands one part on. True when it was sent, or dropped because that side is closing; false when that side failed.</summary>
        private async Task<bool> SendAsync(bool toUpstream, ReadOnlyMemory<byte> data, WebSocketMessageType type, bool endOfMessage, CancellationTokenSource limit)
        {
            WebSocket to = toUpstream ? upstream : browser;
            SemaphoreSlim sending = toUpstream ? _upstreamSend : _browserSend;
            if (limit.IsCancellationRequested)
            {
                // A send of this direction ran out of time before: that side is gone.
                return CloseSent(toUpstream);
            }

            // Armed for this send and disarmed after it (CancelAfter with an infinite time, which
            // works whatever the clock; TryReset does not with a clock of a test's).
            limit.CancelAfter(SendTimeout);
            CancellationToken timeout = limit.Token;
            try
            {
                await sending.WaitAsync(timeout).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return CloseSent(toUpstream);
            }

            try
            {
                if (CloseSent(toUpstream))
                {
                    // That side is closing: what is still on its way to it is dropped.
                    return true;
                }

                await to.SendAsync(data, type, endOfMessage, timeout).ConfigureAwait(false);
                return true;
            }
            catch (Exception error) when (error is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
            {
                return CloseSent(toUpstream);
            }
            finally
            {
                sending.Release();
                limit.CancelAfter(Timeout.InfiniteTimeSpan);
            }
        }

        /// <summary>One side closed: its code goes to the other side at once, then the side that closed is answered.</summary>
        private async Task CloseReceivedAsync(bool fromUpstream, WebSocketCloseStatus? status, string? description)
        {
            // No status in the close (1005) cannot be sent on; it is a normal close.
            WebSocketCloseStatus code = status ?? WebSocketCloseStatus.NormalClosure;
            string? said = status is null ? null : description;
            Ended(fromUpstream ? RelayEnd.Core : RelayEnd.Browser, (int)code);
            StartCloseTimer();
            await SendCloseAsync(toUpstream: !fromUpstream, code, said).ConfigureAwait(false);
            await SendCloseAsync(toUpstream: fromUpstream, code, said).ConfigureAwait(false);
        }

        /// <summary>A side's connection broke (or would not take what was sent).</summary>
        private async Task LostAsync(bool upstreamSide)
        {
            if (!upstreamSide)
            {
                // Nobody is left to show the video to: the media core's connection is dropped at once.
                Ended(RelayEnd.BrowserLost, 1006);
                DropBoth();
                return;
            }

            Ended(RelayEnd.CoreLost, 1006);
            StartCloseTimer();
            upstream.Abort();
            await SendCloseAsync(toUpstream: false, (WebSocketCloseStatus)GoingAway, null).ConfigureAwait(false);
        }

        /// <summary>This side ends the relay: the code given to the browser (1001, or 4401 when its session ended), a normal close to the media core.</summary>
        private async Task EndAsync(RelayEnd why, int code, string? reason)
        {
            Ended(why, code);
            StartCloseTimer();
            await SendCloseAsync(toUpstream: false, (WebSocketCloseStatus)code, reason).ConfigureAwait(false);
            await SendCloseAsync(toUpstream: true, WebSocketCloseStatus.NormalClosure, null).ConfigureAwait(false);
        }

        private async Task SendCloseAsync(bool toUpstream, WebSocketCloseStatus code, string? description)
        {
            WebSocket to = toUpstream ? upstream : browser;
            SemaphoreSlim sending = toUpstream ? _upstreamSend : _browserSend;
            using var timeout = new CancellationTokenSource(CloseTimeout, time);
            try
            {
                await sending.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException)
            {
                to.Abort();
                return;
            }

            try
            {
                lock (_gate)
                {
                    if (toUpstream ? _upstreamCloseSent : _browserCloseSent)
                    {
                        return;
                    }

                    if (toUpstream)
                    {
                        _upstreamCloseSent = true;
                    }
                    else
                    {
                        _browserCloseSent = true;
                    }
                }

                if (to.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    await to.CloseOutputAsync(code, description, timeout.Token).ConfigureAwait(false);
                }
            }
            catch (Exception error) when (error is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
            {
                to.Abort();
            }
            finally
            {
                sending.Release();
            }
        }

        private bool CloseSent(bool toUpstream)
        {
            lock (_gate)
            {
                return toUpstream ? _upstreamCloseSent : _browserCloseSent;
            }
        }

        /// <summary>Keeps the first way the relay ended.</summary>
        private void Ended(RelayEnd end, int code)
        {
            lock (_gate)
            {
                if (_end is null)
                {
                    _end = end;
                    _code = code;
                }
            }
        }

        /// <summary>From the first close on, both sides have <see cref="CloseTimeout"/> to finish; then both are dropped.</summary>
        private void StartCloseTimer()
        {
            lock (_gate)
            {
                _closeTimer ??= time.CreateTimer(_ => DropBoth(), null, CloseTimeout, Timeout.InfiniteTimeSpan);
            }
        }

        private void DropBoth()
        {
            browser.Abort();
            upstream.Abort();
        }
    }
}
