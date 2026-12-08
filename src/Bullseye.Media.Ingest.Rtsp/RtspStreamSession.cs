using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Bullseye.Diagnostics;
using Microsoft.Extensions.Logging;
using Rtsp;
using Rtsp.Messages;
using Rtsp.Rtcp;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// One RTSP session for one stream of one camera: connect over TCP, log in, set up the
/// video track and one audio track, play, and deliver frames until the session ends.
/// It is used once; <see cref="RtspStreamReceiver"/> makes a new one for every reconnect
/// and opens the logging scope it runs in.
/// The handshake and the receive path run on the library's reader thread, one message at
/// a time. <see cref="RunAsync"/> only watches: it ends the session when the watchdog or
/// a handler says so, and tears the connection down.
/// Known limit: the library allocates a buffer of the announced Content-Length for every
/// RTSP message before reading it, so a hostile camera can make the process allocate up
/// to 2 GB with one header. Nothing here can bound that.
/// </summary>
internal sealed partial class RtspStreamSession : IDisposable
{
    private const int DefaultPort = 554;

    /// <summary>Saying goodbye must not hold up a stop: the request is small and either goes out at once or not at all.</summary>
    private const int TeardownSendTimeoutMilliseconds = 250;

    /// <summary>How long a stop waits for a send that is already in progress before it gives up on the goodbye.</summary>
    private static readonly TimeSpan TeardownGateWait = TimeSpan.FromMilliseconds(250);

    /// <summary>The SSRC this receiver reports under. It sends no media, so any constant will do.</summary>
    private const uint ReceiverSsrc = 0x42554C4C;

    private readonly RtspStreamOptions _options;
    private readonly RtspStreamTimelines _timelines;
    private readonly RtspStreamCallbacks _callbacks;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    /// <summary>The address without credentials: what goes on the wire and, redacted again, into logs.</summary>
    private readonly Uri _address;
    private readonly string _addressForLogs;
    private readonly NetworkCredential? _credentials;

    private readonly TaskCompletionSource<RtspSessionEnd> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _playing = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ChallengeSniffer _sniffer = new();

    /// <summary>
    /// Control channels that are owed a receiver report. They are sent by a task of their own,
    /// so a full socket never blocks the reader thread; when the queue is full a report is skipped.
    /// </summary>
    private readonly Channel<int> _receiverReports = Channel.CreateBounded<int>(
        new BoundedChannelOptions(8) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    /// <summary>Held while a message or packet is handled, so the caller's callbacks never run two at a time.</summary>
    private readonly Lock _deliveryGate = new();

    /// <summary>The library numbers requests and login counters without any locking of its own.</summary>
    private readonly Lock _sendGate = new();

    private SessionWatchdog? _watchdog;
    private TcpClient? _client;
    private IRtspTransport? _transport;
    private RtspListener? _listener;
    private RtspMediaReceiver? _media;
    private volatile bool _isPlaying;
    private volatile bool _over;

    public RtspStreamSession(
        RtspStreamOptions options,
        RtspStreamTimelines timelines,
        RtspStreamCallbacks callbacks,
        TimeProvider time,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timelines);
        ArgumentNullException.ThrowIfNull(callbacks);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _options = options;
        _timelines = timelines;
        _callbacks = callbacks;
        _time = time;
        _logger = logger;
        Uri stored = WithoutCredentials(options.Address);
        _addressForLogs = SecretRedactor.RedactAddress(stored);
        _credentials = CredentialsOf(options);

        // A camera that takes its login only in the query has it put back here, for the connection
        // alone; what is logged is the stored address with its placeholders.
        Uri filled = StreamLogin.Fill(stored, _credentials?.UserName, _credentials?.Password);

        // A login put into the path is written as the camera reads it (an '%' stays a '%'), but the
        // library writes the address into the request line with ToString(), which the Uri class
        // normalises ("%41" becomes "A", "50%off" becomes "50%25off"): the text goes out as it stands.
        _address = StreamLogin.HasPathPlaceholders(stored) ? new RawUri(filled.OriginalString) : filled;
        _sessionControl = _address;
    }

    /// <summary>
    /// When set, the session only asks for the description, with this <c>Require</c> header (the ONVIF backchannel's), and ends
    /// with <see cref="RtspEndReason.Described"/> once it has it: no OPTIONS before, no SETUP or PLAY after, so the camera plays
    /// nothing and no session is set up on it. The description is in <see cref="Description"/>.
    /// </summary>
    internal string? DescribeRequire { get; init; }

    /// <summary>
    /// The description a session that only asks for one was given (empty when the camera answered 551, an option it does not
    /// know); null until then, and for every other session.
    /// </summary>
    internal ReadOnlyMemory<byte>? Description { get; private set; }

    /// <summary>Stands in for the TCP connection in tests: returns the transport to talk through.</summary>
    internal Func<ChallengeSniffer, IRtspTransport>? ConnectOverride { get; init; }

    /// <summary>
    /// Runs the session to its end and says why it ended. It does not throw for anything
    /// the camera or the network does; cancelling ends it with <see cref="RtspEndReason.Canceled"/>.
    /// </summary>
    public async Task<RtspSessionEnd> RunAsync(CancellationToken cancellation)
    {
        _timelines.Restart();

        // Until PLAY is answered every RTSP answer feeds the watchdog; after that only video does.
        _watchdog = new SessionWatchdog(_time, _options.HandshakeTimeout);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        try
        {
            RtspSessionEnd? failed = await ConnectAsync(cancellation).ConfigureAwait(false);
            if (failed is not null)
            {
                return failed;
            }

            Task<RtspEndReason> watching = _watchdog.WaitAsync(() => _transport!.Connected, stop.Token);
            Task keepingAlive = KeepAliveAsync(stop.Token);
            Task reporting = SendReceiverReportsAsync(stop.Token);
            if (DescribeRequire is null && !Backchannel)
            {
                Send(new RtspRequestOptions { RtspUri = _address });
            }
            else
            {
                // A session that only asks for the description starts with it: no OPTIONS, no SETUP, no PLAY. A backchannel
                // session starts with it too, its Require header on.
                SendDescribe();
            }

            Task first = await Task.WhenAny(watching, _ended.Task).ConfigureAwait(false);
            RtspSessionEnd end;
            if (cancellation.IsCancellationRequested)
            {
                end = End(RtspEndReason.Canceled, "cancelled");
            }
            else if (first == _ended.Task)
            {
                end = await _ended.Task.ConfigureAwait(false);
            }
            else
            {
                RtspEndReason reason = await watching.ConfigureAwait(false);
                end = End(reason, reason != RtspEndReason.Timeout
                    ? "the connection was closed"
                    : _isPlaying
                        ? $"no video frame for {_watchdog.Silence.TotalSeconds:F1} s"
                        : $"no answer for {_watchdog.Silence.TotalSeconds:F1} s during the handshake");
            }

            // Only the watchdog's verdict on a stream that played and delivered nothing makes dropped
            // frames worth a warning: a session stopped or cut off early was not owed a keyframe yet.
            if (end.Reason == RtspEndReason.Timeout && _isPlaying && end.VideoFrames == 0 && _media is { FramesBeforeKeyframe: > 0 } media)
            {
                IngestLog.NoKeyframe(_logger, media.FramesBeforeKeyframe);
                IngestLog.NoKeyframeThrownAway(_logger, media.ThrownAway());
            }

            // Closing first frees anything still blocked on the socket, so stopping never waits for a send.
            await stop.CancelAsync().ConfigureAwait(false);
            Close();
            await Task.WhenAll(Quietly(watching), Quietly(keepingAlive), Quietly(reporting)).ConfigureAwait(false);
            return end;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return End(RtspEndReason.Canceled, "cancelled");
        }
        finally
        {
            Close();
        }
    }

    /// <summary>Closes the connection if <see cref="RunAsync"/> has not already done so.</summary>
    public void Dispose() => Close();

    private static Uri WithoutCredentials(Uri address) =>
        string.IsNullOrEmpty(address.UserInfo)
            ? address
            : new UriBuilder(address) { UserName = string.Empty, Password = string.Empty }.Uri;

    private static NetworkCredential? CredentialsOf(RtspStreamOptions options)
    {
        string? user = options.UserName;
        string? password = options.Password;
        if (user is null && !string.IsNullOrEmpty(options.Address.UserInfo))
        {
            string[] parts = options.Address.UserInfo.Split(':', 2);
            user = Uri.UnescapeDataString(parts[0]);
            password ??= parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : string.Empty;
        }

        return string.IsNullOrEmpty(user) ? null : new NetworkCredential(user, password ?? string.Empty);
    }

    /// <summary>
    /// Waits for one of the session's background tasks. Whatever it ended with, the session's
    /// end has already been decided and must stand: a fault here is logged, never rethrown.
    /// </summary>
    private async Task Quietly(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stopping these is how the session ends.
        }
#pragma warning disable CA1031 // A helper's failure must not replace the reason and frame count the session ended with.
        catch (Exception error)
#pragma warning restore CA1031
        {
            LogHelperFailed(error);
        }
    }

    /// <summary>Opens the TCP connection, bounded by the handshake timeout. Returns how it failed, or null.</summary>
    private async Task<RtspSessionEnd?> ConnectAsync(CancellationToken cancellation)
    {
        if (!string.Equals(_address.Scheme, "rtsp", StringComparison.OrdinalIgnoreCase))
        {
            return End(RtspEndReason.Unusable, $"the '{_address.Scheme}' scheme is not supported, only rtsp");
        }

        if (ConnectOverride is { } connect)
        {
            _transport = connect(_sniffer);
            StartListening();
            return null;
        }

        var client = new TcpClient { NoDelay = true };
        try
        {
            client.SendTimeout = (int)Math.Min(_options.HandshakeTimeout.TotalMilliseconds, int.MaxValue);
            using var timeout = new CancellationTokenSource(_options.HandshakeTimeout, _time);
            using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeout.Token);
            try
            {
                int port = _address.Port > 0 ? _address.Port : DefaultPort;
                if (_options.MayConnectTo is { } mayConnectTo)
                {
                    // Judged by what the name resolves to now, at every connect: only those addresses are dialled.
                    IPAddress[] allowed = [.. (await ResolveAsync(_address, both.Token).ConfigureAwait(false)).Where(mayConnectTo)];
                    if (allowed.Length == 0)
                    {
                        return End(RtspEndReason.Refused, NotAllowedDetail);
                    }

                    await client.ConnectAsync(allowed, port, both.Token).ConfigureAwait(false);
                }
                else
                {
                    await client.ConnectAsync(_address.Host, port, both.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                return End(RtspEndReason.Timeout, $"no answer to the connection attempt within {_options.HandshakeTimeout.TotalSeconds:F1} s");
            }
            catch (SocketException error)
            {
                return End(RtspEndReason.Refused, $"could not connect: {error.SocketErrorCode}");
            }

            _transport = new SniffingTransport(client, _sniffer);
            _client = client;
            client = null;
        }
        finally
        {
            client?.Dispose();
        }

        StartListening();
        return null;
    }

    /// <summary>What a session ends with when the camera's host resolves to no address it may connect to. Names no address.</summary>
    internal const string NotAllowedDetail = "the camera's address is not on a local network, so no connection was made";

    /// <summary>The addresses of the camera's host: a literal as it is (without IPv6 brackets), a name as it resolves now.</summary>
    private static async Task<IPAddress[]> ResolveAsync(Uri address, CancellationToken cancellation)
    {
        string host = address.Host.Trim('[', ']');
        return IPAddress.TryParse(host, out IPAddress? literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(host, cancellation).ConfigureAwait(false);
    }

    private void StartListening()
    {
        // No logger for the library: at Debug it prints whole requests, Authorization header included.
        _listener = new RtspListener(_transport!) { AutoReconnect = false };
        _listener.MessageReceived += OnMessage;
        _listener.DataReceived += OnData;
        _listener.Start();
        _watchdog!.PacketReceived();
        IngestLog.Connected(_logger, _addressForLogs);
    }

    /// <summary>Records why the session ends. The first reason wins.</summary>
    private RtspSessionEnd End(RtspEndReason reason, string detail)
    {
        _ended.TrySetResult(new RtspSessionEnd(reason, _media?.VideoFrames ?? 0, detail));
        return _ended.Task.Result;
    }

    private void OnData(object? sender, RtspChunkEventArgs e)
    {
        if (e.Message is not RtspData data)
        {
            return;
        }

        // The buffer is rented from a pool by the library and must go back whatever happens here.
        using (data)
        {
            lock (_deliveryGate)
            {
                if (!_over && !_ended.Task.IsCompleted)
                {
                    _media?.Receive(data.Channel, data.Data.Span);
                }
            }
        }
    }

    private void Send(RtspRequest request)
    {
        RtspListener? listener = _listener;
        if (listener is null)
        {
            return;
        }

        lock (_sendGate)
        {
            try
            {
                MarkBackchannel(request);
                Authorize(request);
                if (!listener.SendMessage(request))
                {
                    // The library found the connection gone and sent nothing. It raises no error for
                    // that; left alone, the session would wait for an answer until the watchdog fired.
                    string method = request.RequestTyped.ToString();
                    IngestLog.NotSent(_logger, method);
                    End(RtspEndReason.ClosedByCamera, $"{method} was not sent: the connection is gone");
                }
            }
            catch (Exception error) when (error is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
            {
                End(RtspEndReason.ClosedByCamera, $"sending {request.RequestTyped} failed: {error.GetType().Name}");
            }
        }
    }

    private async Task KeepAliveAsync(CancellationToken cancellation)
    {
        await _playing.Task.WaitAsync(cancellation).ConfigureAwait(false);
        while (true)
        {
            await Task.Delay(_keepAliveInterval, _time, cancellation).ConfigureAwait(false);
            RtspRequest request = _keepAliveByGetParameter ? new RtspRequestGetParameter() : new RtspRequestOptions();
            request.RtspUri = _sessionControl;
            NameSession(request);
            request.ContextData = KeepAliveMarker;
            Send(request);
            IngestLog.KeepAliveSent(_logger, _keepAliveByGetParameter ? "GET_PARAMETER" : "OPTIONS");
        }
    }

    /// <summary>
    /// Answers sender reports with an empty receiver report. Some cameras take the lack of
    /// any RTCP from the receiver as a dead client and stop the stream.
    /// </summary>
    private async Task SendReceiverReportsAsync(CancellationToken cancellation)
    {
        byte[] report = new byte[8];
        RtcpPacketUtil.WriteHeader(report, RtcpPacketUtil.RTCP_VERSION, false, 0, RtcpPacketUtil.RTCP_PACKET_TYPE_RECEIVER_REPORT, 1, ReceiverSsrc);
        await foreach (int channel in _receiverReports.Reader.ReadAllAsync(cancellation).ConfigureAwait(false))
        {
            lock (_sendGate)
            {
                try
                {
                    _listener?.SendData(channel, report);
                }
#pragma warning disable CA1031 // The library throws a bare System.Exception when the connection is gone; nothing it throws may fault this task.
                catch (Exception error)
#pragma warning restore CA1031
                {
                    // A report that cannot be sent means the connection is going or gone. The watchdog
                    // notices that and names it; this only keeps the session's other reasons intact.
                    LogHelperFailed(error);
                    End(RtspEndReason.ClosedByCamera, $"sending a receiver report failed: {error.GetType().Name}");
                }
            }
        }
    }

    /// <summary>
    /// Stops deliveries, says goodbye when there is a session to end, and closes the connection.
    /// Whoever calls it, and however often, it returns only once no callback of the caller's is
    /// running any more.
    /// </summary>
    private void Close()
    {
        _over = true;
        RtspListener? listener = Interlocked.Exchange(ref _listener, null);
        if (listener is not null)
        {
            listener.MessageReceived -= OnMessage;
            listener.DataReceived -= OnData;
            SayGoodbye(listener);
            try
            {
                // Closing the connection is also what frees a write that is stuck on a camera that stopped reading.
                listener.Dispose();
                _transport?.Close();
            }
            catch (Exception error) when (error is IOException or SocketException or ObjectDisposedException)
            {
                LogCloseFailed(error);
            }
        }

        // With the socket closed nothing new arrives. Taking the lock waits for a callback that is
        // still running; after it, the frame in progress can give its pooled buffers back.
        lock (_deliveryGate)
        {
            _media?.Dispose();
        }
    }

    /// <summary>
    /// Sends TEARDOWN if that can be done at once. A send already stuck inside the send lock would
    /// hold a stop up for its whole timeout, so the lock is waited for only briefly, and the
    /// goodbye is skipped when it does not come free: the camera drops the session by itself.
    /// </summary>
    private void SayGoodbye(RtspListener listener)
    {
        if (_sessionId is null || _transport?.Connected != true)
        {
            return;
        }

        if (!_sendGate.TryEnter(TeardownGateWait))
        {
            IngestLog.TeardownSkipped(_logger);
            return;
        }

        try
        {
            if (_client is { } client)
            {
                client.SendTimeout = TeardownSendTimeoutMilliseconds;
            }

            var teardown = new RtspRequestTeardown { RtspUri = _sessionControl };
            NameSession(teardown);
            MarkBackchannel(teardown);
            Authorize(teardown);
            listener.SendMessage(teardown);
        }
        catch (Exception error) when (error is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
        {
            LogCloseFailed(error);
        }
        finally
        {
            _sendGate.Exit();
        }
    }

    private void LogCloseFailed(Exception error)
    {
        if (_logger.IsEnabled(LogLevel.Debug))
        {
            string reason = error.GetType().Name;
            IngestLog.CloseFailed(_logger, reason);
        }
    }

    private void LogHelperFailed(Exception error)
    {
        if (_logger.IsEnabled(LogLevel.Debug))
        {
            string reason = error.GetType().Name;
            IngestLog.HelperFailed(_logger, reason);
        }
    }
}
