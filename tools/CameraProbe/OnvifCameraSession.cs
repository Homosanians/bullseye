using System.Net;
using Bullseye.Control.Onvif;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tools.CameraProbe;

/// <summary>A real camera, spoken to with the project's ONVIF client.</summary>
public sealed class OnvifCameraSession : ICameraSession
{
    private readonly HttpClientHandler _handler;
    private readonly HttpClient _http;
    private readonly OnvifClient _client;
    private readonly ProbeLogin _login;
    private Uri? _media;
    private Uri? _media2;

    public OnvifCameraSession(DiscoveredDevice device, ProbeLogin login, TimeProvider time, ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(login);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(loggers);
        _login = login;

        // Cameras that offer HTTPS use self-signed certificates, so there is no chain to check. This
        // tool only reads from cameras on the local network; pinning a camera's certificate at
        // adoption belongs to the wizard.
#pragma warning disable CA5359 // see the comment above
        _handler = new HttpClientHandler
        {
            Credentials = new NetworkCredential(login.UserName, login.Password),
            ServerCertificateCustomValidationCallback = static (_, _, _, _) => true,
        };
#pragma warning restore CA5359
        _http = new HttpClient(_handler) { Timeout = TimeSpan.FromSeconds(10) };
        _client = new OnvifClient(_http, device.DeviceService, time, loggers.CreateLogger<OnvifClient>());
    }

    public async Task<DeviceInformation> LogInAsync(CancellationToken cancellation)
    {
        await _client.SyncClockAsync(cancellation).ConfigureAwait(false);
        _client.SetCredentials(_login.UserName, _login.Password);
        DeviceInformation information = await _client.GetDeviceInformationAsync(cancellation).ConfigureAwait(false);
        _media = await _client.GetMediaServiceAsync(cancellation).ConfigureAwait(false);
        _media2 = await _client.GetMedia2ServiceAsync(cancellation).ConfigureAwait(false);
        return information;
    }

    public Task<IReadOnlyList<MediaProfile>> GetProfilesAsync(CancellationToken cancellation) =>
        _client.GetProfilesAsync(Media, cancellation);

    public Task<Uri> GetStreamUriAsync(string profileToken, CancellationToken cancellation) =>
        _client.GetStreamUriAsCameraWroteItAsync(Media, profileToken, cancellation);

    public Task<IReadOnlyList<EncoderOptions>> GetEncoderOptionsAsync(string profileToken, CancellationToken cancellation) =>
        _client.GetEncoderOptionsAsync(Media, _media2, profileToken, cancellation);

    public Task<bool> RequestKeyframeAsync(string profileToken, CancellationToken cancellation) =>
        _client.RequestKeyframeAsync(Media, profileToken, cancellation);

    public void Dispose()
    {
        _http.Dispose();
        _handler.Dispose();
    }

    private Uri Media => _media ?? throw new InvalidOperationException("Log in before asking the camera for anything else.");
}
