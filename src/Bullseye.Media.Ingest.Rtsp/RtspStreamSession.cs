using System.Net;
using System.Net.Sockets;
using Bullseye.Diagnostics;
using Microsoft.Extensions.Logging;
using Rtsp;
using Rtsp.Messages;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// One RTSP session for one stream of one camera: connect over TCP, log in, set up the
/// video track and one audio track, play, and deliver frames until the session ends.
/// It is used once; <see cref="RtspStreamReceiver"/> makes a new one for every reconnect.
/// The handshake and the receive path run on the library's reader thread, one message at
/// a time. <see cref="RunAsync"/> only watches: it ends the session when the watchdog or
/// a handler says so, and tears the connection down.
/// </summary>
public sealed partial class RtspStreamSession : IDisposable
{
    private const int DefaultPort = 554;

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

    /// <summary>Held while a callback runs and while the session closes, so nothing is delivered after it ended.</summary>
    private readonly Lock _deliveryGate = new();

    /// <summary>The library numbers requests and login counters without any locking of its own.</summary>
    private readonly Lock _sendGate = new();

    private SessionWatchdog? _watchdog;
    private RtspTcpTransport? _transport;
    private RtspListener? _listener;
    private long _startedAt;
    private long _videoFrames;
    private bool _over;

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
        _address = WithoutCredentials(options.Address);
        _addressForLogs = SecretRedactor.RedactAddress(_address);
        _credentials = CredentialsOf(options);
        _sessionControl = _address;
    }

    /// <summary>
    /// Runs the session to its end and says why it ended. It does not throw for anything
    /// the camera or the network does; cancelling ends it with <see cref="RtspEndReason.Canceled"/>.
    /// </summary>
    public async Task<RtspSessionEnd> RunAsync(CancellationToken cancellation)
    {
        using IDisposable? scope = _logger.BeginScope(RtspStreamReceiver.LogScope(_options));
        _startedAt = _time.GetTimestamp();
        _timelines.Restart();
        _watchdog = new SessionWatchdog(_time, _options.SilenceTimeout);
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
            Send(new RtspRequestOptions { RtspUri = _address });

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
                end = End(reason, reason == RtspEndReason.Timeout
                    ? $"no packet for {_watchdog.Silence.TotalSeconds:F1} s"
                    : "the connection was closed");
            }

            await stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(Quietly(watching), Quietly(keepingAlive)).ConfigureAwait(false);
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

    private static async Task Quietly(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stopping these is how the session ends.
        }
    }

    /// <summary>Opens the TCP connection, bounded by the silence timeout. Returns how it failed, or null.</summary>
    private async Task<RtspSessionEnd?> ConnectAsync(CancellationToken cancellation)
    {
        if (!string.Equals(_address.Scheme, "rtsp", StringComparison.OrdinalIgnoreCase))
        {
            return End(RtspEndReason.Unusable, $"the '{_address.Scheme}' scheme is not supported, only rtsp");
        }

        var client = new TcpClient { NoDelay = true };
        try
        {
            client.SendTimeout = (int)Math.Min(_options.SilenceTimeout.TotalMilliseconds, int.MaxValue);
            using var timeout = new CancellationTokenSource(_options.SilenceTimeout, _time);
            using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeout.Token);
            try
            {
                await client.ConnectAsync(_address.Host, _address.Port > 0 ? _address.Port : DefaultPort, both.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                return End(RtspEndReason.Timeout, $"no answer to the connection attempt within {_options.SilenceTimeout.TotalSeconds:F1} s");
            }
            catch (SocketException error)
            {
                return End(RtspEndReason.Refused, $"could not connect: {error.SocketErrorCode}");
            }

            _transport = new RtspTcpTransport(client);
            client = null;
        }
        finally
        {
            client?.Dispose();
        }

        // No logger for the library: at Debug it prints whole requests, Authorization header included.
        _listener = new RtspListener(_transport) { AutoReconnect = false };
        _listener.MessageReceived += OnMessage;
        _listener.DataReceived += OnData;
        _listener.Start();
        _watchdog!.PacketReceived();
        IngestLog.Connected(_logger, _addressForLogs);
        return null;
    }

    /// <summary>Records why the session ends. The first reason wins.</summary>
    private RtspSessionEnd End(RtspEndReason reason, string detail)
    {
        _ended.TrySetResult(new RtspSessionEnd(reason, Interlocked.Read(ref _videoFrames), detail));
        return _ended.Task.Result;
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
                Authorize(request);
                listener.SendMessage(request);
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
            request.Session = _sessionId;
            request.ContextData = KeepAliveMarker;
            Send(request);
            IngestLog.KeepAliveSent(_logger, _keepAliveByGetParameter ? "GET_PARAMETER" : "OPTIONS");
        }
    }

    /// <summary>Closes the connection if <see cref="RunAsync"/> has not already done so.</summary>
    public void Dispose() => Close();

    /// <summary>Stops deliveries, says goodbye when there is a session to end, and closes the connection.</summary>
    private void Close()
    {
        lock (_deliveryGate)
        {
            _over = true;
        }

        RtspListener? listener = Interlocked.Exchange(ref _listener, null);
        if (listener is null)
        {
            return;
        }

        listener.MessageReceived -= OnMessage;
        listener.DataReceived -= OnData;
        try
        {
            if (_sessionId is not null && _transport?.Connected == true)
            {
                lock (_sendGate)
                {
                    var teardown = new RtspRequestTeardown { RtspUri = _sessionControl, Session = _sessionId };
                    Authorize(teardown);
                    listener.SendMessage(teardown);
                }
            }
        }
        catch (Exception error) when (error is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
        {
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                string reason = error.GetType().Name;
                IngestLog.CloseFailed(_logger, reason);
            }
        }

        try
        {
            listener.Dispose();
            _transport?.Dispose();
        }
        catch (Exception error) when (error is IOException or SocketException or ObjectDisposedException)
        {
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                string reason = error.GetType().Name;
                IngestLog.CloseFailed(_logger, reason);
            }
        }
    }
}
