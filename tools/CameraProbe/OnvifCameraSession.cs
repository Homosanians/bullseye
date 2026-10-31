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
    private readonly TimeProvider _time;
    private TimeSpan _clockOffset;

    public OnvifCameraSession(DiscoveredDevice device, ProbeLogin login, TimeProvider time, ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(login);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(loggers);
        _login = login;
        _time = time;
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
        _clockOffset = await _client.SyncClockAsync(cancellation).ConfigureAwait(false);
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

    /// <summary>
    /// V8: the ONVIF audio calls of the first media service, and a DESCRIBE of each profile's stream. A call the camera refuses
    /// leaves its column "not read"; a stream that cannot be described is a note in fixed words.
    /// </summary>
    public async Task<AudioReading> ReadAudioAsync(CancellationToken cancellation)
    {
        var notes = new List<string>();
        string? sources = await SignedOrNullAsync(AudioProbe.GetAudioSources, cancellation).ConfigureAwait(false);
        string? configurations = await SignedOrNullAsync(AudioProbe.GetAudioEncoderConfigurations, cancellation).ConfigureAwait(false);
        string? options = await SignedOrNullAsync(AudioProbe.GetAudioEncoderConfigurationOptions, cancellation).ConfigureAwait(false);
        string? outputs = await SignedOrNullAsync(AudioProbe.GetAudioOutputs, cancellation).ConfigureAwait(false);
        var streams = new List<AudioStreamLine>();
        foreach (MediaProfile profile in await GetProfilesAsync(cancellation).ConfigureAwait(false))
        {
            try
            {
                Uri address = await GetStreamUriAsync(profile.Token, cancellation).ConfigureAwait(false);
                (string? sdp, string? problem) = await AudioProbe.DescribeAsync(address, _login.UserName, _login.Password, cancellation).ConfigureAwait(false);
                if (sdp is null)
                {
                    notes.Add($"stream {profile.Name}: {problem}");
                    continue;
                }

                streams.AddRange(AudioProbe.ParseSdp(profile.Name, sdp));
            }
            catch (Exception e) when (e is OnvifException or IOException or System.Net.Sockets.SocketException or OperationCanceledException or UriFormatException)
            {
                notes.Add($"stream {profile.Name}: could not be described ({e.GetType().Name})");
            }
        }

        return new AudioReading(
            sources is null ? null : AudioProbe.CountElements(sources, "AudioSources"),
            configurations is null ? [] : AudioProbe.ParseEncoderConfigurations(configurations),
            options is null ? [] : AudioProbe.ParseEncoderOptions(options),
            outputs is null ? null : AudioProbe.CountElements(outputs, "AudioOutputs"),
            streams,
            notes);
    }

    /// <summary>V10: a read of the Dahua talk collection. Nothing is played; only GET is sent.</summary>
    public async Task<TalkReading> ReadTalkAsync(CancellationToken cancellation)
    {
        var address = new Uri(_deviceService, AudioProbe.TalkPath);
        AllowLogin(address);
        try
        {
            using HttpResponseMessage response = await _http.GetAsync(address, cancellation).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
            return new TalkReading((int)response.StatusCode, AudioProbe.ParseTalk(body), null);
        }
        catch (HttpRequestException e)
        {
            return new TalkReading(null, [], $"no answer ({e.GetType().Name})");
        }
    }

    /// <summary>A signed request to the first media service; null when the camera refuses or answers with a fault.</summary>
    private async Task<string?> SignedOrNullAsync(string body, CancellationToken cancellation)
    {
        byte[] nonce = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
        string security = OnvifMessages.UsernameToken(_login.UserName, _login.Password, nonce, _time.GetUtcNow() + _clockOffset);
        using var content = new StringContent(OnvifMessages.Envelope(body, security), System.Text.Encoding.UTF8);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/soap+xml") { CharSet = "utf-8" };
        try
        {
            using HttpResponseMessage response = await _http.PostAsync(Media, content, cancellation).ConfigureAwait(false);
            string reply = await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
            return response.IsSuccessStatusCode && OnvifMessages.ParseFaultParts(reply) is null ? reply : null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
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
