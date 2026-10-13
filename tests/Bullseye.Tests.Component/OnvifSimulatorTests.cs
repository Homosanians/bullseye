using System.Diagnostics;
using System.Net;
using System.Text;
using Bullseye.Control.Onvif;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Component;

/// <summary>
/// The real ONVIF client against the simulator's cameras, over HTTP: what the adoption wizard
/// will read from each of them, with the right login, a wrong one and none. What each camera
/// is expected to say is written out here and not taken from the simulator's own code.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public sealed class OnvifSimulatorTests : IDisposable
{
    /// <summary>Long enough for a loaded machine; no test waits this long when the simulator works.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private static readonly Dictionary<string, Expected> Cameras = new()
    {
        ["cam1"] = new(0, "CameraSim", "H264 Dual", NeedsLogin: true, SecondMediaService: true,
            [new("main", "H264", 1280, 720, "/cam1/main"), new("sub", "H264", 640, 360, "/cam1/sub")]),
        ["cam2"] = new(1, "CameraSim", "H265 Dual", NeedsLogin: true, SecondMediaService: true,
            [new("main", "H265", 1280, 720, "/cam2/main"), new("sub", "H265", 640, 360, "/cam2/sub")]),
        ["secure"] = new(2, "CameraSim", "H264 Single", NeedsLogin: true, SecondMediaService: true,
            [new("main", "H264", 640, 360, "/secure/main")]),
        ["no-name"] = new(3, "H264", "IPC_SIM98566_S38", NeedsLogin: true, SecondMediaService: true,
            [new("mainStream", "H265", 1280, 720, "/cam2/main"), new("subStream", "H265", 640, 360, "/cam2/sub"), new("snapStream", "JPEG", 640, 360, "/noname/snap")]),
        ["open"] = new(4, "CameraSim", "H264 Open", NeedsLogin: false, SecondMediaService: false,
            [new("main", "H264", 1280, 720, "/cam1/main"), new("sub", "H264", 640, 360, "/cam1/sub")]),
        ["elsewhere"] = new(5, "CameraSim", "H264 Elsewhere", NeedsLogin: true, SecondMediaService: true,
            [new("main", "H264", 1280, 720, "/cam1/main"), new("sub", "H264", 640, 360, "/cam1/sub")]),
    };

    private const int Slow = 6;
    private const int Silent = 7;

    private readonly HttpClient _http = new() { Timeout = Patience };

    public void Dispose() => _http.Dispose();

    [OnvifSimulatorTheory]
    [InlineData("cam1")]
    [InlineData("cam2")]
    [InlineData("secure")]
    [InlineData("no-name")]
    [InlineData("open")]
    [InlineData("elsewhere")]
    public async Task With_the_right_login_the_client_reads_the_whole_camera(string name)
    {
        Expected camera = Cameras[name];
        Uri device = OnvifSim.DeviceService(camera.Offset);
        OnvifClient client = Client(camera.Offset, CameraSim.Password);
        using var patience = new CancellationTokenSource(Patience);

        await client.SyncClockAsync(patience.Token);
        DeviceInformation information = await client.GetDeviceInformationAsync(patience.Token);
        Uri media = await client.GetMediaServiceAsync(patience.Token);
        Uri? media2 = await client.GetMedia2ServiceAsync(patience.Token);
        IReadOnlyList<MediaProfile> profiles = await client.GetProfilesAsync(media, patience.Token);

        Assert.Equal((camera.Manufacturer, camera.Model, "1.0"), (information.Manufacturer, information.Model, information.FirmwareVersion));

        // Also for the camera that names another host: the client keeps the address it reached the camera on.
        Assert.Equal(new Uri(device, "/onvif/media"), media);
        Assert.Equal(camera.SecondMediaService ? new Uri(device, "/onvif/media2") : null, media2);
        Assert.Equal(
            camera.Profiles.Select(profile => (profile.Token, (string?)profile.Encoding, (int?)profile.Width, (int?)profile.Height)),
            profiles.Select(profile => (profile.Token, profile.Encoding, profile.Width, profile.Height)));

        foreach (ExpectedProfile profile in camera.Profiles)
        {
            Uri stream = await client.GetStreamUriAsync(media, profile.Token, patience.Token);
            Assert.Equal(("rtsp", OnvifSim.RtspPort, profile.RtspPath), (stream.Scheme, stream.Port, stream.AbsolutePath));
            if (name != "elsewhere")
            {
                // Like a real camera, it names the host it was asked on. What the client reports for
                // a camera that names another host is the client's business and is not pinned here.
                Assert.Equal(device.Host, stream.Host);
            }

            IReadOnlyList<EncoderOptions> options = await client.GetEncoderOptionsAsync(media, media2, profile.Token, patience.Token);
            string[] codecs = (profile.Encoding, camera.SecondMediaService) switch
            {
                ("JPEG", _) => ["JPEG"],
                ("H265", true) => ["H265", "H264"],
                ("H264", true) => ["H264", "H265"],
                _ => ["H264"],
            };
            Assert.Equal(codecs, options.Select(option => option.Encoding));
            Assert.All(options, option =>
            {
                Assert.Equal([new Resolution(profile.Width, profile.Height), new Resolution(profile.Width / 2, profile.Height / 2)], option.Resolutions);
                Assert.False(string.IsNullOrEmpty(option.FrameRates));
                Assert.Equal("32-8192", option.BitrateKbps);
                Assert.Equal(option.Encoding == "JPEG" ? null : "1-300", option.GovLength);
            });
            Assert.True(await client.RequestKeyframeAsync(media, profile.Token, patience.Token));
        }
    }

    [OnvifSimulatorTheory]
    [InlineData("cam1", "not-the-password")]
    [InlineData("cam1", null)]
    [InlineData("cam2", "not-the-password")]
    [InlineData("cam2", null)]
    [InlineData("secure", "not-the-password")]
    [InlineData("secure", null)]
    [InlineData("no-name", "not-the-password")]
    [InlineData("no-name", null)]
    [InlineData("elsewhere", "not-the-password")]
    [InlineData("elsewhere", null)]
    public async Task With_a_wrong_login_or_none_the_client_reads_the_clock_and_nothing_else(string name, string? password)
    {
        Expected camera = Cameras[name];
        OnvifClient client = Client(camera.Offset, password);
        Uri media = new(OnvifSim.DeviceService(camera.Offset), "/onvif/media");
        using var patience = new CancellationTokenSource(Patience);

        TimeSpan offset = await client.SyncClockAsync(patience.Token);

        // The simulator's clock is this machine's, give or take what a container's clock is off by.
        Assert.InRange(offset, TimeSpan.FromMinutes(-10), TimeSpan.FromMinutes(10));
        await Assert.ThrowsAsync<OnvifException>(() => client.GetDeviceInformationAsync(patience.Token));
        await Assert.ThrowsAsync<OnvifException>(() => client.GetMediaServiceAsync(patience.Token));
        await Assert.ThrowsAsync<OnvifException>(() => client.GetProfilesAsync(media, patience.Token));
        await Assert.ThrowsAsync<OnvifException>(() => client.GetStreamUriAsync(media, camera.Profiles[0].Token, patience.Token));
        Assert.Null(await client.GetMedia2ServiceAsync(patience.Token));
        Assert.Empty(await client.GetEncoderOptionsAsync(media, media, camera.Profiles[0].Token, patience.Token));
        Assert.False(await client.RequestKeyframeAsync(media, camera.Profiles[0].Token, patience.Token));
    }

    [OnvifSimulatorTheory]
    [InlineData("viewer", "not-the-password")]
    [InlineData("someone", "sim-password")]
    [InlineData(null, null)]
    public async Task A_refused_login_is_a_soap_fault_that_says_not_authorized(string? user, string? password)
    {
        string? security = user is null ? null : await LoginAsync(0, user, password!, TimeSpan.Zero);

        (HttpStatusCode status, string? contentType, string body) = await PostAsync(0, OnvifMessages.Envelope(OnvifMessages.GetDeviceInformation, security));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("application/soap+xml", contentType);
        Assert.Contains("(ter:NotAuthorized)", OnvifMessages.ParseFault(body), StringComparison.Ordinal);
        Assert.DoesNotContain("Manufacturer", body, StringComparison.Ordinal);
    }

    [OnvifSimulatorFact]
    public async Task The_right_login_signed_with_a_time_far_from_the_cameras_clock_is_refused()
    {
        string security = await LoginAsync(0, CameraSim.User, CameraSim.Password, TimeSpan.FromHours(1));

        (HttpStatusCode status, _, string body) = await PostAsync(0, OnvifMessages.Envelope(OnvifMessages.GetDeviceInformation, security));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("(ter:NotAuthorized)", OnvifMessages.ParseFault(body), StringComparison.Ordinal);
    }

    [OnvifSimulatorTheory]
    [InlineData(null)]
    [InlineData("not-the-password")]
    public async Task The_open_camera_answers_without_a_login_and_whatever_login_it_is_sent(string? password)
    {
        Expected camera = Cameras["open"];
        OnvifClient client = Client(camera.Offset, password);
        using var patience = new CancellationTokenSource(Patience);

        DeviceInformation information = await client.GetDeviceInformationAsync(patience.Token);
        Uri media = await client.GetMediaServiceAsync(patience.Token);
        IReadOnlyList<MediaProfile> profiles = await client.GetProfilesAsync(media, patience.Token);

        Assert.Equal("H264 Open", information.Model);
        Assert.Equal(["main", "sub"], profiles.Select(profile => profile.Token));
    }

    [OnvifSimulatorFact]
    public async Task The_camera_that_names_another_host_does_so_in_what_it_sends()
    {
        string security = await LoginAsync(5, CameraSim.User, CameraSim.Password, TimeSpan.Zero);

        (_, _, string capabilities) = await PostAsync(5, OnvifMessages.Envelope(OnvifMessages.GetMediaCapabilities, security));
        (_, _, string stream) = await PostAsync(5, OnvifMessages.Envelope(OnvifMessages.GetStreamUri("main"), security));

        Assert.Equal(new Uri("http://192.0.2.77/onvif/media"), OnvifMessages.ParseMediaServiceAddress(capabilities));
        Assert.Contains($"<tt:Uri>rtsp://192.0.2.77:{OnvifSim.RtspPort}/cam1/main</tt:Uri>", stream, StringComparison.Ordinal);
    }

    [OnvifSimulatorTheory]
    [InlineData("<GetNetworkInterfaces xmlns=\"http://www.onvif.org/ver10/device/wsdl\"/>", "(ter:ActionNotSupported)")]
    [InlineData("<Reboot xmlns=\"http://example.invalid/none\"/>", "(ter:ActionNotSupported)")]
    [InlineData("<GetStreamUri xmlns=\"http://www.onvif.org/ver10/media/wsdl\"><ProfileToken>no-such-profile</ProfileToken></GetStreamUri>", "(ter:NoProfile)")]
    public async Task A_call_the_simulator_does_not_have_gets_a_fault_and_the_camera_goes_on_answering(string call, string fault)
    {
        // The open camera, so the call is judged and not the login.
        (HttpStatusCode status, string? contentType, string body) = await PostAsync(4, OnvifMessages.Envelope(call));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("application/soap+xml", contentType);
        Assert.Contains(fault, OnvifMessages.ParseFault(body), StringComparison.Ordinal);
        Assert.NotEqual(default, await CameraTimeAsync(4));
    }

    [OnvifSimulatorTheory]
    [InlineData("")]
    [InlineData("not xml at all")]
    [InlineData("<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body>")]
    [InlineData("<!DOCTYPE a [<!ENTITY e \"x\">]><a>&e;</a>")]
    public async Task A_request_that_is_no_soap_envelope_gets_a_fault_and_the_camera_goes_on_answering(string request)
    {
        (HttpStatusCode status, _, string body) = await PostAsync(0, request);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("(ter:WellFormed)", OnvifMessages.ParseFault(body), StringComparison.Ordinal);
        Assert.NotEqual(default, await CameraTimeAsync(0));
    }

    [OnvifSimulatorFact]
    public async Task What_is_not_a_post_to_an_onvif_address_is_turned_away_without_a_reply_body()
    {
        using var patience = new CancellationTokenSource(Patience);
        using HttpResponseMessage get = await _http.GetAsync(OnvifSim.DeviceService(0), patience.Token);
        using var content = new StringContent(OnvifMessages.Envelope(OnvifMessages.GetSystemDateAndTime), Encoding.UTF8, "application/soap+xml");
        using HttpResponseMessage elsewhere = await _http.PostAsync(new Uri(OnvifSim.DeviceService(0), "/admin"), content, patience.Token);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, elsewhere.StatusCode);
        Assert.NotEqual(default, await CameraTimeAsync(0));
    }

    /// <summary>
    /// The simulator takes 64 KB of request. More gets HTTP 413 whether the body states its length
    /// or comes in chunks, and a body of exactly the limit is read and judged as a request.
    /// </summary>
    [OnvifSimulatorTheory]
    [InlineData(64 * 1024, false, HttpStatusCode.BadRequest)]
    [InlineData(64 * 1024, true, HttpStatusCode.BadRequest)]
    [InlineData((64 * 1024) + 1, false, HttpStatusCode.RequestEntityTooLarge)]
    [InlineData((64 * 1024) + 1, true, HttpStatusCode.RequestEntityTooLarge)]
    [InlineData(100 * 1024, false, HttpStatusCode.RequestEntityTooLarge)]
    [InlineData(100 * 1024, true, HttpStatusCode.RequestEntityTooLarge)]
    public async Task A_request_over_the_size_limit_is_refused_the_same_way_with_a_stated_length_and_in_chunks(int bytes, bool chunked, HttpStatusCode expected)
    {
        using var patience = new CancellationTokenSource(Patience);
        using var request = new HttpRequestMessage(HttpMethod.Post, OnvifSim.DeviceService(0))
        {
            Content = new ByteArrayContent(Encoding.ASCII.GetBytes(new string('x', bytes))),
        };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/soap+xml");
        request.Headers.TransferEncodingChunked = chunked;

        using HttpResponseMessage reply = await _http.SendAsync(request, patience.Token);
        string body = await reply.Content.ReadAsStringAsync(patience.Token);

        Assert.Equal(expected, reply.StatusCode);
        if (expected == HttpStatusCode.RequestEntityTooLarge)
        {
            Assert.Empty(body);
        }
        else
        {
            Assert.Contains("(ter:WellFormed)", OnvifMessages.ParseFault(body), StringComparison.Ordinal);
        }

        Assert.NotEqual(default, await CameraTimeAsync(0));
    }

    [OnvifSimulatorFact]
    public async Task The_slow_camera_answers_after_two_seconds_and_a_caller_that_will_not_wait_gets_nothing()
    {
        OnvifClient client = Client(Slow, CameraSim.Password);
        using var patience = new CancellationTokenSource(Patience);

        long started = Stopwatch.GetTimestamp();
        await client.SyncClockAsync(patience.Token);
        TimeSpan took = Stopwatch.GetElapsedTime(started);
        DeviceInformation information = await client.GetDeviceInformationAsync(patience.Token);

        // Only a lower bound: a loaded machine makes it slower, never faster.
        Assert.True(took >= TimeSpan.FromSeconds(1.9), $"The slow camera answered after {took.TotalSeconds:F2} s.");
        Assert.Equal("H264 Slow", information.Model);

        using var impatient = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetDeviceInformationAsync(impatient.Token));
    }

    [OnvifSimulatorFact]
    public async Task The_silent_camera_takes_the_request_and_never_answers()
    {
        OnvifClient client = Client(Silent, CameraSim.Password);

        // The connection is made and the request is sent; then nothing comes back until the caller gives up.
        using var first = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        long started = Stopwatch.GetTimestamp();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SyncClockAsync(first.Token));
        Assert.True(Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(1.9), "The request ended before the caller gave up.");

        // Giving up left nothing behind that stops the next attempt from being taken, or the other cameras from answering.
        using var second = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetDeviceInformationAsync(second.Token));
        Assert.NotEqual(default, await CameraTimeAsync(0));
    }

    private OnvifClient Client(int offset, string? password)
    {
        var client = new OnvifClient(_http, OnvifSim.DeviceService(offset), TimeProvider.System, NullLogger<OnvifClient>.Instance);
        if (password is not null)
        {
            client.SetCredentials(CameraSim.User, password);
        }

        return client;
    }

    private async Task<(HttpStatusCode Status, string? ContentType, string Body)> PostAsync(int offset, string request)
    {
        using var patience = new CancellationTokenSource(Patience);
        using var content = new StringContent(request, Encoding.UTF8, "application/soap+xml");
        using HttpResponseMessage reply = await _http.PostAsync(OnvifSim.DeviceService(offset), content, patience.Token);
        return (reply.StatusCode, reply.Content.Headers.ContentType?.MediaType, await reply.Content.ReadAsStringAsync(patience.Token));
    }

    /// <summary>A login header signed with the camera's own time, moved by <paramref name="skew"/>.</summary>
    private async Task<string> LoginAsync(int offset, string user, string password, TimeSpan skew)
    {
        DateTimeOffset cameraTime = await CameraTimeAsync(offset);
        return OnvifMessages.UsernameToken(user, password, [1, 2, 3, 4, 5, 6, 7, 8], cameraTime + skew);
    }

    /// <summary>The camera's own clock, which a login has to be signed with.</summary>
    private async Task<DateTimeOffset> CameraTimeAsync(int offset)
    {
        (HttpStatusCode status, _, string body) = await PostAsync(offset, OnvifMessages.Envelope(OnvifMessages.GetSystemDateAndTime));
        Assert.Equal(HttpStatusCode.OK, status);
        return OnvifMessages.ParseSystemDateAndTime(body) ?? throw new InvalidOperationException("The camera's clock could not be read.");
    }

    private sealed record Expected(int Offset, string Manufacturer, string Model, bool NeedsLogin, bool SecondMediaService, ExpectedProfile[] Profiles);

    private sealed record ExpectedProfile(string Token, string Encoding, int Width, int Height, string RtspPath);
}
