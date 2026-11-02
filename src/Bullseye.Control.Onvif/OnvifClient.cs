using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Bullseye.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Bullseye.Control.Onvif;

/// <summary>
/// Talks ONVIF to one camera: reads its clock, logs in, and asks for its identity,
/// profiles and stream addresses. This is the back end of the adoption wizard's
/// "log in" and "read" steps.
/// </summary>
public sealed partial class OnvifClient
{
    private readonly HttpClient _http;
    private readonly Uri _deviceService;
    private readonly TimeProvider _time;
    private readonly ILogger<OnvifClient> _logger;
    private string? _userName;
    private string? _password;
    private TimeSpan _clockOffset;

    public OnvifClient(HttpClient http, Uri deviceService, TimeProvider time, ILogger<OnvifClient> logger)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(deviceService);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _http = http;
        _deviceService = deviceService;
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// Reads the camera's clock, which needs no login, and remembers how far it is from
    /// ours. Requests are then signed with the camera's time, because a camera rejects a
    /// login whose timestamp is too far from its own clock.
    /// </summary>
    public async Task<TimeSpan> SyncClockAsync(CancellationToken cancellationToken)
    {
        string reply = await PostAsync(_deviceService, OnvifMessages.GetSystemDateAndTime, signed: false, cancellationToken).ConfigureAwait(false);
        DateTimeOffset? cameraTime = OnvifMessages.ParseSystemDateAndTime(reply);
        _clockOffset = cameraTime is { } value ? value - _time.GetUtcNow() : TimeSpan.Zero;
        LogClockOffset(_clockOffset.TotalSeconds, cameraTime is not null);
        return _clockOffset;
    }

    public void SetCredentials(string userName, string password)
    {
        ArgumentNullException.ThrowIfNull(userName);
        ArgumentNullException.ThrowIfNull(password);
        _userName = userName;
        _password = password;
    }

    public async Task<DeviceInformation> GetDeviceInformationAsync(CancellationToken cancellationToken) =>
        OnvifMessages.ParseDeviceInformation(
            await PostAsync(_deviceService, OnvifMessages.GetDeviceInformation, signed: true, cancellationToken).ConfigureAwait(false));

    /// <summary>The ONVIF profiles the camera claims in its scopes (<c>GetScopes</c>), by letter: "S", "T", "M".</summary>
    public async Task<IReadOnlyList<string>> GetClaimedProfilesAsync(CancellationToken cancellationToken) =>
        OnvifMessages.ParseProfileScopes(
            await PostAsync(_deviceService, OnvifMessages.GetScopes, signed: true, cancellationToken).ConfigureAwait(false));

    /// <summary>The address of the camera's media service, or the device service when the camera names none.</summary>
    public async Task<Uri> GetMediaServiceAsync(CancellationToken cancellationToken)
    {
        string reply = await PostAsync(_deviceService, OnvifMessages.GetMediaCapabilities, signed: true, cancellationToken).ConfigureAwait(false);
        Uri? media = OnvifMessages.ParseMediaServiceAddress(reply);
        if (media is null)
        {
            return _deviceService;
        }

        return OnDeviceService(media);
    }

    /// <summary>
    /// A service address the camera named, as this client may use it. A camera reached over HTTPS is
    /// asked everything over the same HTTPS, host and port, whose certificate was judged:
    /// a service named on plain HTTP would carry the signed login past that check. Otherwise cameras
    /// behind NAT, or badly configured ones, name a host we cannot reach: our host is kept.
    /// </summary>
    private Uri OnDeviceService(Uri named)
    {
        if (_deviceService.Scheme == Uri.UriSchemeHttps)
        {
            return named.Scheme == Uri.UriSchemeHttps && named.Host == _deviceService.Host && named.Port == _deviceService.Port
                ? named
                : new UriBuilder(named) { Scheme = Uri.UriSchemeHttps, Host = _deviceService.Host, Port = _deviceService.Port }.Uri;
        }

        return named.Host == _deviceService.Host
            ? named
            : new UriBuilder(named) { Host = _deviceService.Host, Port = _deviceService.Port }.Uri;
    }

    public async Task<IReadOnlyList<MediaProfile>> GetProfilesAsync(Uri mediaService, CancellationToken cancellationToken) =>
        OnvifMessages.ParseProfiles(
            await PostAsync(mediaService, OnvifMessages.GetProfiles, signed: true, cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// The stream address of a profile, safe to keep: without any login or secret parameter in it, and on
    /// the host this camera was reached on. See <see cref="StreamAddress.Clean"/>.
    /// </summary>
    public async Task<Uri> GetStreamUriAsync(Uri mediaService, string profileToken, CancellationToken cancellationToken) =>
        StreamAddress.Clean(await GetStreamUriAsCameraWroteItAsync(mediaService, profileToken, cancellationToken).ConfigureAwait(false), _deviceService);

    /// <summary>
    /// The stream address exactly as the camera wrote it. Untrusted: it may hold a login, another host and
    /// anything else, and must not be stored, logged or shown. For a caller that has to know what the camera
    /// named, as the camera probe does to keep the camera's own host out of what it prints.
    /// </summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public async Task<Uri> GetStreamUriAsCameraWroteItAsync(Uri mediaService, string profileToken, CancellationToken cancellationToken) =>
        OnvifMessages.ParseStreamUri(
            await PostAsync(mediaService, OnvifMessages.GetStreamUri(profileToken), signed: true, cancellationToken).ConfigureAwait(false));

    /// <summary>The second media service, which knows H.265, or null when the camera has none.</summary>
    public async Task<Uri?> GetMedia2ServiceAsync(CancellationToken cancellationToken)
    {
        try
        {
            string reply = await PostAsync(_deviceService, OnvifMessages.GetServices, signed: true, cancellationToken).ConfigureAwait(false);
            Uri? media2 = OnvifMessages.ParseServiceAddress(reply, OnvifMessages.Media2Wsdl);
            return media2 is null ? null : OnDeviceService(media2);
        }
        catch (OnvifException)
        {
            // Older cameras do not implement GetServices; they have no second media service either.
            return null;
        }
    }

    /// <summary>
    /// What the profile's encoder can be set to. Asks the second media service first,
    /// because only it reports H.265, and falls back to the first. Empty when the camera
    /// refuses both.
    /// </summary>
    public async Task<IReadOnlyList<EncoderOptions>> GetEncoderOptionsAsync(
        Uri mediaService,
        Uri? media2Service,
        string profileToken,
        CancellationToken cancellationToken)
    {
        if (media2Service is not null)
        {
            try
            {
                IReadOnlyList<EncoderOptions> fromMedia2 = OnvifMessages.ParseEncoderOptions(await PostAsync(
                    media2Service,
                    OnvifMessages.GetVideoEncoderConfigurationOptions(profileToken, media2: true),
                    signed: true,
                    cancellationToken).ConfigureAwait(false));
                if (fromMedia2.Count > 0)
                {
                    return fromMedia2;
                }
            }
            catch (OnvifException exception)
            {
                LogOptionsRefused("second", exception.Message);
            }
        }

        try
        {
            return OnvifMessages.ParseEncoderOptions(await PostAsync(
                mediaService,
                OnvifMessages.GetVideoEncoderConfigurationOptions(profileToken, media2: false),
                signed: true,
                cancellationToken).ConfigureAwait(false));
        }
        catch (OnvifException exception)
        {
            LogOptionsRefused("first", exception.Message);
            return [];
        }
    }

    /// <summary>
    /// The address of the camera's first media service, or null when it names none (a camera that
    /// has only the second, or an old one that serves media on its device service).
    /// </summary>
    public async Task<Uri?> FindMediaServiceAsync(CancellationToken cancellationToken)
    {
        string reply = await PostAsync(_deviceService, OnvifMessages.GetMediaCapabilities, signed: true, cancellationToken).ConfigureAwait(false);
        Uri? media = OnvifMessages.ParseMediaServiceAddress(reply);
        return media is null ? null : OnDeviceService(media);
    }

    /// <summary>
    /// Asks the camera for a keyframe now on the streams of one profile (SetSynchronizationPoint),
    /// on the first media service or, with <paramref name="media2"/>, on the second. Throws
    /// <see cref="OnvifException"/> when the camera refuses, or does not answer.
    /// </summary>
    public async Task SetSynchronizationPointAsync(Uri service, string profileToken, bool media2, CancellationToken cancellationToken) =>
        await PostAsync(service, OnvifMessages.SetSynchronizationPoint(profileToken, media2), signed: true, cancellationToken).ConfigureAwait(false);

    /// <summary>Asks the camera for a keyframe now. Returns false when the camera refuses.</summary>
    public async Task<bool> RequestKeyframeAsync(Uri mediaService, string profileToken, CancellationToken cancellationToken)
    {
        try
        {
            await SetSynchronizationPointAsync(mediaService, profileToken, media2: false, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (OnvifException exception)
        {
            LogKeyframeRefused(exception.Message);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "The {Service} media service gave no encoder options: {Reason}")]
    private partial void LogOptionsRefused(string service, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "The camera refused the keyframe request: {Reason}")]
    private partial void LogKeyframeRefused(string reason);

    private async Task<string> PostAsync(Uri service, string body, bool signed, CancellationToken cancellationToken, string? addressingAction = null)
    {
        string? security = null;
        if (signed && _userName is not null && _password is not null)
        {
            byte[] nonce = RandomNumberGenerator.GetBytes(16);
            security = OnvifMessages.UsernameToken(_userName, _password, nonce, _time.GetUtcNow() + _clockOffset);
        }

        if (addressingAction is not null)
        {
            // The header the events service and its subscriptions ask for; the login's header, if any, follows it.
            security = EventMessages.AddressingHeader(addressingAction, service) + security;
        }

        using var content = new StringContent(OnvifMessages.Envelope(body, security), Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/soap+xml") { CharSet = "utf-8" };

        string reply;
        int status;
        try
        {
            using HttpResponseMessage response = await _http.PostAsync(service, content, cancellationToken).ConfigureAwait(false);
            status = (int)response.StatusCode;
            reply = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            throw new OnvifException($"Could not reach {SecretRedactor.RedactAddress(service)}: {exception.Message}", exception)
            {
                Failure = OnvifFailure.Unreachable,
            };
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            // HttpClient reports its own timeout as a cancellation the caller did not ask for.
            throw new OnvifException($"{SecretRedactor.RedactAddress(service)} did not answer in time.", exception)
            {
                Failure = OnvifFailure.Unreachable,
            };
        }

        if (OnvifMessages.ParseFaultParts(reply) is { } parts)
        {
            // What the camera wrote goes into the separate members only: a message may reach a log
            // above Debug or an answer to the API, and the reply can echo what it was sent.
            throw new OnvifException("The camera refused the request.")
            {
                Failure = OnvifFailure.Fault,
                HttpStatus = status,
                FaultCode = parts.Code,
                FaultText = parts.Reason,
            };
        }

        if (status is < 200 or >= 300)
        {
            throw status == 401
                ? new OnvifException("The camera rejected the login (HTTP 401). It may need a separate ONVIF user or digest authentication.")
                {
                    Failure = OnvifFailure.LoginRejected,
                    HttpStatus = status,
                }
                : new OnvifException($"The camera answered HTTP {status}.") { Failure = OnvifFailure.HttpStatus, HttpStatus = status };
        }

        return reply;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Camera clock offset {OffsetSeconds:F1} s (clock readable: {Readable})")]
    private partial void LogClockOffset(double offsetSeconds, bool readable);
}
