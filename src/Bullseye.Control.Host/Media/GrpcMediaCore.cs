using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Hosting;
using Bullseye.Security;
using Grpc.Core;
using Grpc.Net.Client;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Media;

/// <summary>
/// The media core over the network: gRPC for control, HTTP and WebSocket for video, all on one
/// TLS endpoint on this machine (<see cref="ControlOptions.IsMediaCoreAddress"/>). This end presents
/// the shared identity and accepts only a server that presents the same one, so neither end talks
/// to a stranger (decision D2).
/// <para>
/// Every control call is bounded by <see cref="CallTimeout"/> on the injected clock (a preview by its
/// own wait and ten seconds more), so a media core that hangs cannot hold a caller. No exception
/// this class throws names the host, the address or anything that was sent: the gRPC status detail
/// of a failed connection names the endpoint, so it is never copied into a message (it stays in the
/// inner exception, which the API's failure handler does not print).
/// </para>
/// <para>
/// The gRPC client logs to <paramref name="loggers"/> when given. It logs calls, statuses and
/// sizes, never message bodies; a test with a made-up password at Trace holds that.
/// </para>
/// </summary>
public sealed class GrpcMediaCore : IMediaCore, IDisposable
{
    /// <summary>The shared identity, in the key directory.</summary>
    public const string IdentityFileName = "interprocess.pfx";

    /// <summary>How long a control call may take before the media core counts as not answering.</summary>
    public static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(10);

    /// <summary>The longest reason of a refusal that is passed on; the rest is cut.</summary>
    private const int MaxReasonLength = 300;

    private readonly Uri _address;
    private readonly X509Certificate2 _identity;
    private readonly SocketsHttpHandler _handler;
    private readonly SocketsHttpHandler _videoHandler;
    private readonly HttpClient _http;
    private readonly GrpcChannel _channel;
    private readonly Wire.MediaCoreControl.MediaCoreControlClient _client;
    private readonly TimeProvider _time;

    public GrpcMediaCore(ControlOptions options, TimeProvider time)
        : this(options, time, null)
    {
    }

    /// <param name="options">Where the media core is (<see cref="ControlOptions.MediaCoreAddress"/>) and where the identity is kept (<see cref="ControlOptions.Keys"/>).</param>
    /// <param name="time">The clock every call's time limit is measured on.</param>
    /// <param name="loggers">Where the gRPC client logs; nowhere when null.</param>
    /// <exception cref="ArgumentException">The address is not an https address on this machine.</exception>
    public GrpcMediaCore(ControlOptions options, TimeProvider time, ILoggerFactory? loggers)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        if (!ControlOptions.IsMediaCoreAddress(options.MediaCoreAddress))
        {
            throw new ArgumentException("The media core is spoken to over https on this machine only.", nameof(options));
        }

        _time = time;
        _address = options.MediaCoreAddress;
        _identity = SharedIdentity.LoadOrCreate(Path.Combine(options.Keys, IdentityFileName), time);
        try
        {
            // Two handlers with the same identity and the same check: the gRPC channel takes over the
            // connecting of the handler it is given, which plain HTTP and WebSocket requests cannot go through.
            _handler = Handler();
            _videoHandler = Handler();
            _http = new HttpClient(_videoHandler, disposeHandler: false) { BaseAddress = _address, Timeout = Timeout.InfiniteTimeSpan };
            _channel = GrpcChannel.ForAddress(_address, new GrpcChannelOptions
            {
                HttpHandler = _handler,
                DisposeHttpClient = false,
                LoggerFactory = loggers,
                ThrowOperationCanceledOnCancellation = true,
            });
            _client = new Wire.MediaCoreControl.MediaCoreControlClient(_channel);
        }
        catch
        {
            _identity.Dispose();
            throw;
        }
    }

    public Task<Wire.StatusReply> GetStatusAsync(CancellationToken cancellation) =>
        CallAsync(options => _client.GetStatusAsync(new Wire.StatusRequest(), options), CallTimeout, cancellation);

    public Task<Wire.ApplyReply> ApplyAsync(Wire.DesiredConfiguration desired, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(desired);
        return CallAsync(options => _client.ApplyAsync(desired, options), CallTimeout, cancellation);
    }

    public Task<Wire.EventFootageReply> SetEventFootageAsync(Wire.EventFootage footage, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(footage);
        return CallAsync(options => _client.SetEventFootageAsync(footage, options), CallTimeout, cancellation);
    }

    public Task<Wire.AcknowledgeOutagesReply> AcknowledgeOutagesAsync(Wire.AcknowledgeOutagesRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        return CallAsync(options => _client.AcknowledgeOutagesAsync(request, options), CallTimeout, cancellation);
    }

    /// <summary>How long a deletion of a deleted camera's footage may take: its files go a batch at a time between segment writes.</summary>
    public static readonly TimeSpan DeleteFootageTimeout = TimeSpan.FromMinutes(5);

    public Task<Wire.DeleteCameraFootageReply> DeleteCameraFootageAsync(Wire.DeleteCameraFootageRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        return CallAsync(options => _client.DeleteCameraFootageAsync(request, options), request.DryRun ? CallTimeout : DeleteFootageTimeout, cancellation);
    }

    public Task<Wire.CoverageReply> GetCoverageAsync(Wire.CoverageRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireId(request.CameraId, nameof(request));
        return CallAsync(options => _client.GetCoverageAsync(request, options), CallTimeout, cancellation);
    }

    public Task<Wire.SegmentsReply> ListSegmentsAsync(Wire.SegmentsRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireId(request.CameraId, nameof(request));
        return CallAsync(options => _client.ListSegmentsAsync(request, options), CallTimeout, cancellation);
    }

    public Task<Wire.FootageReply> GetNextFootageAsync(Wire.NextFootageRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireId(request.CameraId, nameof(request));
        return CallAsync(options => _client.GetNextFootageAsync(request, options), CallTimeout, cancellation);
    }

    public Task<Wire.FootageReply> GetPreviousFootageAsync(Wire.PreviousFootageRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireId(request.CameraId, nameof(request));
        return CallAsync(options => _client.GetPreviousFootageAsync(request, options), CallTimeout, cancellation);
    }

    public Task<Wire.ExtentReply> GetExtentAsync(Wire.ExtentRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireId(request.CameraId, nameof(request));
        return CallAsync(options => _client.GetExtentAsync(request, options), CallTimeout, cancellation);
    }

    public Task<Wire.FootageDaysReply> GetFootageDaysAsync(Wire.FootageDaysRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireId(request.CameraId, nameof(request));
        return CallAsync(options => _client.GetFootageDaysAsync(request, options), CallTimeout, cancellation);
    }

    public Task<Wire.PreviewReply> StartPreviewAsync(Wire.PreviewRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireId(request.PreviewId, nameof(request));
        TimeSpan wait = TimeSpan.FromSeconds(Math.Clamp(request.WaitSeconds, 1, 60));
        return CallAsync(options => _client.StartPreviewAsync(request, options), wait + CallTimeout, cancellation);
    }

    public async Task StopPreviewAsync(string previewId, CancellationToken cancellation)
    {
        RequireId(previewId, nameof(previewId));
        await CallAsync(options => _client.StopPreviewAsync(new Wire.StopPreviewRequest { PreviewId = previewId }, options), CallTimeout, cancellation).ConfigureAwait(false);
    }

    /// <summary>The longest a backchannel probe may take: the call, and the media core's handshake with the camera, a login included.</summary>
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(20);

    public Task<Wire.BackchannelProbeReply> ProbeBackchannelAsync(Wire.BackchannelProbeRequest request, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        return CallAsync(options => _client.ProbeBackchannelAsync(request, options), ProbeTimeout, cancellation);
    }

    public Task<WebSocket> OpenLiveAsync(string camera, string stream, string ticket, bool keyframeAsked, CancellationToken cancellation)
    {
        RequireId(camera, nameof(camera));
        RequireStream(stream);
        ArgumentNullException.ThrowIfNull(ticket);
        return OpenSocketAsync("live", camera, stream, ticket, keyframeAsked ? "keyframe=asked" : null, string.Empty, cancellation);
    }

    public Task<WebSocket> OpenLiveAudioAsync(string camera, string stream, string codec, decimal fromMs, string ticket, CancellationToken cancellation)
    {
        RequireId(camera, nameof(camera));
        RequireStream(stream);
        ArgumentNullException.ThrowIfNull(ticket);
        if (!Wire.LiveAudioCodecs.IsServed(codec))
        {
            throw new ArgumentException($"A listener's codec is {Wire.LiveAudioCodecs.Named}.", nameof(codec));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(fromMs);
        string query = string.Create(CultureInfo.InvariantCulture, $"codec={codec}&from={fromMs:0.###}");
        return OpenSocketAsync("live", camera, stream, ticket, query, "/audio", cancellation);
    }

    public Task<WebSocket> OpenPreviewAsync(string previewId, string stream, string ticket, CancellationToken cancellation)
    {
        RequireId(previewId, nameof(previewId));
        RequireStream(stream);
        ArgumentNullException.ThrowIfNull(ticket);
        return OpenSocketAsync("preview", previewId, stream, ticket, query: null, string.Empty, cancellation);
    }

    /// <remarks>
    /// The headers must come within <see cref="CallTimeout"/> on the injected clock; the body, read
    /// after this returns, is bounded only by the caller's token (a paused player reads nothing for
    /// as long as it likes). The time limit is let go of before this returns, so it never cuts the body.
    /// </remarks>
    public Task<HttpResponseMessage> GetSegmentAsync(string camera, string stream, long startMs, string ticket, string? range, CancellationToken cancellation) =>
        GetSegmentAsync(camera, stream, startMs, ticket, range, view: null, cancellation);

    /// <inheritdoc cref="GetSegmentAsync(string, string, long, string, string?, CancellationToken)"/>
    public async Task<HttpResponseMessage> GetSegmentAsync(string camera, string stream, long startMs, string ticket, string? range, RecordingView? view, CancellationToken cancellation)
    {
        RequireId(camera, nameof(camera));
        RequireStream(stream);
        ArgumentNullException.ThrowIfNull(ticket);
        string path = string.Create(CultureInfo.InvariantCulture, $"/recordings/{Uri.EscapeDataString(camera)}/{Uri.EscapeDataString(stream)}/{startMs}");
        if (view is not null)
        {
            path += "?" + view.Query;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ticket);
        if (range is not null)
        {
            request.Headers.TryAddWithoutValidation("Range", range);
        }

        using var timeout = new CancellationTokenSource(CallTimeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeout.Token);
        try
        {
            HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);

            // From here the body is read on the caller's token alone: the time limit must not fire into it.
            timeout.Dispose();
            return response;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellation.IsCancellationRequested)
        {
            throw new MediaUnavailableException("The media core did not answer in time.");
        }
        catch (HttpRequestException error)
        {
            throw new MediaUnavailableException("The media core did not answer.", error);
        }
    }

    /// <summary>
    /// The media core's answer for the bytes of a still: the place (<paramref name="head"/>) or the init segment and one fragment.
    /// Like <see cref="GetSegmentAsync"/>, the time limit covers the headers only.
    /// </summary>
    public async Task<HttpResponseMessage> GetStillAsync(string camera, string stream, long atMs, string ticket, bool head, CancellationToken cancellation)
    {
        RequireId(camera, nameof(camera));
        RequireStream(stream);
        ArgumentNullException.ThrowIfNull(ticket);
        string path = string.Create(CultureInfo.InvariantCulture, $"/stills/{Uri.EscapeDataString(camera)}/{Uri.EscapeDataString(stream)}?at={atMs}");
        using var request = new HttpRequestMessage(head ? HttpMethod.Head : HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ticket);

        using var timeout = new CancellationTokenSource(CallTimeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeout.Token);
        try
        {
            HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            timeout.Dispose();
            return response;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellation.IsCancellationRequested)
        {
            throw new MediaUnavailableException("The media core did not answer in time.");
        }
        catch (HttpRequestException error)
        {
            throw new MediaUnavailableException("The media core did not answer.", error);
        }
    }

    /// <summary>The media core's keyframe answer for some moments. Like <see cref="GetStillAsync"/>, the time limit covers the headers only.</summary>
    public async Task<HttpResponseMessage> GetKeyframesAsync(string camera, string stream, IReadOnlyList<long> moments, string ticket, CancellationToken cancellation)
    {
        RequireId(camera, nameof(camera));
        RequireStream(stream);
        ArgumentNullException.ThrowIfNull(moments);
        ArgumentNullException.ThrowIfNull(ticket);
        string at = string.Join(',', moments.Select(moment => moment.ToString(CultureInfo.InvariantCulture)));
        string path = string.Create(CultureInfo.InvariantCulture, $"/keyframes/{Uri.EscapeDataString(camera)}/{Uri.EscapeDataString(stream)}?at={at}");
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ticket);

        using var timeout = new CancellationTokenSource(CallTimeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeout.Token);
        try
        {
            HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            timeout.Dispose();
            return response;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellation.IsCancellationRequested)
        {
            throw new MediaUnavailableException("The media core did not answer in time.");
        }
        catch (HttpRequestException error)
        {
            throw new MediaUnavailableException("The media core did not answer.", error);
        }
    }

    public void Dispose()
    {
        _channel.Dispose();
        _http.Dispose();
        _videoHandler.Dispose();
        _handler.Dispose();
        _identity.Dispose();
    }

    /// <summary>
    /// A camera or preview id is a directory name (the contract says so in a comment only), and goes
    /// into paths: anything else is refused here, before anything is sent. The message does not repeat it.
    /// </summary>
    private static void RequireId(string? id, string parameter)
    {
        if (!CameraIds.IsCanonical(id))
        {
            throw new ArgumentException("A camera or preview id is a lowercase directory name of letters, digits, '-' and '_'.", parameter);
        }
    }

    private static void RequireStream(string? stream)
    {
        if (stream is not ("main" or "sub"))
        {
            throw new ArgumentException("A stream is main or sub.", nameof(stream));
        }
    }

    /// <summary>
    /// Opens <c>/{route}/{id}/{stream}</c> over HTTP/1.1 with the ticket, through the same identity
    /// and the same check of the server as the control calls. Nothing of the browser's request
    /// (its cookies, its <c>Origin</c>, any <c>X-Forwarded-*</c>) is in it: this request is made here.
    /// </summary>
    private Task<WebSocket> OpenSocketAsync(string route, string id, string stream, string ticket, string? query, string tail, CancellationToken cancellation) =>
        OpenSocketAtAsync($"/{route}/{Uri.EscapeDataString(id)}/{Uri.EscapeDataString(stream)}{tail}", ticket, query, cancellation);

    public Task<WebSocket> OpenTalkAsync(string camera, string ticket, CancellationToken cancellation)
    {
        RequireId(camera, nameof(camera));
        ArgumentNullException.ThrowIfNull(ticket);
        return OpenSocketAtAsync($"/talk/{Uri.EscapeDataString(camera)}", ticket, query: null, cancellation);
    }

    private async Task<WebSocket> OpenSocketAtAsync(string path, string ticket, string? query, CancellationToken cancellation)
    {
        var socket = new ClientWebSocket();
        socket.Options.HttpVersion = HttpVersion.Version11;
        socket.Options.HttpVersionPolicy = HttpVersionPolicy.RequestVersionExact;
        socket.Options.CollectHttpResponseDetails = true;
        socket.Options.SetRequestHeader("Authorization", "Bearer " + ticket);
        var address = new UriBuilder(_address) { Scheme = "wss", Path = path, Query = query ?? string.Empty }.Uri;
        using var timeout = new CancellationTokenSource(CallTimeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeout.Token);
        try
        {
            using var invoker = new HttpMessageInvoker(_videoHandler, disposeHandler: false);
            await socket.ConnectAsync(address, invoker, linked.Token).ConfigureAwait(false);
            return socket;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellation.IsCancellationRequested)
        {
            socket.Dispose();
            throw new MediaUnavailableException("The media core did not open the stream in time.");
        }
        catch (WebSocketException error) when (socket.HttpStatusCode is not (0 or HttpStatusCode.SwitchingProtocols))
        {
            // The media core answered, with a status instead of the upgrade.
            int status = (int)socket.HttpStatusCode;
            socket.Dispose();
            throw new MediaStreamRefusedException(string.Create(CultureInfo.InvariantCulture, $"The media core answered {status} instead of opening the stream."), error) { Status = status };
        }
        catch (Exception error) when (error is WebSocketException or HttpRequestException or IOException or AuthenticationException)
        {
            socket.Dispose();
            throw new MediaUnavailableException("The media core did not open the stream.", error);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private SocketsHttpHandler Handler() => new()
    {
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5),
        ConnectTimeout = TimeSpan.FromSeconds(5),
        EnableMultipleHttp2Connections = true,
        SslOptions = new SslClientAuthenticationOptions
        {
            ClientCertificates = [_identity],
            RemoteCertificateValidationCallback = (_, presented, _, _) => SharedIdentity.IsSame(_identity, presented),
        },
    };

    private async Task<T> CallAsync<T>(Func<CallOptions, AsyncUnaryCall<T>> call, TimeSpan limit, CancellationToken cancellation)
    {
        // The limit is a cancellation on the injected clock, not a gRPC deadline: a deadline is a
        // point on the wall clock, which the injected clock need not agree with.
        using var timeout = new CancellationTokenSource(limit, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeout.Token);
        try
        {
            using AsyncUnaryCall<T> running = call(new CallOptions(cancellationToken: linked.Token));
            return await running.ResponseAsync.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellation.IsCancellationRequested)
        {
            throw new MediaUnavailableException(string.Create(CultureInfo.InvariantCulture, $"The media core did not answer within {limit.TotalSeconds:0} s."));
        }
        catch (RpcException error) when (error.StatusCode == StatusCode.InvalidArgument)
        {
            // The contract says the reason holds no address and no login; it is still cut to a sentence's length.
            string reason = error.Status.Detail is { Length: > 0 } detail ? detail[..Math.Min(detail.Length, MaxReasonLength)] : "The media core refused the request.";
            throw new MediaRefusedException(reason, error);
        }
        catch (RpcException error) when (error.StatusCode == StatusCode.ResourceExhausted)
        {
            string reason = error.Status.Detail is { Length: > 0 } detail ? detail[..Math.Min(detail.Length, MaxReasonLength)] : "The media core runs as much as it may.";
            throw new MediaRefusedException(reason, error) { LimitReached = true };
        }
        catch (RpcException error)
        {
            // Unavailable, DeadlineExceeded, Internal and Unknown by the contract; Unimplemented from an
            // older media core; anything else from a peer that is not what it should be. The detail is
            // left out: for a connection that failed it names the endpoint.
            throw new MediaUnavailableException(string.Create(CultureInfo.InvariantCulture, $"The media core did not answer ({error.StatusCode})."), error);
        }
    }
}
