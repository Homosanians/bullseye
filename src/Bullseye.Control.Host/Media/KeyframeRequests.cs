using System.Text.Json;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Security;
using Wire = Bullseye.Contracts.Media;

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

    /// <summary>
    /// The shortest measured group of pictures worth a request. The media core waits for the keyframe
    /// only from a cached group of this length (its <c>LiveStart.DefaultWorthWaitingFrom</c>); a
    /// camera with a shorter one is never asked, so its recording gets no extra keyframes.
    /// </summary>
    public static readonly TimeSpan WorthAskingFrom = TimeSpan.FromSeconds(3);

    /// <summary>How long a camera or stream stays turned off before it is asked again.</summary>
    public static readonly TimeSpan OffFor = TimeSpan.FromMinutes(30);

    private readonly CameraStore _cameras;
    private readonly OnvifConnector _connect;
    private readonly TimeProvider _time;
    private readonly ILoggerFactory _loggers;
    private readonly ILogger _logger;
    private readonly VideoMeasurements? _measurements;
    private readonly Lock _gate = new();
    private readonly Dictionary<(string Camera, string Stream), StreamState> _streams = [];
    private readonly Dictionary<string, CameraLink> _links = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Off> _camerasOff = new(StringComparer.Ordinal);
    private readonly Func<string, string, double?>? _gopSeconds;
    private readonly CancellationTokenSource _stopping = new();

    public KeyframeRequests(CameraStore cameras, OnvifConnector connect, TimeProvider time, ILoggerFactory loggers, VideoMeasurements? measurements = null, Func<string, string, double?>? gopSeconds = null)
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
        _gopSeconds = gopSeconds;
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
    public bool Ask(string cameraId, string stream) => Ask(cameraId, stream, out _);

    /// <summary>
    /// As <see cref="Ask(string, string)"/>, and says which request the viewer waits for:
    /// viewers that wait for the same request share its number, so <see cref="Heard"/> counts one
    /// miss for them all.
    /// </summary>
    public bool Ask(string cameraId, string stream, out long request)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(stream);
        request = 0;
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

        // A camera whose keyframes are already close together gains nothing from a request, and the
        // recording would only get an extra large frame. Unknown means ask.
        if (_gopSeconds?.Invoke(cameraId, stream) is { } gop && gop < WorthAskingFrom.TotalSeconds)
        {
            return false;
        }

        DateTimeOffset now = _time.GetUtcNow();
        LiftOffs(cameraId, stream, deviceService, now);
        StreamState state;
        lock (_gate)
        {
            if (_camerasOff.ContainsKey(cameraId))
            {
                return false;
            }

            if (!_streams.TryGetValue((cameraId, stream), out state!))
            {
                state = new StreamState();
                _streams[(cameraId, stream)] = state;
            }

            if (state.Off is not null)
            {
                return false;
            }

            if (state.LastAsked is { } last && now - last < MinInterval)
            {
                _measurements?.Keyframe(stream, "limited");
                request = state.Request;
                return now - last < OnItsWay && state.Answered != false;
            }

            state.LastAsked = now;
            state.Answered = null;
            state.Request++;
            request = state.Request;
            state.InFlight = SendAsync(cameraId, stream, deviceService, token, state);
        }

        _measurements?.Keyframe(stream, "asked");
        LogAsked(_logger, cameraId, stream);
        return true;
    }

    /// <summary>The measured seconds between keyframes of a stream in the media core's status; null when not measured (yet).</summary>
    public static double? GopSecondsOf(Wire.StatusReply? status, string cameraId, string stream)
    {
        Wire.StreamRole role = stream == "sub" ? Wire.StreamRole.Sub : Wire.StreamRole.Main;
        if (status is null)
        {
            return null;
        }

        foreach (Wire.StreamStatus found in status.Streams)
        {
            if (found.CameraId == cameraId && found.Role == role)
            {
                return found.HasGopSeconds ? found.GopSeconds : null;
            }
        }

        return null;
    }

    /// <summary>
    /// Forgets that a camera was turned off, when something that may have caused it is mended: its
    /// certificate was trusted again, for one. The next viewer that hands over asks again.
    /// </summary>
    public void Forget(string cameraId)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        lock (_gate)
        {
            _camerasOff.Remove(cameraId);
            foreach (((string camera, _), StreamState state) in _streams)
            {
                if (camera == cameraId)
                {
                    state.Reset();
                }
            }
        }
    }

    /// <summary>
    /// The media core's word on a viewer that waited for a keyframe this asked for.
    /// <paramref name="request"/> is the number <see cref="Ask(string, string, out long)"/> gave the
    /// viewer; null for the stream's latest request. Many viewers of one request are one miss.
    /// </summary>
    public void Heard(string cameraId, string stream, KeyframeHeard heard, long? request = null)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(stream);
        _measurements?.Keyframe(stream, heard == KeyframeHeard.Fresh ? "fresh" : "missed");
        lock (_gate)
        {
            if (!_streams.TryGetValue((cameraId, stream), out StreamState? state) || state.Off is not null)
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

            long id = request ?? state.Request;
            if (state.LastMissed == id)
            {
                return;
            }

            state.LastMissed = id;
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
        bool opened = false;
        try
        {
            CameraSecret secret = _cameras.Secret(cameraId);
            lock (_gate)
            {
                state.Who = new Login(deviceService, secret.UserName, secret.Password);
            }

            using var limit = new CancellationTokenSource(CallLimit, _time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, _stopping.Token);
            link = await LinkAsync(cameraId, deviceService, secret, linked.Token).ConfigureAwait(false);
            opened = true;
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
                if (opened)
                {
                    // The login works for the rest of ONVIF; it may not make this request.
                    TurnOff(cameraId, stream, state, "its login may not make the request");
                }
                else
                {
                    _camerasOff[cameraId] = new Off(_time.GetUtcNow(), state.Who);
                    if (link is not null)
                    {
                        DropLink(cameraId, link);
                    }

                    LogCameraOff(_logger, cameraId, "it refused the login");
                }
            }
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
        catch (Exception error) when (!_stopping.IsCancellationRequested && IsCertificateRefusal(error))
        {
            // Not the camera's doing and not a count against it: the certificate is not the one
            // that was trusted. Trusting it again (Forget) or a new login clears the way.
            _measurements?.Keyframe(stream, "certificate_refused");
            lock (_gate)
            {
                state.Answered = false;
                if (link is not null)
                {
                    DropLink(cameraId, link);
                }

                if (!state.CertificateLogged)
                {
                    state.CertificateLogged = true;
                    LogCertificateRefused(_logger, cameraId, stream);
                }
            }
        }
        catch (Exception error) when (!_stopping.IsCancellationRequested)
        {
            // The camera did not answer (the expected causes), or something this did not foresee:
            // a store that failed, a camera deleted meanwhile. Either way the state moves on.
            bool expected = error is OnvifException or OperationCanceledException or HttpRequestException or CameraAddressRefusedException or IOException;
            _measurements?.Keyframe(stream, expected ? "unreachable" : "failed");
            lock (_gate)
            {
                state.Answered = false;
                state.Unreachable++;

                // The next request makes a new link: a camera that moved, or a connection that broke.
                if (link is not null)
                {
                    DropLink(cameraId, link);
                }

                if (!expected && !state.FailureLogged)
                {
                    state.FailureLogged = true;
                    LogFailed(_logger, cameraId, stream, error.GetType().Name);
                }

                if (state.Unreachable >= UnreachableBeforeOff)
                {
                    TurnOff(cameraId, stream, state, "it did not answer the request");
                }
            }
        }
        finally
        {
            if (link is not null)
            {
                Release(link);
            }
        }
    }

    /// <summary>A certificate the pin refused (Task 50), or a secure connection that failed, anywhere in the chain.</summary>
    private static bool IsCertificateRefusal(Exception error)
    {
        for (Exception? current = error; current is not null; current = current.InnerException)
        {
            if (current is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError }
                or System.Security.Authentication.AuthenticationException)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Clears what was learnt about a camera once it is old, or once the address or login it was
    /// learnt with is not the camera's any more (a corrected login, a moved camera).
    /// </summary>
    private void LiftOffs(string cameraId, string stream, Uri deviceService, DateTimeOffset now)
    {
        Off? cameraOff;
        Off? streamOff;
        lock (_gate)
        {
            _camerasOff.TryGetValue(cameraId, out cameraOff);
            streamOff = _streams.TryGetValue((cameraId, stream), out StreamState? state) ? state.Off : null;
        }

        if (cameraOff is null && streamOff is null)
        {
            return;
        }

        CameraSecret? secret = null;
        try
        {
            secret = _cameras.Secret(cameraId);
        }
        catch (Exception error) when (error is KeyNotFoundException or SecretBoxException)
        {
            // No login to compare: what changed is for the next request to find out.
        }

        lock (_gate)
        {
            if (cameraOff is not null && _camerasOff.TryGetValue(cameraId, out Off? now1) && ReferenceEquals(now1, cameraOff) && cameraOff.Lapsed(now, deviceService, secret))
            {
                _camerasOff.Remove(cameraId);
            }

            if (streamOff is not null
                && _streams.TryGetValue((cameraId, stream), out StreamState? current)
                && ReferenceEquals(current.Off, streamOff)
                && streamOff.Lapsed(now, deviceService, secret))
            {
                current.Reset();
            }
        }
    }

    /// <summary>
    /// The camera's ONVIF client, with its clock read, logged in and its media service found: one
    /// per camera, made once and shared by its streams' requests, made again when the camera's
    /// address or login changed, when its clock is due to be read again, or after a failure. The
    /// caller releases it with <see cref="Release"/>.
    /// </summary>
    private async Task<CameraLink> LinkAsync(string cameraId, Uri deviceService, CameraSecret secret, CancellationToken cancellation)
    {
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

            link.Users++;
        }

        try
        {
            await link.Ready.WaitAsync(cancellation).ConfigureAwait(false);
        }
        catch
        {
            lock (_gate)
            {
                if (link.Ready.IsFaulted || link.Ready.IsCanceled)
                {
                    DropLink(cameraId, link);
                }
            }

            Release(link);
            throw;
        }

        return link;
    }

    /// <summary>Under the lock: the camera's link is not used for new requests any more.</summary>
    private void DropLink(string cameraId)
    {
        if (_links.TryGetValue(cameraId, out CameraLink? link))
        {
            DropLink(cameraId, link);
        }
    }

    /// <summary>Under the lock: <paramref name="link"/> is not used for new requests any more; it is disposed once no request uses it.</summary>
    private void DropLink(string cameraId, CameraLink link)
    {
        if (_links.TryGetValue(cameraId, out CameraLink? current) && ReferenceEquals(current, link))
        {
            _links.Remove(cameraId);
        }

        link.Retired = true;
        if (link.Users == 0)
        {
            link.Dispose();
        }
    }

    private void Release(CameraLink link)
    {
        lock (_gate)
        {
            link.Users--;
            if (link.Retired && link.Users == 0)
            {
                link.Dispose();
            }
        }
    }

    /// <summary>Under the lock.</summary>
    private void TurnOff(string cameraId, string stream, StreamState state, string why)
    {
        state.Off = new Off(_time.GetUtcNow(), state.Who);
        _measurements?.Keyframe(stream, "off");
        LogStreamOff(_logger, cameraId, stream, why);
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Asked camera {Camera} for a keyframe on its {Stream} stream")]
    private static partial void LogAsked(ILogger logger, string camera, string stream);

    [LoggerMessage(Level = LogLevel.Information, Message = "Camera {Camera} is not asked for keyframes on its {Stream} stream any more: {Why}. A viewer starts from the cached group of pictures instead.")]
    private static partial void LogStreamOff(ILogger logger, string camera, string stream, string why);

    [LoggerMessage(Level = LogLevel.Information, Message = "Camera {Camera} is not asked for keyframes any more: {Why}.")]
    private static partial void LogCameraOff(ILogger logger, string camera, string why);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Camera {Camera} was not asked for a keyframe on its {Stream} stream: its certificate is not the one that was trusted.")]
    private static partial void LogCertificateRefused(ILogger logger, string camera, string stream);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Asking camera {Camera} for a keyframe on its {Stream} stream failed unexpectedly ({Error}); it counts as no answer.")]
    private static partial void LogFailed(ILogger logger, string camera, string stream, string error);

    /// <summary>The address and login a camera was turned off with. Not a record: it holds the password.</summary>
    private sealed class Login(Uri deviceService, string userName, string password)
    {
        public bool Matches(Uri service, CameraSecret secret) =>
            deviceService == service && userName == secret.UserName && password == secret.Password;

        public override string ToString() => nameof(Login);
    }

    /// <summary>When a camera or stream was turned off, and with which login.</summary>
    private sealed class Off(DateTimeOffset at, Login? who)
    {
        /// <summary>Old enough, or the camera's address or login is not the one it was turned off with.</summary>
        public bool Lapsed(DateTimeOffset now, Uri service, CameraSecret? secret) =>
            now - at >= OffFor || secret is null || who is null || !who.Matches(service, secret);
    }

    private sealed class StreamState
    {
        public DateTimeOffset? LastAsked { get; set; }

        /// <summary>Null while the last request is on its way, then whether the camera took it.</summary>
        public bool? Answered { get; set; }

        /// <summary>The number of the latest request that went out.</summary>
        public long Request { get; set; }

        /// <summary>The request that was last counted as a miss.</summary>
        public long LastMissed { get; set; } = -1;

        public int Misses { get; set; }

        public int Unreachable { get; set; }

        public Off? Off { get; set; }

        /// <summary>The address and login the latest request used.</summary>
        public Login? Who { get; set; }

        public bool CertificateLogged { get; set; }

        public bool FailureLogged { get; set; }

        public Task? InFlight { get; set; }

        /// <summary>Forgets what was learnt about the camera, to learn it again.</summary>
        public void Reset()
        {
            Off = null;
            Misses = 0;
            Unreachable = 0;
            CertificateLogged = false;
            FailureLogged = false;
        }
    }

    /// <summary>One camera's ONVIF client and what was read to use it. Not a record: it holds the login.</summary>
    private sealed class CameraLink(Uri deviceService, string userName, string password, HttpClient http, TimeProvider time, ILogger<OnvifClient> logger) : IDisposable
    {
        public Uri DeviceService { get; } = deviceService;

        public string UserName { get; } = userName;

        public string Password { get; } = password;

        public OnvifClient Client { get; } = new(http, deviceService, time, logger);

        public Task Ready { get; set; } = Task.CompletedTask;

        /// <summary>Requests using it now (under the gate); it is disposed when it is retired and none does.</summary>
        public int Users { get; set; }

        public bool Retired { get; set; }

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
