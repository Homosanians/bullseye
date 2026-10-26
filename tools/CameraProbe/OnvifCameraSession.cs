using System.Net;
using Bullseye.Control.Onvif;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tools.CameraProbe;

/// <summary>A real camera, spoken to with the project's ONVIF client.</summary>
public sealed class OnvifCameraSession : ICameraSession, IEventsSession
{
    private readonly HttpClientHandler _handler;
    private readonly HttpClient _http;
    private readonly OnvifClient _client;
    private readonly ProbeLogin _login;
    private Uri? _media;
    private Uri? _media2;
    private readonly NetworkCredential _credentials;
    private readonly CredentialCache _cache;
    private readonly string _host;
    private readonly Uri _deviceService;
    private ProfilesFound? _found;

    public OnvifCameraSession(DiscoveredDevice device, ProbeLogin login, TimeProvider time, ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(login);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(loggers);
        _login = login;
        _credentials = new NetworkCredential(login.UserName, login.Password);
        _cache = new CredentialCache();
        _host = device.DeviceService.Host;
        _deviceService = device.DeviceService;
        AllowLogin(device.DeviceService);

        // Cameras that offer HTTPS use self-signed certificates, so there is no chain to check. This
        // tool only reads from cameras on the local network; pinning a camera's certificate at
        // adoption belongs to the wizard.
#pragma warning disable CA5359 // see the comment above
        _handler = new HttpClientHandler
        {
            // Digest only over plain HTTP, never the bare credential: that would answer a Basic challenge by sending
            // the password in the clear (see AllowLogin).
            Credentials = _cache,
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
        AllowLogin(_media);
        if (_media2 is not null)
        {
            AllowLogin(_media2);
        }

        return information;
    }

    public async Task<IReadOnlyList<MediaProfile>> GetProfilesAsync(CancellationToken cancellation)
    {
        _found ??= await ProfileDiscovery.FindAsync(_client, Media, _media2, mediaNamedByCamera: Media != _deviceService, cancellation).ConfigureAwait(false);
        return _found.Profiles;
    }

    public bool ProfilesFromSecondService => _found?.FromSecondService ?? false;

    public IReadOnlyList<string> ProfileNotes => _found?.Notes ?? [];

    public Task<Uri> GetStreamUriAsync(string profileToken, CancellationToken cancellation) =>
        _client.GetStreamUriAsCameraWroteItAsync(Media, profileToken, cancellation);

    public Task<IReadOnlyList<EncoderOptions>> GetEncoderOptionsAsync(string profileToken, CancellationToken cancellation) =>
        _client.GetEncoderOptionsAsync(Media, _media2, profileToken, cancellation);

    public Task<bool> RequestKeyframeAsync(string profileToken, CancellationToken cancellation) =>
        _client.RequestKeyframeAsync(Media, profileToken, cancellation);

    public async Task<IReadOnlyList<ProfileEncoderReport>> ReadEncodersAsync(CancellationToken cancellation) =>
        await EncoderProbe.ReadAsync(_client, Media, _media2, await GetProfilesAsync(cancellation).ConfigureAwait(false), cancellation).ConfigureAwait(false);

    public async Task<EventsReading> ReadEventsAsync(TimeSpan listenFor, CancellationToken cancellation)
    {
        Uri? service = await _client.GetEventServiceAsync(cancellation).ConfigureAwait(false);
        if (service is null)
        {
            return new EventsReading(false, false, [], []);
        }

        AllowLogin(service);
        IReadOnlyList<AdvertisedTopic> advertised = [];
        try
        {
            advertised = await _client.GetEventTopicsAsync(service, cancellation).ConfigureAwait(false);
        }
        catch (OnvifException) when (!cancellation.IsCancellationRequested)
        {
            // A camera that will not list its topics may still send them.
        }

        EventSubscription subscription;
        try
        {
            subscription = await _client.CreatePullPointAsync(service, TimeSpan.FromSeconds(60), cancellation).ConfigureAwait(false);
        }
        catch (OnvifException error) when (!error.IsLoginRefused && error.Failure is OnvifFailure.Fault or OnvifFailure.HttpStatus)
        {
            return new EventsReading(true, false, advertised, []);
        }

        var seen = new List<CameraNotification>();
        try
        {
            AllowLogin(subscription.Address);
            try
            {
                await _client.SynchronizeEventsAsync(subscription, cancellation).ConfigureAwait(false);
            }
            catch (OnvifException) when (!cancellation.IsCancellationRequested)
            {
                // Some cameras send their state on their own, and some do not know the call.
            }

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            stop.CancelAfter(listenFor);
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    PullMessagesResult pulled = await _client.PullMessagesAsync(subscription, TimeSpan.FromSeconds(5), 50, stop.Token).ConfigureAwait(false);
                    seen.AddRange(pulled.Notifications);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested && !cancellation.IsCancellationRequested)
            {
                // The time is up.
            }
            catch (OnvifException) when (seen.Count > 0)
            {
                // What came in before the camera stopped answering is still what it sends.
            }
        }
        finally
        {
            try
            {
                using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await _client.UnsubscribeAsync(subscription, quick.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is OnvifException or OperationCanceledException)
            {
                // The subscription ends by itself in a minute.
            }
        }

        return new EventsReading(true, true, advertised, seen);
    }

    public void Dispose()
    {
        _http.Dispose();
        _handler.Dispose();
    }

    /// <summary>
    /// Lets the login answer a challenge from the camera at <paramref name="service"/>: by Digest over any scheme, and by
    /// Basic over https only, and only on the host the device service is on. A camera on plain HTTP that asks for Basic gets no login, because Basic sends the password as
    /// good as in the clear to anyone on the network.
    /// </summary>
    private void AllowLogin(Uri service)
    {
        if (!string.Equals(service.Host, _host, StringComparison.OrdinalIgnoreCase))
        {
            // A camera names its own services; one that names another host is not given the login.
            return;
        }

        var authority = new Uri(service.GetLeftPart(UriPartial.Authority));
        if (_cache.GetCredential(authority, "Digest") is null)
        {
            _cache.Add(authority, "Digest", _credentials);
        }

        if (authority.Scheme == Uri.UriSchemeHttps && _cache.GetCredential(authority, "Basic") is null)
        {
            _cache.Add(authority, "Basic", _credentials);
        }
    }

    private Uri Media => _media ?? throw new InvalidOperationException("Log in before asking the camera for anything else.");
}
