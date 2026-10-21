using System.Text.Json;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;

namespace Bullseye.Control.Host.Media;

/// <summary>What the media core said of a viewer that waited for an asked-for keyframe (its description's <c>keyframe</c>).</summary>
public enum KeyframeHeard
{
    /// <summary>The keyframe came in time: the camera honoured the request.</summary>
    Fresh,

    /// <summary>No keyframe came in time.</summary>
    Missed,
}

/// <summary>
/// Asks cameras for a keyframe when a browser opens a stream it hands a picture over to (ONVIF
/// SetSynchronizationPoint; the spec's "the media core asks the camera for a keyframe when a
/// viewer starts or switches"). The media core then starts that viewer at the new keyframe if it
/// comes within a second, so a camera with a long group of pictures does not have to have a whole
/// group decoded first (<c>LiveStart</c> in the media core).
/// <para>
/// The rules:
/// <list type="bullet">
/// <item>At most one request per camera stream every <see cref="MinInterval"/>. A viewer that
/// opens within <see cref="OnItsWay"/> of a request is told one is on its way, and waits for the
/// same keyframe.</item>
/// <item>Only cameras added over ONVIF (a device service and the stream's profile token).</item>
/// <item>A camera that refuses the request (a SOAP fault or an HTTP error) is not asked again on
/// that stream; one that refuses the login is not asked again at all, so a camera that locks
/// out failed logins is never hammered. One that does not answer <see cref="UnreachableBeforeOff"/>
/// times in a row, and one whose stream the media core found without the keyframe
/// <see cref="MissesBeforeOff"/> times in a row after the camera had taken the request (it
/// ignores it), is not asked again either. A miss after a request that was not answered is not
/// counted: that is the network, not the camera.</item>
/// <item>What is learnt is kept in memory, per camera and stream, until the control host
/// restarts; it is never retried in a loop, at most once per start of the process and stream
/// after it was turned off.</item>
/// </list>
/// Requests go out on their own task, through the same connector as the adoption wizard (which
/// reaches local networks only), and never hold up a socket. They log in with the camera's ONVIF
/// login (<see cref="CameraSecret.UserName"/>), never with a stream login of its own
/// (<see cref="CameraSecret.StreamLogin"/>); the media core makes no ONVIF call.
/// </para>
/// </summary>
public sealed partial class KeyframeRequests : IDisposable
{
    /// <summary>The shortest time between two requests for one camera stream.</summary>
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(2);

    /// <summary>A request this recent still brings its keyframe: a viewer opening now may wait for it.</summary>
    public static readonly TimeSpan OnItsWay = TimeSpan.FromSeconds(1);

    /// <summary>The longest one request may take; the media core waits only a second anyway.</summary>
    public static readonly TimeSpan CallLimit = TimeSpan.FromSeconds(3);

    /// <summary>How often the camera's clock is read again for the login's timestamp.</summary>
    public static readonly TimeSpan ClockRefresh = TimeSpan.FromMinutes(30);

    /// <summary>Viewers in a row that found no keyframe after the camera took the request: it ignores it.</summary>
    public const int MissesBeforeOff = 2;

    /// <summary>Requests in a row the camera did not answer.</summary>
    public const int UnreachableBeforeOff = 3;

    private readonly CameraStore _cameras;
    private readonly OnvifConnector _connect;
    private readonly TimeProvider _time;
    private readonly ILoggerFactory _loggers;
    private readonly ILogger _logger;
    private readonly VideoMeasurements? _measurements;
    private readonly Lock _gate = new();
    private readonly Dictionary<(string Camera, string Stream), StreamState> _streams = [];
    private readonly Dictionary<string, CameraLink> _links = new(StringComparer.Ordinal);
    private readonly HashSet<string> _camerasOff = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stopping = new();

    public KeyframeRequests(CameraStore cameras, OnvifConnector connect, TimeProvider time, ILoggerFactory loggers, VideoMeasurements? measurements = null)
    {
        ArgumentNullException.ThrowIfNull(cameras);
        ArgumentNullException.ThrowIfNull(connect);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(loggers);
        _cameras = cameras;
        _connect = connect;
        _time = time;
        _loggers = loggers;
        _logger = loggers.CreateLogger("Bullseye.Control.Keyframes");
        _measurements = measurements;
    }

    /// <summary>The requests that went out and have not finished, for a test to wait on.</summary>
    internal Task Pending
    {
        get
        {
            lock (_gate)
            {
                return Task.WhenAll(_streams.Values.Select(state => state.InFlight ?? Task.CompletedTask));
            }
        }
    }

    /// <summary>
    /// Asks camera <paramref name="cameraId"/> for a keyframe on <paramref name="stream"/> (main or
    /// sub), unless one was asked for a moment ago or the camera does not take requests. True when a
    /// keyframe is on its way: asked now, or within <see cref="OnItsWay"/> and not refused since.
    /// Never waits for the camera.
    /// </summary>
    public bool Ask(string cameraId, string stream)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(stream);
        CameraRecord? camera = _cameras.Find(cameraId);
        string? token = stream switch
        {
            "main" => camera?.MainProfile,
            "sub" => camera?.SubProfile,
            _ => null,
        };
        if (camera?.DeviceService is not { } deviceService || string.IsNullOrEmpty(token))
        {
            return false;
        }

        DateTimeOffset now = _time.GetUtcNow();
        StreamState state;
        lock (_gate)
        {
            if (_camerasOff.Contains(cameraId))
            {
                return false;
            }

            if (!_streams.TryGetValue((cameraId, stream), out state!))
            {
                state = new StreamState();
                _streams[(cameraId, stream)] = state;
            }

            if (state.Off)
            {
                return false;
            }

            if (state.LastAsked is { } last && now - last < MinInterval)
            {
                _measurements?.Keyframe(stream, "limited");
                return now - last < OnItsWay && state.Answered != false;
            }

            state.LastAsked = now;
            state.Answered = null;
            state.InFlight = SendAsync(cameraId, stream, deviceService, token, state);
        }

        _measurements?.Keyframe(stream, "asked");
        LogAsked(_logger, cameraId, stream);
        return true;
    }

    /// <summary>The media core's word on a viewer that waited for a keyframe this asked for.</summary>
    public void Heard(string cameraId, string stream, KeyframeHeard heard)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(stream);
        _measurements?.Keyframe(stream, heard == KeyframeHeard.Fresh ? "fresh" : "missed");
        lock (_gate)
        {
            if (!_streams.TryGetValue((cameraId, stream), out StreamState? state) || state.Off)
            {
                return;
            }

            if (heard == KeyframeHeard.Fresh)
            {
                state.Misses = 0;
                return;
            }

            // A request still on its way, or one the camera did not answer: not the camera's doing.
            if (state.Answered != true)
            {
                return;
            }

            state.Misses++;
            if (state.Misses >= MissesBeforeOff)
            {
                TurnOff(cameraId, stream, state, "it took the request and sent no keyframe");
            }
        }
    }

    /// <summary>
    /// The media core's description of a live stream (its first text message), as the relay sees
    /// it: <c>"keyframe":"fresh"</c> or <c>"keyframe":"missed"</c> when the viewer waited for an
    /// asked-for keyframe; nothing otherwise.
    /// </summary>
    public static KeyframeHeard? ReadDescription(ReadOnlySpan<byte> description)
    {
        try
        {
            var reader = new Utf8JsonReader(description);
            using var document = JsonDocument.ParseValue(ref reader);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("keyframe", out JsonElement keyframe)
                || keyframe.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            return keyframe.GetString() switch
            {
                "fresh" => KeyframeHeard.Fresh,
                "missed" => KeyframeHeard.Missed,
                _ => null,
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        _stopping.Cancel();
        lock (_gate)
        {
            foreach (CameraLink link in _links.Values)
            {
                link.Dispose();
            }

            _links.Clear();
        }

        _stopping.Dispose();
    }

    private async Task SendAsync(string cameraId, string stream, Uri deviceService, string token, StreamState state)
    {
        // Off the caller's thread: the socket opens meanwhile.
        await Task.Yield();
        CameraLink? link = null;
        try
        {
            using var limit = new CancellationTokenSource(CallLimit, _time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, _stopping.Token);
            link = await LinkAsync(cameraId, deviceService, linked.Token).ConfigureAwait(false);
            await link.Client.SetSynchronizationPointAsync(link.Service, token, link.Media2, linked.Token).ConfigureAwait(false);
            lock (_gate)
            {
                state.Answered = true;
                state.Unreachable = 0;
            }

            _measurements?.Keyframe(stream, "answered");
        }
        catch (OnvifException error) when (error.IsLoginRefused)
        {
            _measurements?.Keyframe(stream, "login_refused");
            lock (_gate)
            {
                state.Answered = false;
                _camerasOff.Add(cameraId);
                DropLink(cameraId);
            }

            LogCameraOff(_logger, cameraId, "it refused the login");
        }
        catch (OnvifException error) when (error.Failure != OnvifFailure.Unreachable)
        {
            _measurements?.Keyframe(stream, "refused");
            lock (_gate)
            {
                state.Answered = false;
                TurnOff(cameraId, stream, state, "it refused the request");
            }
        }
        catch (Exception error) when (error is OnvifException or OperationCanceledException or HttpRequestException or CameraAddressRefusedException or IOException)
        {
            if (_stopping.IsCancellationRequested)
            {
                return;
            }

            _measurements?.Keyframe(stream, "unreachable");
            lock (_gate)
            {
                state.Answered = false;
                state.Unreachable++;

                // The next request makes a new link: a camera that moved, or a connection that broke.
                if (link is not null)
                {
                    DropLink(cameraId);
                }

                if (state.Unreachable >= UnreachableBeforeOff)
                {
                    TurnOff(cameraId, stream, state, "it did not answer the request");
                }
            }
        }
    }

    /// <summary>
    /// The camera's ONVIF client, with its clock read, logged in and its media service found: one
    /// per camera, made once and shared by its streams' requests, made again when the camera's
    /// address or login changed, when its clock is due to be read again, or after a failure.
    /// </summary>
    private async Task<CameraLink> LinkAsync(string cameraId, Uri deviceService, CancellationToken cancellation)
    {
        CameraSecret secret = _cameras.Secret(cameraId);
        CameraLink link;
        lock (_gate)
        {
            if (!_links.TryGetValue(cameraId, out link!) || !link.Fits(deviceService, secret, _time.GetUtcNow()))
            {
                DropLink(cameraId);
                link = new CameraLink(deviceService, secret.UserName, secret.Password, CameraNetwork.Client(_connect(deviceService)), _time, _loggers.CreateLogger<OnvifClient>());
                link.Ready = link.OpenAsync(_stopping.Token);
                _links[cameraId] = link;
            }
        }

        try
        {
            await link.Ready.WaitAsync(cancellation).ConfigureAwait(false);
        }
        catch when (link.Ready.IsFaulted || link.Ready.IsCanceled)
        {
            lock (_gate)
            {
                if (_links.TryGetValue(cameraId, out CameraLink? current) && ReferenceEquals(current, link))
                {
                    DropLink(cameraId);
                }
            }

            throw;
        }

        return link;
    }

    /// <summary>Under the lock.</summary>
    private void DropLink(string cameraId)
    {
        if (_links.Remove(cameraId, out CameraLink? link))
        {
            link.Dispose();
        }
    }

    /// <summary>Under the lock.</summary>
    private void TurnOff(string cameraId, string stream, StreamState state, string why)
    {
        state.Off = true;
        _measurements?.Keyframe(stream, "off");
        LogStreamOff(_logger, cameraId, stream, why);
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Asked camera {Camera} for a keyframe on its {Stream} stream")]
    private static partial void LogAsked(ILogger logger, string camera, string stream);

    [LoggerMessage(Level = LogLevel.Information, Message = "Camera {Camera} is not asked for keyframes on its {Stream} stream any more: {Why}. A viewer starts from the cached group of pictures instead.")]
    private static partial void LogStreamOff(ILogger logger, string camera, string stream, string why);

    [LoggerMessage(Level = LogLevel.Information, Message = "Camera {Camera} is not asked for keyframes any more: {Why}.")]
    private static partial void LogCameraOff(ILogger logger, string camera, string why);

    private sealed class StreamState
    {
        public DateTimeOffset? LastAsked { get; set; }

        /// <summary>Null while the last request is on its way, then whether the camera took it.</summary>
        public bool? Answered { get; set; }

        public int Misses { get; set; }

        public int Unreachable { get; set; }

        public bool Off { get; set; }

        public Task? InFlight { get; set; }
    }

    /// <summary>One camera's ONVIF client and what was read to use it. Not a record: it holds the login.</summary>
    private sealed class CameraLink(Uri deviceService, string userName, string password, HttpClient http, TimeProvider time, ILogger<OnvifClient> logger) : IDisposable
    {
        public Uri DeviceService { get; } = deviceService;

        public string UserName { get; } = userName;

        public string Password { get; } = password;

        public OnvifClient Client { get; } = new(http, deviceService, time, logger);

        public Task Ready { get; set; } = Task.CompletedTask;

        public Uri Service { get; private set; } = deviceService;

        public bool Media2 { get; private set; }

        public DateTimeOffset ClockReadAt { get; private set; }

        /// <summary>Still usable for a request to this address with this login at <paramref name="now"/>.</summary>
        public bool Fits(Uri deviceService, CameraSecret secret, DateTimeOffset now) =>
            DeviceService == deviceService
            && UserName == secret.UserName
            && Password == secret.Password
            && !Ready.IsFaulted
            && !Ready.IsCanceled
            && (!Ready.IsCompleted || now - ClockReadAt < ClockRefresh);

        /// <summary>Reads the clock, logs in and finds the media service, bounded by <see cref="CallLimit"/>.</summary>
        public async Task OpenAsync(CancellationToken stopping)
        {
            using var limit = new CancellationTokenSource(CallLimit, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, stopping);
            CancellationToken cancellation = linked.Token;
            await Client.SyncClockAsync(cancellation).ConfigureAwait(false);
            ClockReadAt = time.GetUtcNow();
            Client.SetCredentials(UserName, Password);
            Uri? first = null;
            try
            {
                first = await Client.FindMediaServiceAsync(cancellation).ConfigureAwait(false);
            }
            catch (OnvifException error) when (!error.IsLoginRefused && error.Failure != OnvifFailure.Unreachable)
            {
                // No capabilities to read: the second media service, or the device service, it is.
            }

            if (first is { } media)
            {
                Service = media;
            }
            else if (await Client.GetMedia2ServiceAsync(cancellation).ConfigureAwait(false) is { } media2)
            {
                // No first media service: the second has the same request.
                Service = media2;
                Media2 = true;
            }
        }

        public void Dispose() => http.Dispose();

        public override string ToString() => nameof(CameraLink);
    }
}
