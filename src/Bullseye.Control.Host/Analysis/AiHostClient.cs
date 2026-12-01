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
public sealed class AiHostClient : IAiHost, ITier2Runner, IAsyncDisposable
{
    /// <summary>How long a call may take before the AI host counts as not answering.</summary>
    public static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long an apply may take. Above the AI host's own wait for a model switch (<c>AnalysisRuntime.SwitchWait</c>, 30 s, in
    /// <c>Bullseye.Ai.Host</c>, which this project does not reference; a unit test holds the two apart), so a slow or timed-out switch
    /// still brings its <c>refused_model</c> back to the admin.
    /// </summary>
    public static readonly TimeSpan ApplyTimeout = TimeSpan.FromSeconds(45);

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
    private readonly Uri _address;
    private readonly ILoggerFactory _loggers;
    private Link _link;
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
        _loggers = loggers;
        if (options.AiAddress is { } remote)
        {
            _address = remote;
            _shared = SharedIdentity.LoadOrCreate(Path.Combine(options.Keys, SharedIdentity.FileName), time);
        }
        else
        {
            _address = new Uri("http://localhost");
            _socket = options.AiSocket;
        }

        _link = NewLink();

        // The last camera off the detector: the pooled connection goes with the watch, so nothing stays open to the AI host.
        _marker.Released += DropConnections;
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

    /// <summary>Called in every unary call between taking the channel and calling on it: a test drops the channel there.</summary>
    internal Action? BeforeCall { get; init; }

    /// <summary>Sends the configuration within <see cref="ApplyTimeout"/>, long enough for a model switch.</summary>
    public Task<ApplyAnalysisReply> ApplyAsync(AnalysisConfiguration configuration, CancellationToken cancellation) =>
        ApplyAsync(configuration, ApplyTimeout, cancellation);

    public async Task<ApplyAnalysisReply> ApplyAsync(AnalysisConfiguration configuration, TimeSpan limit, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        RequireWanted();
        ApplyAnalysisReply reply = await CallAsync((client, options) => client.ApplyAsync(configuration, options), limit, cancellation).ConfigureAwait(false);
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
            return await CallAsync((client, options) => client.GetStatusAsync(new AiStatusRequest(), options), CallTimeout, cancellation).ConfigureAwait(false);
        }
        catch (AiHostUnavailableException)
        {
            return null;
        }
    }

    /// <summary>
    /// The update gate's question (release plumbing, Task 6): which contract revision the AI host speaks. Asked on a link of its own, dialled
    /// even while no camera uses the detector (a separate AI host must fit the next release whether or not it has work now) and closed
    /// after the one call, so the watch's link stays undialled. Null when it does not answer within <paramref name="limit"/>.
    /// </summary>
    public async Task<int?> ContractRevisionAsync(TimeSpan limit, CancellationToken cancellation)
    {
        using Link gate = NewLink(forTheGate: true);
        try
        {
            AiStatusReply reply = await GuardAsync(
                async (client, options) =>
                {
                    using AsyncUnaryCall<AiStatusReply> running = client.GetStatusAsync(new AiStatusRequest(), options);
                    return await running.ResponseAsync.ConfigureAwait(false);
                },
                limit,
                cancellation,
                gate.Client).ConfigureAwait(false);
            return RevisionOf(reply);
        }
        catch (AiHostUnavailableException)
        {
            return null;
        }
    }

    /// <summary>The contract revision a status names; an AI host from before the field names none, and speaks revision 1.</summary>
    public static int RevisionOf(AiStatusReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        return Math.Max(1, reply.ContractRevision);
    }

    /// <summary>
    /// One tier-2 job within <see cref="Tier2Timeout"/>: above the AI host's longest job (<c>Tier2Limits.SlowJobBound</c>, 90 s, in
    /// <c>Bullseye.Ai.Host</c>; a unit test holds the two apart), so a slow job still answers "timeout" itself.
    /// </summary>
    /// <exception cref="Tier2MayHaveRunException">The job went out and no answer came (the time ran out, or the call broke after it started).</exception>
    public async Task<Tier2Reply> RunTier2Async(Tier2Job job, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(job);
        RequireWanted();
        long started = _time.GetTimestamp();
        try
        {
            return await CallAsync((client, options) => client.RunTier2Async(job, options), Tier2Timeout, cancellation).ConfigureAwait(false);
        }
        catch (AiHostUnavailableException error) when (
            _time.GetElapsedTime(started) >= Tier2Timeout || (error.InnerException is RpcException rpc && rpc.StatusCode != StatusCode.Unavailable))
        {
            // Not refused at the door: the AI host may have run the job, so its time counts and so does the attempt.
            throw new Tier2MayHaveRunException(_time.GetElapsedTime(started), error);
        }
    }

    /// <summary>
    /// One sentence as a vector (1g D11) within <see cref="ModelTestTimeout"/>: the first one loads the text model, like a model's test.
    /// An older AI host that has no such call answers unimplemented, which reads as refused <c>unavailable</c>.
    /// </summary>
    public async Task<TextEmbedReply> EmbedTextAsync(TextEmbedRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireWanted();
        try
        {
            return await CallAsync((client, options) => client.EmbedTextAsync(request, options), ModelTestTimeout, cancellation).ConfigureAwait(false);
        }
        catch (AiHostUnavailableException error) when (error.InnerException is RpcException { StatusCode: StatusCode.Unimplemented })
        {
            return new TextEmbedReply { Refused = "unavailable" };
        }
    }

    /// <summary>
    /// The faces in one uploaded picture (1h Q6) within <see cref="ModelTestTimeout"/>: the first one loads the faces models, like a model's
    /// test. An older AI host that has no such call answers unimplemented, which reads as refused <c>unavailable</c>.
    /// </summary>
    public async Task<FacePhotoReply> ReadFacePhotoAsync(FacePhotoRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireWanted();
        try
        {
            return await CallAsync((client, options) => client.ReadFacePhotoAsync(request, options), ModelTestTimeout, cancellation).ConfigureAwait(false);
        }
        catch (AiHostUnavailableException error) when (error.InnerException is RpcException { StatusCode: StatusCode.Unimplemented })
        {
            return new FacePhotoReply { Refused = "unavailable" };
        }
    }

    /// <summary>How long sending one model may take: a file of <see cref="ModelLimits.MaxFileBytes"/> over a slow link to a remote AI host.</summary>
    public static readonly TimeSpan ModelSendTimeout = TimeSpan.FromMinutes(10);

    /// <summary>How long a test of a model on one picture may take: its load and one inference, on a CPU.</summary>
    public static readonly TimeSpan ModelTestTimeout = TimeSpan.FromSeconds(60);

    public Task<PutModelReply> PutModelAsync(ModelPart first, Stream? file, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(first);
        RequireWanted();
        return GuardAsync(
            async (client, options) =>
            {
                using AsyncClientStreamingCall<ModelPart, PutModelReply> call = client.PutModel(options);
                await call.RequestStream.WriteAsync(first, options.CancellationToken).ConfigureAwait(false);
                if (file is not null)
                {
                    byte[] buffer = new byte[ModelLimits.ChunkBytes];
                    int read;
                    while ((read = await file.ReadAsync(buffer, options.CancellationToken).ConfigureAwait(false)) > 0)
                    {
                        await call.RequestStream.WriteAsync(new ModelPart { Chunk = Google.Protobuf.ByteString.CopyFrom(buffer, 0, read) }, options.CancellationToken).ConfigureAwait(false);
                    }
                }

                await call.RequestStream.CompleteAsync().ConfigureAwait(false);
                return await call.ResponseAsync.ConfigureAwait(false);
            },
            ModelSendTimeout,
            cancellation);
    }

    public async Task<bool> RemoveModelAsync(string name, CancellationToken cancellation)
    {
        RequireWanted();
        RemoveModelReply reply = await CallAsync((client, options) => client.RemoveModelAsync(new RemoveModelRequest { Name = name }, options), CallTimeout, cancellation).ConfigureAwait(false);
        return reply.Removed;
    }

    public Task<TestModelReply> TestModelAsync(TestModelRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireWanted();
        return CallAsync((client, options) => client.TestModelAsync(request, options), ModelTestTimeout, cancellation);
    }

    /// <summary>
    /// One analysis replay, with no time limit of its own: it runs as long as its span takes at the worker's lowest priority, and
    /// ends when the AI host sends its end or <paramref name="cancellation"/> cancels it (which cancels it on the AI host).
    /// </summary>
    public async IAsyncEnumerable<ReplayBatch> ReplayAsync(ReplayRequest request, [EnumeratorCancellation] CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireWanted();
        AsyncServerStreamingCall<ReplayBatch> call;
        try
        {
            call = Current.Client.RunReplay(request, Options(cancellation));
        }
        catch (ObjectDisposedException error)
        {
            throw new AiHostUnavailableException("The link to the AI host was closed meanwhile.", error);
        }

        using (call)
        {
            while (true)
            {
                bool more;
                try
                {
                    more = await call.ResponseStream.MoveNext(cancellation).ConfigureAwait(false);
                }
                catch (RpcException error) when (error.StatusCode == StatusCode.InvalidArgument)
                {
                    // The status detail is the AI host's own words about the request; it names no address.
                    throw new ReplayRefusedException(error.Status.Detail, error);
                }
                catch (RpcException error) when (cancellation.IsCancellationRequested)
                {
                    throw new OperationCanceledException("The replay was cancelled.", error, cancellation);
                }
                catch (RpcException error)
                {
                    throw new AiHostUnavailableException($"The AI host did not answer ({error.StatusCode}).", error);
                }
                catch (Exception error) when (error is HttpRequestException or IOException or AuthenticationException or ObjectDisposedException)
                {
                    throw new AiHostUnavailableException("The AI host did not answer.", error);
                }

                if (!more)
                {
                    yield break;
                }

                yield return call.ResponseStream.Current;
            }
        }
    }

    /// <summary>
    /// How long one tier-2 job may take before the AI host counts as not answering: its longest job (90 s) after a background job's wait for its first
    /// turn, which takes nothing (15 s; PR 551 re-review), and room to spare.
    /// </summary>
    public static readonly TimeSpan Tier2Timeout = TimeSpan.FromSeconds(110);

    public async Task TriggerAsync(string cameraId, DateTimeOffset until, string source, string kind, CancellationToken cancellation)
    {
        ArgumentException.ThrowIfNullOrEmpty(cameraId);
        if (!_marker.IsWanted)
        {
            return;
        }

        var request = new TriggerRequest { CameraId = cameraId, UntilUnixMs = until.ToUnixTimeMilliseconds(), Source = source ?? string.Empty, Kind = kind ?? string.Empty };
        await CallAsync((client, options) => client.TriggerAsync(request, options), CallTimeout, cancellation).ConfigureAwait(false);
    }

    public Task SetPtzStateAsync(string cameraId, bool atHome, bool moving, CancellationToken cancellation) =>
        SetPtzStateAsync(cameraId, atHome, moving, ownMove: false, cancellation);

    public async Task SetPtzStateAsync(string cameraId, bool atHome, bool moving, bool ownMove, CancellationToken cancellation)
    {
        ArgumentException.ThrowIfNullOrEmpty(cameraId);
        if (!_marker.IsWanted)
        {
            return;
        }

        var request = new PtzStateRequest { CameraId = cameraId, AtHome = atHome, Moving = moving, AtUnixMs = _time.GetUtcNow().ToUnixTimeMilliseconds(), OwnMove = ownMove };
        await CallAsync((client, options) => client.SetPtzStateAsync(request, options), CallTimeout, cancellation).ConfigureAwait(false);
    }

    public async Task<FollowReply> FollowAsync(FollowRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrEmpty(request.CameraId);
        if (!_marker.IsWanted)
        {
            // No camera uses the detector: none can be followed, and the AI host is not dialled.
            return request.Stop ? new FollowReply() : new FollowReply { Refused = "not_running" };
        }

        return await CallAsync((client, options) => client.FollowAsync(request, options), CallTimeout, cancellation).ConfigureAwait(false);
    }

    public async Task SetPtzMotionAsync(PtzMotion motion, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(motion);
        ArgumentException.ThrowIfNullOrEmpty(motion.CameraId);
        if (!_marker.IsWanted)
        {
            return;
        }

        await CallAsync((client, options) => client.SetPtzMotionAsync(motion, options), CallTimeout, cancellation).ConfigureAwait(false);
    }

    /// <summary>The longest a picture for click to move's check may take: it is skipped (the node is trusted) rather than holding a click.</summary>
    public static readonly TimeSpan PictureTimeout = TimeSpan.FromSeconds(1);

    public async Task<Bullseye.Control.Domain.Ptz.PictureSample?> PictureAsync(string cameraId, CancellationToken cancellation)
    {
        ArgumentException.ThrowIfNullOrEmpty(cameraId);
        if (!_marker.IsWanted)
        {
            return null;
        }

        try
        {
            PictureReply reply = await CallAsync((client, options) => client.GetPictureAsync(new PictureRequest { CameraId = cameraId }, options), PictureTimeout, cancellation).ConfigureAwait(false);
            return reply.Has && reply.Width > 0 && reply.Height > 0
                ? new Bullseye.Control.Domain.Ptz.PictureSample(reply.Width, reply.Height, reply.Grey.ToByteArray(), DateTimeOffset.FromUnixTimeMilliseconds(reply.AtUnixMs))
                : null;
        }
        catch (AiHostUnavailableException)
        {
            return null;
        }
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
            AiHostControl.AiHostControlClient client = Current.Client;
            AsyncServerStreamingCall<AnalysisResult>? call = null;
            try
            {
                // The status first: an answer says the link is up before any result comes, so the configuration can go at once.
                AiStatusReply status = await CallAsync((_, options) => client.GetStatusAsync(new AiStatusRequest(), options), CallTimeout, link.Token).ConfigureAwait(false);
                call = client.WatchResults(new WatchResultsRequest(), Options(link.Token));
                ControlLog.AiHostLinked(_logger, status.StartId);
            }
            catch (Exception error) when (error is OperationCanceledException or AiHostUnavailableException or ObjectDisposedException && !cancellation.IsCancellationRequested && link.IsCancellationRequested)
            {
                // Closed because no camera uses the detector any more: back to waiting for one, without a backoff. Only then: any
                // other cancellation goes the backoff's way below, so the loop cannot spin.
                call?.Dispose();
                link.Dispose();
                continue;
            }
            catch (Exception error) when (error is OperationCanceledException or AiHostUnavailableException or ObjectDisposedException && !cancellation.IsCancellationRequested)
            {
                call?.Dispose();
                link.Dispose();
                ControlLog.AiHostLost(_logger, (error.InnerException ?? error).GetType().Name, backoff.TotalSeconds);
                await Task.Delay(backoff, _time, cancellation).ConfigureAwait(false);
                backoff = NextBackoff(backoff);
                continue;
            }
            catch (Exception) when (cancellation.IsCancellationRequested)
            {
                // The watcher stopped while the call was failing: that ends the watch as a cancellation, whatever the call said.
                call?.Dispose();
                link.Dispose();
                throw new OperationCanceledException(cancellation);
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
                        // Closed because no camera uses the detector: not a loss. Any other cancellation is, with its backoff.
                        ended = link.IsCancellationRequested ? null : "cancelled";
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
            backoff = NextBackoff(backoff);
        }
    }

    public ValueTask DisposeAsync()
    {
        _marker.Released -= DropConnections;
        Volatile.Read(ref _link).Dispose();
        _shared?.Dispose();
        return ValueTask.CompletedTask;
    }

    private Link Current => Volatile.Read(ref _link);

    /// <summary>
    /// A new handler and channel: what the client speaks through until the next time no camera uses the detector. With
    /// <paramref name="forTheGate"/>, a link of the update gate's own that dials whether or not a camera uses the detector, used for one
    /// call and closed.
    /// </summary>
    private Link NewLink(bool forTheGate = false)
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(5),
            ConnectCallback = forTheGate ? DialAsync : ConnectAsync,
        };
        if (_shared is not null)
        {
            handler.SslOptions = new SslClientAuthenticationOptions
            {
                ClientCertificates = [_shared],
                RemoteCertificateValidationCallback = (_, presented, _, _) => IsTheAiHost(presented),
            };
        }

        GrpcChannel channel = GrpcChannel.ForAddress(_address, new GrpcChannelOptions
        {
            HttpHandler = handler,
            DisposeHttpClient = false,
            LoggerFactory = _loggers,
            ThrowOperationCanceledOnCancellation = true,
        });
        return new Link(handler, channel);
    }

    /// <summary>Drops the pooled connections with the handler that holds them; the next dial, once a camera is on again, opens a new one.</summary>
    private void DropConnections() => Interlocked.Exchange(ref _link, NewLink()).Dispose();

    private sealed class Link(SocketsHttpHandler handler, GrpcChannel channel) : IDisposable
    {
        public AiHostControl.AiHostControlClient Client { get; } = new(channel);

        public void Dispose()
        {
            channel.Dispose();
            handler.Dispose();
        }
    }

    /// <summary>The backoff after <paramref name="backoff"/>: twice as long, up to <see cref="LongestBackoff"/>.</summary>
    public static TimeSpan NextBackoff(TimeSpan backoff) => backoff * 2 < LongestBackoff ? backoff * 2 : LongestBackoff;

    private void RequireWanted()
    {
        if (!_marker.IsWanted)
        {
            throw new AiHostUnavailableException("No camera uses the detector, so the AI host is not dialled.");
        }
    }

    private CallOptions Options(CancellationToken cancellation) =>
        new(headers: new Metadata { { "authorization", "Bearer " + _token } }, cancellationToken: cancellation);

    private Task<T> CallAsync<T>(Func<AiHostControl.AiHostControlClient, CallOptions, AsyncUnaryCall<T>> call, TimeSpan limit, CancellationToken cancellation) =>
        GuardAsync(
            async (client, options) =>
            {
                using AsyncUnaryCall<T> running = call(client, options);
                return await running.ResponseAsync.ConfigureAwait(false);
            },
            limit,
            cancellation);

    /// <summary>One call of any shape within <paramref name="limit"/>, its failures turned into <see cref="AiHostUnavailableException"/>.</summary>
    private async Task<T> GuardAsync<T>(
        Func<AiHostControl.AiHostControlClient, CallOptions, Task<T>> call, TimeSpan limit, CancellationToken cancellation, AiHostControl.AiHostControlClient? via = null)
    {
        // The limit is a cancellation on the injected clock, not a gRPC deadline, which is a point on the wall clock.
        using var timeout = new CancellationTokenSource(limit, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeout.Token);
        AiHostControl.AiHostControlClient client = via ?? Current.Client;
        BeforeCall?.Invoke();
        try
        {
            return await call(client, Options(linked.Token)).ConfigureAwait(false);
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
        catch (ObjectDisposedException error)
        {
            // The channel taken was dropped meanwhile (the last camera left the detector, DropConnections): not reachable now.
            throw new AiHostUnavailableException("The link to the AI host was closed meanwhile.", error);
        }
    }

    /// <summary>Every connection of the link, local or remote: refused here while no camera uses the detector.</summary>
    private ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellation)
    {
        if (!_marker.IsWanted)
        {
            throw new AiHostUnavailableException("No camera uses the detector, so the AI host is not dialled.");
        }

        return DialAsync(context, cancellation);
    }

    /// <summary>A connection to the AI host, the local one checked to be the AI host's process; <see cref="ConnectAsync"/> asks first whether one is wanted.</summary>
    private async ValueTask<Stream> DialAsync(SocketsHttpConnectionContext context, CancellationToken cancellation)
    {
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
        // The box's shared identity is every process's, so it never proves the AI host, even when a pin file names it.
        if (_shared is not null && SharedIdentity.IsSame(_shared, presented))
        {
            ControlLog.AiHostRefused(_logger, "the server presented the box's shared identity, not the AI host's own certificate");
            return false;
        }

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
