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

    /// <summary>The address of the camera's media service, or the device service when the camera names none.</summary>
    public async Task<Uri> GetMediaServiceAsync(CancellationToken cancellationToken)
    {
        string reply = await PostAsync(_deviceService, OnvifMessages.GetMediaCapabilities, signed: true, cancellationToken).ConfigureAwait(false);
        Uri? media = OnvifMessages.ParseMediaServiceAddress(reply);
        if (media is null)
        {
            return _deviceService;
        }

        // Cameras behind NAT, or badly configured ones, name a host we cannot reach. Keep our host.
        return media.Host == _deviceService.Host
            ? media
            : new UriBuilder(media) { Host = _deviceService.Host, Port = _deviceService.Port }.Uri;
    }

    public async Task<IReadOnlyList<MediaProfile>> GetProfilesAsync(Uri mediaService, CancellationToken cancellationToken) =>
        OnvifMessages.ParseProfiles(
            await PostAsync(mediaService, OnvifMessages.GetProfiles, signed: true, cancellationToken).ConfigureAwait(false));

    public async Task<Uri> GetStreamUriAsync(Uri mediaService, string profileToken, CancellationToken cancellationToken) =>
        OnvifMessages.ParseStreamUri(
            await PostAsync(mediaService, OnvifMessages.GetStreamUri(profileToken), signed: true, cancellationToken).ConfigureAwait(false));

    private async Task<string> PostAsync(Uri service, string body, bool signed, CancellationToken cancellationToken)
    {
        string? security = null;
        if (signed && _userName is not null && _password is not null)
        {
            byte[] nonce = RandomNumberGenerator.GetBytes(16);
            security = OnvifMessages.UsernameToken(_userName, _password, nonce, _time.GetUtcNow() + _clockOffset);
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
            throw new OnvifException($"Could not reach {SecretRedactor.RedactAddress(service)}: {exception.Message}", exception);
        }

        string? fault = OnvifMessages.ParseFault(reply);
        if (fault is not null)
        {
            throw new OnvifException($"The camera refused the request: {fault}");
        }

        if (status is < 200 or >= 300)
        {
            throw new OnvifException(status == 401
                ? "The camera rejected the login (HTTP 401). It may need a separate ONVIF user or digest authentication."
                : $"The camera answered HTTP {status}.");
        }

        return reply;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Camera clock offset {OffsetSeconds:F1} s (clock readable: {Readable})")]
    private partial void LogClockOffset(double offsetSeconds, bool readable);
}
