using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Host.Talk;
using Bullseye.Security;

namespace Bullseye.Media.Host;

/// <summary>
/// The talk socket (Phase 1e, talk; D15): <c>GET /talk/{camera}</c> over a WebSocket, ticket use <c>talk</c> for the camera's
/// <see cref="MediaTicket.TalkStream"/>. The browser first sends the text <c>{"sampleRate":16000}</c>, then binary messages of 20 ms of
/// 16 kHz mono signed 16-bit little-endian PCM, 640 bytes each, with no header. Each frame is encoded in the camera's codec and rate
/// (<see cref="TalkEncoder"/>) and sent to its speaker on its talk line (<see cref="TalkLines"/>).
/// <list type="bullet">
/// <item>Before the upgrade: 404 for a camera id that is none, 401 for a ticket that is not for exactly this, 400 for a plain request.</item>
/// <item>After it, turned away before the talk is taken: <see cref="CloseNoTalk"/> (4004) when the camera takes no talk;
/// <see cref="CloseBusy"/> (4009) when someone talks on the camera already (one talker per camera). Once taken:
/// <see cref="CloseSpeakerLost"/> (4010) when the camera's speaker cannot be reached; <see cref="CloseNotAFrame"/> for a first message that is not the
/// sample rate, or a frame that is not 640 bytes of binary; a normal close (1000) after <see cref="Idle"/> with no frame, or when the
/// browser closes. 1001 when the media core stops.</item>
/// </list>
/// While the way to the camera's speaker opens, up to <see cref="OpeningFrames"/> frames (1 s) are held and then sent in order. Once it is
/// open, at most <see cref="QueuedFrames"/> frames wait; a camera that takes them more slowly has the oldest dropped, so a slow camera
/// never grows memory.
/// </summary>
public static class TalkEndpoint
{
    /// <summary>The camera takes no talk: the talk was turned away before it was taken.</summary>
    public const int CloseNoTalk = LiveSession.CloseNoStream;

    /// <summary>Someone talks on the camera already: one talker per camera. The talk was turned away before it was taken.</summary>
    public const int CloseBusy = 4009;

    /// <summary>
    /// The talk was taken, and then the camera's speaker could not be reached (it did not open, or it went). Unlike 4004 and 4009, a
    /// talk that ends so was a talk: the control host audits it as a session.
    /// </summary>
    public const int CloseSpeakerLost = 4010;

    /// <summary>A message the talk socket does not take: a first message that is not the sample rate, or a frame not 640 bytes of binary.</summary>
    public const int CloseNotAFrame = (int)WebSocketCloseStatus.InvalidPayloadData;

    /// <summary>How many frames may wait between the socket and the camera, once its speaker is open and taking them, before the oldest is dropped.</summary>
    public const int QueuedFrames = 8;

    /// <summary>
    /// How many frames are held while the way to the speaker opens (a backchannel's RTSP handshake, or the audio API's digest round
    /// trip): 1 s, 50 frames of 640 bytes, 32 KB. A press after the 5 s linger opens it again, and without this the first syllable of
    /// every such press was dropped. A speaker slower than this to open has the oldest beyond it dropped.
    /// </summary>
    public const int OpeningFrames = 50;

    /// <summary>A talk ends after this long with no frame (D15: 2 s). No setting holds it (SettingCatalog has no talk setting).</summary>
    public static readonly TimeSpan Idle = TimeSpan.FromSeconds(2);

    /// <summary>The longest a first message may be: <c>{"sampleRate":16000}</c> with room to spare.</summary>
    private const int MaxFirstMessageBytes = 256;

    public static void Map(IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapGet("/talk/{camera}", TalkAsync);
    }

    private static async Task TalkAsync(HttpContext context)
    {
        string camera = (string)context.Request.RouteValues["camera"]!;
        if (!SegmentPath.IsValidCameraId(camera))
        {
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status404NotFound, "There is no such camera.").ConfigureAwait(false);
            return;
        }

        IServiceProvider services = context.RequestServices;
        if (!MediaEndpoints.Allowed(context, services.GetRequiredService<MediaTicketSigner>(), camera, MediaTicket.TalkStream, MediaTicket.UseTalk))
        {
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status401Unauthorized, "The media ticket is missing, expired or for something else.").ConfigureAwait(false);
            return;
        }

        if (!context.WebSockets.IsWebSocketRequest)
        {
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status400BadRequest, "Talk is taken over a WebSocket.").ConfigureAwait(false);
            return;
        }

        ILogger logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host");
        TimeProvider time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        TalkLines lines = services.GetRequiredService<TalkLines>();
        CoreTalk? talk = services.GetRequiredService<MediaCore>().Snapshot().Configuration.Cameras
            .FirstOrDefault(each => string.Equals(each.Id, camera, StringComparison.Ordinal))?.Talk;

        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        if (talk is null)
        {
            HostLog.TalkRefused(logger, camera, CloseNoTalk, "the camera takes no talk");
            await MediaEndpoints.TurnAwayAsync(socket, CloseNoTalk).ConfigureAwait(false);
            return;
        }

        if (lines.TryClaim(camera) is not { } line)
        {
            HostLog.TalkRefused(logger, camera, CloseBusy, "someone talks on the camera already");
            await MediaEndpoints.TurnAwayAsync(socket, CloseBusy).ConfigureAwait(false);
            return;
        }

        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(
            context.RequestAborted,
            services.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? CancellationToken.None);
        try
        {
            var session = new TalkSession(socket, line, talk, camera, time, logger);
            await session.RunAsync(stopping.Token).ConfigureAwait(false);
        }
        finally
        {
            await line.ReleaseAsync().ConfigureAwait(false);
        }
    }

    /// <summary>One talker's socket, from its first message to its close.</summary>
    private sealed class TalkSession(WebSocket socket, TalkLine line, CoreTalk talk, string camera, TimeProvider time, ILogger logger)
    {
        private readonly byte[] _buffer = new byte[TalkEncoder.FrameBytes + 1];
        private Channel<byte[]> _frames = null!;
        private Task<(WebSocketMessageType Type, int Length)?>? _reading;
        private long _openedAfter = -1;
        private long _taken;
        private long _received;
        private long _dropped;

        public async Task RunAsync(CancellationToken stopping)
        {
            _frames = Channel.CreateBounded<byte[]>(
                new BoundedChannelOptions(OpeningFrames) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = false, SingleWriter = true },
                _ => Interlocked.Increment(ref _dropped));
            using var pumping = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            Task<string?> pump = PumpAsync(pumping.Token);
            int code;
            try
            {
                code = await ReceiveAsync(pump, stopping).ConfigureAwait(false);
            }
            finally
            {
                _frames.Writer.TryComplete();
            }

            HostLog.TalkRead(logger, camera, _received);

            // The frames already taken still go to the camera; a speaker that cannot be reached ends the talk at once.
            string? failure = await pump.ConfigureAwait(false);
            if (failure is not null)
            {
                code = CloseSpeakerLost;
                HostLog.TalkSenderFailed(logger, camera, failure);
            }

            await CloseAsync(code, stopping).ConfigureAwait(false);
            long dropped = Interlocked.Read(ref _dropped);
            HostLog.TalkEnded(logger, camera, code, _received, dropped);
        }

        /// <summary>
        /// Reads the socket until the talk is over, and says the close code to end it with. A read still waiting (the talk went idle, or the
        /// speaker could not be reached) is left in <see cref="_reading"/>: cancelling it would abort the socket.
        /// </summary>
        private async Task<int> ReceiveAsync(Task<string?> pump, CancellationToken stopping)
        {
            bool first = true;
            while (true)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                Task<(WebSocketMessageType Type, int Length)?> reading = ReadMessageAsync(stopping);
                _reading = reading;
                Task waiting = Task.Delay(Idle, time, idle.Token);
                Task done = await Task.WhenAny(reading, waiting, pump).ConfigureAwait(false);
                await idle.CancelAsync().ConfigureAwait(false);
                if (done == pump)
                {
                    return CloseSpeakerLost;
                }

                if (done == waiting && !reading.IsCompleted)
                {
                    return stopping.IsCancellationRequested ? (int)WebSocketCloseStatus.EndpointUnavailable : (int)WebSocketCloseStatus.NormalClosure;
                }

                _reading = null;
                (WebSocketMessageType Type, int Length)? message;
                try
                {
                    message = await reading.ConfigureAwait(false);
                }
                catch (Exception error) when (error is WebSocketException or OperationCanceledException or IOException)
                {
                    return (int)WebSocketCloseStatus.EndpointUnavailable;
                }

                if (message is not { } read)
                {
                    // The browser closed: its close is answered with a normal one.
                    return (int)WebSocketCloseStatus.NormalClosure;
                }

                if (first)
                {
                    first = false;
                    if (read.Type != WebSocketMessageType.Text || !IsSampleRate(_buffer.AsSpan(0, read.Length)))
                    {
                        return CloseNotAFrame;
                    }

                    continue;
                }

                if (read.Type != WebSocketMessageType.Binary || read.Length != TalkEncoder.FrameBytes)
                {
                    return CloseNotAFrame;
                }

                _received++;
                if (!_frames.Writer.TryWrite(_buffer.AsSpan(0, read.Length).ToArray()))
                {
                    return CloseSpeakerLost;
                }

                Trim();
            }
        }

        /// <summary>
        /// Once the speaker is open, keeps at most <see cref="QueuedFrames"/> waiting beyond what was held while it opened (which is sent in
        /// order); the oldest go first. While it opens, the queue itself holds up to <see cref="OpeningFrames"/>.
        /// </summary>
        private void Trim()
        {
            if (!line.IsOpen)
            {
                return;
            }

            if (_openedAfter < 0)
            {
                // Every frame before this one came while the speaker opened.
                _openedAfter = _received - 1;
            }

            long held = Math.Max(0, _openedAfter - Interlocked.Read(ref _taken));
            while (_frames.Reader.Count > QueuedFrames + held && _frames.Reader.TryRead(out _))
            {
                Interlocked.Increment(ref _dropped);
            }
        }

        /// <summary>
        /// One whole message into the buffer: its type and length, or null when the browser closed. A message longer than a frame is read
        /// no further than one byte past it, and comes back with that length (which is not a frame's).
        /// </summary>
        private async Task<(WebSocketMessageType Type, int Length)?> ReadMessageAsync(CancellationToken stopping)
        {
            int length = 0;
            while (true)
            {
                ValueWebSocketReceiveResult result = await socket.ReceiveAsync(_buffer.AsMemory(length), stopping).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return null;
                }

                length += result.Count;
                if (result.EndOfMessage || length >= _buffer.Length)
                {
                    return (result.MessageType, length);
                }
            }
        }

        /// <summary>Takes frames off the queue, encodes them and sends them on the line. Null when it ran out of frames; else why it stopped.</summary>
        private async Task<string?> PumpAsync(CancellationToken stopping)
        {
            var encoder = new TalkEncoder(talk.Codec, talk.SampleRate, talk.VolumePercent);
            try
            {
                await foreach (byte[] frame in _frames.Reader.ReadAllAsync(stopping).ConfigureAwait(false))
                {
                    Interlocked.Increment(ref _taken);
                    await line.SendAsync(talk, encoder.Encode(frame), stopping).ConfigureAwait(false);
                }

                return null;
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                return null;
            }
            catch (IOException error)
            {
                return error.InnerException?.GetType().Name ?? error.GetType().Name;
            }
        }

        /// <summary>
        /// Closes with <paramref name="code"/> and waits, within <see cref="MediaEndpoints.CloseTimeout"/>, for the browser's answer. With a
        /// read still waiting, the close is sent on its own and that read takes the answer.
        /// </summary>
        private async Task CloseAsync(int code, CancellationToken stopping)
        {
            using var timeout = new CancellationTokenSource(MediaEndpoints.CloseTimeout);
            try
            {
                if (_reading is { } pending)
                {
                    if (socket.State == WebSocketState.Open)
                    {
                        await socket.CloseOutputAsync((WebSocketCloseStatus)code, statusDescription: null, timeout.Token).ConfigureAwait(false);
                    }

                    // What the browser still sends before its close is read and let go.
                    while (await pending.WaitAsync(timeout.Token).ConfigureAwait(false) is not null && socket.State == WebSocketState.CloseSent)
                    {
                        pending = ReadMessageAsync(stopping);
                    }
                }
                else if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    await socket.CloseAsync((WebSocketCloseStatus)code, statusDescription: null, timeout.Token).ConfigureAwait(false);
                }
            }
            catch (Exception error) when (error is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException)
            {
                // The browser went already, or did not answer in time: the connection is dropped.
                socket.Abort();
            }
        }

        private static bool IsSampleRate(ReadOnlySpan<byte> json)
        {
            try
            {
                var reader = new Utf8JsonReader(json);
                using JsonDocument document = JsonDocument.ParseValue(ref reader);
                return json.Length <= MaxFirstMessageBytes
                    && document.RootElement.ValueKind == JsonValueKind.Object
                    && document.RootElement.TryGetProperty("sampleRate", out JsonElement rate)
                    && rate.TryGetInt32(out int value)
                    && value == TalkEncoder.InputRate;
            }
            catch (JsonException)
            {
                return false;
            }
        }
    }
}
