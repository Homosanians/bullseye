using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Host.Hosting;
using Bullseye.Security;
using Grpc.Core;
using Grpc.Net.Client;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// The control host's side of the link to the AI host (D5, D6, D21). The same calls go one of two ways:
/// <list type="bullet">
/// <item><b>On this box</b> (the default), the Unix socket <see cref="ControlOptions.AiSocket"/>. Every connection is checked before a
/// byte is sent: the kernel's word on the peer (<c>SO_PEERCRED</c>) must name this user and the process the supervisor's pid file names
/// as the AI host. There is no TLS on the socket.</item>
/// <item><b>On another machine</b>, <see cref="ControlOptions.AiAddress"/> with mutual TLS: this end presents the box's shared identity
/// and accepts only the AI host's own certificate, pinned by its public part in the key directory (<see cref="AiIdentity.PinFileName"/>).</item>
/// </list>
/// Every call carries the control host's identity token (<see cref="SharedIdentity.ControlToken"/>). Nothing is dialled while
/// <see cref="AnalysisSupervisorMarker.IsWanted"/> is false: the check is in the connection itself, so no call can get round it.
/// Every unary call is bounded by <see cref="CallTimeout"/> on the injected clock. No exception or log line names the address.
/// </summary>
public sealed class AiHostClient : IAiHost, IAsyncDisposable
{
    /// <summary>How long a call may take before the AI host counts as not answering.</summary>
    public static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(10);

    /// <summary>The first wait before the link is dialled again; it doubles up to <see cref="LongestBackoff"/>.</summary>
    public static readonly TimeSpan FirstBackoff = TimeSpan.FromSeconds(1);

    public static readonly TimeSpan LongestBackoff = TimeSpan.FromSeconds(30);

    private readonly AnalysisSupervisorMarker _marker;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly string _keys;
    private readonly string? _socket;
    private readonly string _pidFile;
    private readonly string _token;
    private readonly X509Certificate2? _shared;
    private readonly SocketsHttpHandler _handler;
    private readonly GrpcChannel _channel;
    private readonly AiHostControl.AiHostControlClient _client;
    private int _connected;
    private long _appliedVersion;

    /// <param name="options">Where the AI host is, the key directory, and the supervisor's pid file.</param>
    /// <param name="marker">Whether a camera uses the detector; nothing is dialled while it says no.</param>
    /// <param name="time">The clock of the time limits and the backoff.</param>
    /// <param name="loggers">Where the link logs; the gRPC client logs there too.</param>
    /// <param name="meter">The process's meter: <c>bullseye.control.ai.connected</c> and <c>bullseye.control.ai.applied_version</c>.</param>
    public AiHostClient(ControlOptions options, AnalysisSupervisorMarker marker, TimeProvider time, ILoggerFactory loggers, Meter meter)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(marker);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(loggers);
        ArgumentNullException.ThrowIfNull(meter);
        _marker = marker;
        _time = time;
        _logger = loggers.CreateLogger(ControlLog.AiCategory);
        _keys = options.Keys;
        _pidFile = options.AiPidFile;
        _token = SharedIdentity.ControlToken(Path.Combine(options.Keys, SharedIdentity.FileName), time);
        Uri address;
        if (options.AiAddress is { } remote)
        {
            address = remote;
            _shared = SharedIdentity.LoadOrCreate(Path.Combine(options.Keys, SharedIdentity.FileName), time);
        }
        else
        {
            address = new Uri("http://localhost");
            _socket = options.AiSocket;
        }

        _handler = new SocketsHttpHandler
        {
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(5),
            ConnectCallback = ConnectAsync,
        };
        if (_shared is not null)
        {
            _handler.SslOptions = new SslClientAuthenticationOptions
            {
                ClientCertificates = [_shared],
                RemoteCertificateValidationCallback = (_, presented, _, _) => IsTheAiHost(presented),
            };
        }

        _channel = GrpcChannel.ForAddress(address, new GrpcChannelOptions
        {
            HttpHandler = _handler,
            DisposeHttpClient = false,
            LoggerFactory = loggers,
            ThrowOperationCanceledOnCancellation = true,
        });
        _client = new AiHostControl.AiHostControlClient(_channel);
        meter.CreateObservableGauge("bullseye.control.ai.connected", () => Volatile.Read(ref _connected), "{link}", "1 while the control host watches the AI host's results, else 0.");
        meter.CreateObservableGauge("bullseye.control.ai.applied_version", () => Interlocked.Read(ref _appliedVersion), "{version}", "The analysis configuration version the AI host last said is in force; 0 before the first.");
    }

    public event Action? Connected;

    /// <summary>How a peer's credentials are read: the kernel's <see cref="PeerCredentials.Read"/> unless a test names another.</summary>
    internal Func<Socket, PeerCredentials> ReadPeer { get; init; } = PeerCredentials.Read;

    /// <summary>The user the peer must be: this process's own when null.</summary>
    internal uint? ExpectedUid { get; init; }

    /// <summary>Called at every dial, before the connection is opened: a test counts with it.</summary>
    internal Action? Dialling { get; init; }

    public async Task<ApplyAnalysisReply> ApplyAsync(AnalysisConfiguration configuration, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        RequireWanted();
        ApplyAnalysisReply reply = await CallAsync(options => _client.ApplyAsync(configuration, options), cancellation).ConfigureAwait(false);
        Interlocked.Exchange(ref _appliedVersion, reply.AppliedVersion);
        return reply;
    }

    public async Task<AiStatusReply?> StatusAsync(CancellationToken cancellation)
    {
        if (!_marker.IsWanted)
        {
            return null;
        }

        try
        {
            return await CallAsync(options => _client.GetStatusAsync(new AiStatusRequest(), options), cancellation).ConfigureAwait(false);
        }
        catch (AiHostUnavailableException)
        {
            return null;
        }
    }

    public async Task TriggerAsync(string cameraId, DateTimeOffset until, string source, string kind, CancellationToken cancellation)
    {
        ArgumentException.ThrowIfNullOrEmpty(cameraId);
        if (!_marker.IsWanted)
        {
            return;
        }

        var request = new TriggerRequest { CameraId = cameraId, UntilUnixMs = until.ToUnixTimeMilliseconds(), Source = source ?? string.Empty, Kind = kind ?? string.Empty };
        await CallAsync(options => _client.TriggerAsync(request, options), cancellation).ConfigureAwait(false);
    }

    public async Task SetPtzStateAsync(string cameraId, bool atHome, bool moving, CancellationToken cancellation)
    {
        ArgumentException.ThrowIfNullOrEmpty(cameraId);
        if (!_marker.IsWanted)
        {
            return;
        }

        var request = new PtzStateRequest { CameraId = cameraId, AtHome = atHome, Moving = moving, AtUnixMs = _time.GetUtcNow().ToUnixTimeMilliseconds() };
        await CallAsync(options => _client.SetPtzStateAsync(request, options), cancellation).ConfigureAwait(false);
    }

    public async IAsyncEnumerable<AnalysisResult> WatchAsync([EnumeratorCancellation] CancellationToken cancellation)
    {
        TimeSpan backoff = FirstBackoff;
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!_marker.IsWanted)
            {
                // No camera uses the detector: nothing is dialled until one does.
                await _marker.WhenWantedAsync(cancellation).ConfigureAwait(false);
                backoff = FirstBackoff;
                continue;
            }

            // The link lives only while a camera uses the detector: the last one turned off closes it, local or remote.
            var link = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _marker.WantedToken);
            AsyncServerStreamingCall<AnalysisResult>? call = null;
            try
            {
                // The status first: an answer says the link is up before any result comes, so the configuration can go at once.
                AiStatusReply status = await CallAsync(options => _client.GetStatusAsync(new AiStatusRequest(), options), link.Token).ConfigureAwait(false);
                call = _client.WatchResults(new WatchResultsRequest(), Options(link.Token));
                ControlLog.AiHostLinked(_logger, status.StartId);
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                // No camera uses the detector any more: back to waiting for one, without a backoff.
                call?.Dispose();
                link.Dispose();
                continue;
            }
            catch (AiHostUnavailableException error)
            {
                call?.Dispose();
                link.Dispose();
                ControlLog.AiHostLost(_logger, (error.InnerException ?? error).GetType().Name, backoff.TotalSeconds);
                await Task.Delay(backoff, _time, cancellation).ConfigureAwait(false);
                backoff = Next(backoff);
                continue;
            }

            Volatile.Write(ref _connected, 1);
            Connected?.Invoke();
            backoff = FirstBackoff;
            string? ended = "end of stream";
            try
            {
                while (true)
                {
                    bool more;
                    try
                    {
                        more = await call.ResponseStream.MoveNext(link.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                    {
                        // Closed because no camera uses the detector: not a loss.
                        ended = null;
                        more = false;
                    }
                    catch (RpcException error) when (!cancellation.IsCancellationRequested)
                    {
                        ended = link.IsCancellationRequested ? null : error.StatusCode.ToString();
                        more = false;
                    }

                    if (!more)
                    {
                        break;
                    }

                    yield return call.ResponseStream.Current;
                }
            }
            finally
            {
                Volatile.Write(ref _connected, 0);
                call.Dispose();
                link.Dispose();
            }

            if (ended is null)
            {
                continue;
            }

            ControlLog.AiHostLost(_logger, ended, backoff.TotalSeconds);
            await Task.Delay(backoff, _time, cancellation).ConfigureAwait(false);
            backoff = Next(backoff);
        }
    }

    public ValueTask DisposeAsync()
    {
        _channel.Dispose();
        _handler.Dispose();
        _shared?.Dispose();
        return ValueTask.CompletedTask;
    }

    private static TimeSpan Next(TimeSpan backoff) => backoff * 2 < LongestBackoff ? backoff * 2 : LongestBackoff;

    private void RequireWanted()
    {
        if (!_marker.IsWanted)
        {
            throw new AiHostUnavailableException("No camera uses the detector, so the AI host is not dialled.");
        }
    }

    private CallOptions Options(CancellationToken cancellation) =>
        new(headers: new Metadata { { "authorization", "Bearer " + _token } }, cancellationToken: cancellation);

    private async Task<T> CallAsync<T>(Func<CallOptions, AsyncUnaryCall<T>> call, CancellationToken cancellation)
    {
        // The limit is a cancellation on the injected clock, not a gRPC deadline, which is a point on the wall clock.
        using var timeout = new CancellationTokenSource(CallTimeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeout.Token);
        try
        {
            using AsyncUnaryCall<T> running = call(Options(linked.Token));
            return await running.ResponseAsync.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellation.IsCancellationRequested)
        {
            throw new AiHostUnavailableException("The AI host did not answer in time.");
        }
        catch (RpcException error)
        {
            // The status detail of a failed connection names the endpoint: it stays in the inner exception.
            throw new AiHostUnavailableException($"The AI host did not answer ({error.StatusCode}).", error);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or AuthenticationException)
        {
            throw new AiHostUnavailableException("The AI host did not answer.", error);
        }
    }

    /// <summary>Every connection of the link, local or remote: refused here while no camera uses the detector.</summary>
    private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellation)
    {
        if (!_marker.IsWanted)
        {
            throw new AiHostUnavailableException("No camera uses the detector, so the AI host is not dialled.");
        }

        Dialling?.Invoke();
        if (_socket is null)
        {
            var tcp = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await tcp.ConnectAsync(context.DnsEndPoint, cancellation).ConfigureAwait(false);
                return new NetworkStream(tcp, ownsSocket: true);
            }
            catch
            {
                tcp.Dispose();
                throw;
            }
        }

        var unix = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await unix.ConnectAsync(new UnixDomainSocketEndPoint(_socket), cancellation).ConfigureAwait(false);
            if (!IsTheAiHostProcess(unix, out string reason))
            {
                ControlLog.AiHostRefused(_logger, reason);
                throw new AiHostUnavailableException("The process on the AI host's socket is not the AI host.");
            }

            return new NetworkStream(unix, ownsSocket: true);
        }
        catch
        {
            unix.Dispose();
            throw;
        }
    }

    /// <summary>The peer check of the socket: this user, and the process the supervisor started as the AI host. Refused when it cannot be told.</summary>
    private bool IsTheAiHostProcess(Socket socket, out string reason)
    {
        try
        {
            PeerCredentials peer = ReadPeer(socket);
            uint uid = ExpectedUid ?? PeerCredentials.CurrentUid();
            if (PeerCredentials.IsAllowed(peer, uid, PeerCredentials.ReadPidFile(_pidFile)))
            {
                reason = string.Empty;
                return true;
            }

            reason = "the peer on the socket is not the process the supervisor's pid file names as the AI host";
            return false;
        }
        catch (Exception error) when (error is SocketException or PlatformNotSupportedException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            reason = $"the peer's credentials cannot be read ({error.GetType().Name})";
            return false;
        }
    }

    /// <summary>The TLS check of a remote AI host: exactly the pinned certificate, read at each handshake so a pin put in later counts.</summary>
    private bool IsTheAiHost(X509Certificate? presented)
    {
        using X509Certificate2? pin = AiIdentity.LoadPin(_keys);
        if (pin is null)
        {
            ControlLog.AiHostRefused(_logger, $"there is no {AiIdentity.PinFileName} in the key directory to pin the AI host by");
            return false;
        }

        if (SharedIdentity.IsSame(pin, presented))
        {
            return true;
        }

        ControlLog.AiHostRefused(_logger, "the server did not present the AI host's own certificate");
        return false;
    }
}
