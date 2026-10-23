using Bullseye.Control.Onvif;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.CameraSim;

/// <summary>The simulated camera, driven by the real ONVIF client: what the wizard will see.</summary>
public class OnvifResponderTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 13, 8, 0, 0, TimeSpan.Zero);
    private static readonly Uri Device = new("http://192.0.2.10:8581/onvif/device_service");
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly ManualTimeProvider _time = new(Now);

    private OnvifClient ClientFor(OnvifResponder responder, string? password = "sim-password")
    {
#pragma warning disable CA2000 // The client lives as long as the test.
        var client = new OnvifClient(new HttpClient(new SimulatedCameraHandler(responder)), Device, _time, NullLogger<OnvifClient>.Instance);
#pragma warning restore CA2000
        if (password is not null)
        {
            client.SetCredentials("viewer", password);
        }

        return client;
    }

    [Fact]
    public async Task The_wizards_read_steps_work_against_the_simulated_camera()
    {
        OnvifClient client = ClientFor(new OnvifResponder(SimulatedCamera.Cam1, _time));

        await client.SyncClockAsync(None);
        DeviceInformation information = await client.GetDeviceInformationAsync(None);
        Uri media = await client.GetMediaServiceAsync(None);
        IReadOnlyList<MediaProfile> profiles = await client.GetProfilesAsync(media, None);
        Uri main = await client.GetStreamUriAsync(media, "main", None);
        Uri sub = await client.GetStreamUriAsync(media, "sub", None);

        Assert.Equal(new DeviceInformation("CameraSim", "H264 Dual", "1.0"), information);
        Assert.Equal(new Uri("http://192.0.2.10:8581/onvif/media"), media);
        Assert.Equal(["main", "sub"], profiles.Select(profile => profile.Token));
        Assert.Equal(("H264", 1280, 720), (profiles[0].Encoding, profiles[0].Width, profiles[0].Height));
        Assert.Equal(("H264", 640, 360), (profiles[1].Encoding, profiles[1].Width, profiles[1].Height));
        Assert.Equal(new Uri("rtsp://192.0.2.10:8554/cam1/main"), main);
        Assert.Equal(new Uri("rtsp://192.0.2.10:8554/cam1/sub"), sub);
    }

    [Fact]
    public async Task The_h265_camera_says_so_and_offers_encoder_options_through_the_second_media_service()
    {
        OnvifClient client = ClientFor(new OnvifResponder(SimulatedCamera.Cam2, _time));
        await client.SyncClockAsync(None);
        Uri media = await client.GetMediaServiceAsync(None);

        IReadOnlyList<MediaProfile> profiles = await client.GetProfilesAsync(media, None);
        Uri? media2 = await client.GetMedia2ServiceAsync(None);
        IReadOnlyList<EncoderOptions> options = await client.GetEncoderOptionsAsync(media, media2, "main", None);

        Assert.All(profiles, profile => Assert.Equal("H265", profile.Encoding));
        Assert.Equal(new Uri("http://192.0.2.10:8581/onvif/media2"), media2);
        Assert.Contains(options, option => option.Encoding == "H265");
        Assert.True(await client.RequestKeyframeAsync(media, "main", None));
    }

    [Fact]
    public async Task The_second_media_service_offers_both_codecs_with_everything_the_client_reads()
    {
        OnvifClient client = ClientFor(new OnvifResponder(SimulatedCamera.Cam2, _time));
        await client.SyncClockAsync(None);
        Uri media = await client.GetMediaServiceAsync(None);

        IReadOnlyList<EncoderOptions> options = await client.GetEncoderOptionsAsync(media, await client.GetMedia2ServiceAsync(None), "sub", None);

        Assert.Equal(["H265", "H264"], options.Select(option => option.Encoding));
        Assert.All(options, option =>
        {
            Assert.Equal([new Resolution(640, 360), new Resolution(320, 180)], option.Resolutions);
            Assert.StartsWith("25, 24, 23", option.FrameRates, StringComparison.Ordinal);
            Assert.EndsWith(", 2, 1", option.FrameRates, StringComparison.Ordinal);
            Assert.Equal("1-300", option.GovLength);
            Assert.Equal("32-8192", option.BitrateKbps);
        });
    }

    [Fact]
    public async Task The_first_media_service_offers_h264_with_ranges_the_client_reads()
    {
        OnvifClient client = ClientFor(new OnvifResponder(SimulatedCamera.Cam1, _time));
        await client.SyncClockAsync(None);
        Uri media = await client.GetMediaServiceAsync(None);

        EncoderOptions option = Assert.Single(await client.GetEncoderOptionsAsync(media, media2Service: null, "main", None));

        Assert.Equal("H264", option.Encoding);
        Assert.Equal([new Resolution(1280, 720), new Resolution(640, 360)], option.Resolutions);
        Assert.Equal("1-25", option.FrameRates);
        Assert.Equal("1-300", option.GovLength);
        Assert.Equal("32-8192", option.BitrateKbps);
    }

    [Fact]
    public async Task The_clock_is_read_without_a_login_and_everything_else_needs_one()
    {
        var responder = new OnvifResponder(SimulatedCamera.Cam1, _time);
        OnvifClient wrong = ClientFor(responder, password: "not-the-password");

        await wrong.SyncClockAsync(None);

        OnvifException error = await Assert.ThrowsAsync<OnvifException>(() => wrong.GetDeviceInformationAsync(None));
        Assert.True(error.IsLoginRefused);
    }

    [Fact]
    public async Task A_request_without_a_login_is_refused()
    {
        OnvifClient anonymous = ClientFor(new OnvifResponder(SimulatedCamera.Cam1, _time), password: null);
        await anonymous.SyncClockAsync(None);

        await Assert.ThrowsAsync<OnvifException>(() => anonymous.GetDeviceInformationAsync(None));
        Assert.Contains(
            "NotAuthorized",
            OnvifMessages.ParseFault(new OnvifResponder(SimulatedCamera.Cam1, _time).Handle(OnvifMessages.Envelope(OnvifMessages.GetDeviceInformation), "192.0.2.10:8581").Body),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_camera_whose_clock_is_an_hour_off_accepts_a_login_signed_with_its_own_time_only()
    {
        var responder = new OnvifResponder(SimulatedCamera.Cam1, _time) { ClockOffset = TimeSpan.FromHours(-1) };

        OnvifClient unsynced = ClientFor(responder);
        await Assert.ThrowsAsync<OnvifException>(() => unsynced.GetDeviceInformationAsync(None));

        OnvifClient synced = ClientFor(responder);
        Assert.Equal(TimeSpan.FromHours(-1), await synced.SyncClockAsync(None));
        Assert.Equal("CameraSim", (await synced.GetDeviceInformationAsync(None)).Manufacturer);
    }

    [Fact]
    public async Task The_single_stream_camera_offers_one_profile()
    {
        OnvifClient client = ClientFor(new OnvifResponder(SimulatedCamera.Secure, _time));
        await client.SyncClockAsync(None);
        Uri media = await client.GetMediaServiceAsync(None);

        MediaProfile only = Assert.Single(await client.GetProfilesAsync(media, None));

        Assert.Equal(new Uri("rtsp://192.0.2.10:8554/secure/main"), await client.GetStreamUriAsync(media, only.Token, None));
    }

    [Fact]
    public async Task The_no_name_camera_calls_its_maker_H264_and_lists_a_snapshot_after_its_two_streams()
    {
        OnvifClient client = ClientFor(new OnvifResponder(SimulatedCamera.NoName, _time));
        await client.SyncClockAsync(None);
        Uri media = await client.GetMediaServiceAsync(None);

        DeviceInformation information = await client.GetDeviceInformationAsync(None);
        IReadOnlyList<MediaProfile> profiles = await client.GetProfilesAsync(media, None);
        IReadOnlyList<EncoderOptions> snapshot = await client.GetEncoderOptionsAsync(media, await client.GetMedia2ServiceAsync(None), "snapStream", None);

        Assert.Equal("H264", information.Manufacturer);
        Assert.Equal(["mainStream", "subStream", "snapStream"], profiles.Select(profile => profile.Token));
        Assert.Equal(["H265", "H265", "JPEG"], profiles.Select(profile => profile.Encoding));
        Assert.Equal("JPEG", Assert.Single(snapshot).Encoding);
    }

    [Fact]
    public async Task The_open_camera_answers_without_a_login_and_whatever_login_it_is_sent()
    {
        var responder = new OnvifResponder(SimulatedCamera.Open, _time);

        Assert.Equal("H264 Open", (await ClientFor(responder, password: null).GetDeviceInformationAsync(None)).Model);
        Assert.Equal("H264 Open", (await ClientFor(responder, password: "not-the-password").GetDeviceInformationAsync(None)).Model);
    }

    [Fact]
    public async Task A_camera_without_the_second_media_service_gives_its_options_through_the_first()
    {
        OnvifClient client = ClientFor(new OnvifResponder(SimulatedCamera.Open, _time), password: null);
        Uri media = await client.GetMediaServiceAsync(None);

        Uri? media2 = await client.GetMedia2ServiceAsync(None);
        IReadOnlyList<EncoderOptions> options = await client.GetEncoderOptionsAsync(media, media2, "main", None);

        Assert.Null(media2);
        Assert.Equal("H264", Assert.Single(options).Encoding);
    }

    [Fact]
    public async Task A_camera_that_names_another_host_is_still_asked_on_the_address_it_was_reached_on()
    {
        var handler = new SimulatedCameraHandler(new OnvifResponder(SimulatedCamera.Elsewhere, _time));
#pragma warning disable CA2000 // The client lives as long as the test.
        var client = new OnvifClient(new HttpClient(handler), Device, _time, NullLogger<OnvifClient>.Instance);
#pragma warning restore CA2000
        client.SetCredentials("viewer", "sim-password");
        await client.SyncClockAsync(None);

        Uri media = await client.GetMediaServiceAsync(None);
        Uri? media2 = await client.GetMedia2ServiceAsync(None);
        Uri stream = await client.GetStreamUriAsync(media, "main", None);

        // The camera said http://192.0.2.77/onvif/media; the client keeps the host and port it used.
        Assert.Equal(new Uri("http://192.0.2.10:8581/onvif/media"), media);
        Assert.Equal(new Uri("http://192.0.2.10:8581/onvif/media2"), media2);

        // Which host the client reports for the stream is its own business (it keeps the camera's
        // today and its own host once it rewrites stream addresses too); the rest is the camera's.
        Assert.Equal(("rtsp", 8554, "/cam1/main"), (stream.Scheme, stream.Port, stream.AbsolutePath));
    }

    [Fact]
    public async Task A_camera_reached_over_https_is_asked_over_https_on_the_same_host_and_port_even_when_it_names_plain_http()
    {
        var seen = new List<Uri>();
        var recording = new RecordingHandler(seen) { InnerHandler = new SimulatedCameraHandler(new OnvifResponder(SimulatedCamera.Elsewhere, _time)) };
#pragma warning disable CA2000 // The client lives as long as the test.
        var client = new OnvifClient(new HttpClient(recording), new Uri("https://192.0.2.10:8443/onvif/device_service"), _time, NullLogger<OnvifClient>.Instance);
#pragma warning restore CA2000
        client.SetCredentials("viewer", "sim-password");
        await client.SyncClockAsync(None);

        Uri media = await client.GetMediaServiceAsync(None);
        Uri? first = await client.FindMediaServiceAsync(None);
        Uri? second = await client.GetMedia2ServiceAsync(None);
        await client.GetProfilesAsync(second!, None);

        // The camera named http://192.0.2.77/onvif/media: its login is signed for the pinned address only.
        Assert.Equal(new Uri("https://192.0.2.10:8443/onvif/media"), media);
        Assert.Equal(media, first);
        Assert.Equal(new Uri("https://192.0.2.10:8443/onvif/media2"), second);
        Assert.NotEmpty(seen);
        Assert.All(seen, uri => Assert.Equal(("https", "192.0.2.10", 8443), (uri.Scheme, uri.Host, uri.Port)));
    }

    private sealed class RecordingHandler(List<Uri> seen) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            seen.Add(request.RequestUri!);
            return base.SendAsync(request, cancellationToken);
        }
    }

    [Fact]
    public void A_camera_that_names_another_host_does_so_in_every_address()
    {
        var responder = new OnvifResponder(SimulatedCamera.Elsewhere, _time);

        string capabilities = responder.Handle(Signed(OnvifMessages.GetMediaCapabilities), "192.0.2.10:8581").Body;
        string stream = responder.Handle(Signed(OnvifMessages.GetStreamUri("sub")), "192.0.2.10:8581").Body;

        Assert.Equal(new Uri("http://192.0.2.77/onvif/media"), OnvifMessages.ParseMediaServiceAddress(capabilities));
        Assert.Equal(new Uri("rtsp://192.0.2.77:8554/cam1/sub"), OnvifMessages.ParseStreamUri(stream));
    }

    [Fact]
    public void The_rtsp_port_in_stream_addresses_can_be_set()
    {
        var responder = new OnvifResponder(SimulatedCamera.Cam1, _time) { RtspPort = 28554 };

        string stream = responder.Handle(Signed(OnvifMessages.GetStreamUri("main")), "[2001:db8::1]:8581").Body;

        Assert.Equal(new Uri("rtsp://[2001:db8::1]:28554/cam1/main"), OnvifMessages.ParseStreamUri(stream));
    }

    [Theory]
    [InlineData("a&b")]
    [InlineData("a<b")]
    [InlineData("a\"b'c>d:8581")]
    public void A_host_header_with_markup_in_it_stays_text_in_every_address(string authority)
    {
        var responder = new OnvifResponder(SimulatedCamera.Cam1, _time);
        string host = authority.Split(':')[0];

        string stream = responder.Handle(Signed(OnvifMessages.GetStreamUri("main")), authority).Body;
        string capabilities = responder.Handle(Signed(OnvifMessages.GetMediaCapabilities), authority).Body;
        string services = responder.Handle(Signed(OnvifMessages.GetServices), authority).Body;

        Assert.Equal($"rtsp://{host}:8554/cam1/main", System.Xml.Linq.XDocument.Parse(stream).Descendants().Single(element => element.Name.LocalName == "Uri").Value);
        Assert.All(
            System.Xml.Linq.XDocument.Parse(capabilities).Descendants().Concat(System.Xml.Linq.XDocument.Parse(services).Descendants()).Where(element => element.Name.LocalName == "XAddr"),
            address => Assert.StartsWith($"http://{authority}/onvif/", address.Value, StringComparison.Ordinal));
    }

    [Fact]
    public void The_wrong_address_ptz_camera_names_only_its_ptz_service_on_plain_http_port_80_and_the_slow_one_is_slow()
    {
        var responder = new OnvifResponder(SimulatedCamera.PtzWrongAddress, _time) { Secure = true };

        string services = responder.Handle(Signed(OnvifMessages.GetServices), "192.0.2.10:8449").Body;

        string[] addresses = [.. System.Xml.Linq.XDocument.Parse(services).Descendants().Where(element => element.Name.LocalName == "XAddr").Select(element => element.Value)];
        Assert.Contains("http://192.0.2.10:80/onvif/ptz", addresses);
        Assert.Contains("https://192.0.2.10:8449/onvif/media", addresses);
        Assert.Equal(TimeSpan.FromMilliseconds(1500), SimulatedCamera.PtzSlowHttps.AnswerDelay);
        Assert.NotNull(SimulatedCamera.PtzSlowHttps.Ptz);
    }

    [Theory]
    [InlineData("viewer", "sim-password", 0, true)]
    [InlineData("viewer", "sim-password", 29, true)]
    [InlineData("viewer", "sim-password", -29, true)]
    [InlineData("viewer", "sim-password", 31, false)]
    [InlineData("viewer", "sim-password", -31, false)]
    [InlineData("viewer", "Sim-password", 0, false)]
    [InlineData("Viewer", "sim-password", 0, false)]
    [InlineData("viewer", "", 0, false)]
    public void A_login_is_accepted_only_with_the_right_name_password_and_time(string user, string password, int secondsOff, bool accepted)
    {
        var responder = new OnvifResponder(SimulatedCamera.Cam1, _time);
        string security = OnvifMessages.UsernameToken(user, password, [1, 2, 3, 4], Now.AddSeconds(secondsOff));

        OnvifReply reply = responder.Handle(OnvifMessages.Envelope(OnvifMessages.GetDeviceInformation, security), "192.0.2.10:8581");

        Assert.Equal(accepted ? 200 : 400, reply.Status);
        Assert.Equal(accepted, OnvifMessages.ParseFault(reply.Body) is null);
    }

    [Fact]
    public void A_login_whose_digest_is_the_password_in_clear_is_refused()
    {
        var responder = new OnvifResponder(SimulatedCamera.Cam1, _time);
        string security = OnvifMessages.UsernameToken("viewer", "sim-password", [1, 2, 3, 4], Now);
        string digest = security[(security.IndexOf("PasswordDigest\">", StringComparison.Ordinal) + 16)..];
        digest = digest[..digest.IndexOf('<', StringComparison.Ordinal)];

        OnvifReply reply = responder.Handle(
            OnvifMessages.Envelope(OnvifMessages.GetDeviceInformation, security.Replace(digest, "sim-password", StringComparison.Ordinal)),
            "192.0.2.10:8581");

        Assert.Contains("NotAuthorized", OnvifMessages.ParseFault(reply.Body), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_gop15_camera_takes_a_keyframe_request_on_both_streams_and_its_streams_are_told()
    {
        var asked = new List<string>();
        OnvifClient client = ClientFor(new OnvifResponder(SimulatedCamera.Gop15, _time) { KeyframeAsked = profile => asked.Add(profile.RtspPath) });
        await client.SyncClockAsync(None);
        Uri media = await client.GetMediaServiceAsync(None);
        Uri media2 = (await client.GetMedia2ServiceAsync(None))!;

        await client.SetSynchronizationPointAsync(media, "main", media2: false, None);
        await client.SetSynchronizationPointAsync(media2, "sub", media2: true, None);

        Assert.Equal(["gop15/main", "gop15/sub"], asked);
    }

    [Fact]
    public async Task The_deaf15_camera_says_it_took_the_request_on_main_and_sends_nothing_and_refuses_it_on_sub()
    {
        var asked = new List<string>();
        OnvifClient client = ClientFor(new OnvifResponder(SimulatedCamera.Deaf15, _time) { KeyframeAsked = profile => asked.Add(profile.RtspPath) });
        await client.SyncClockAsync(None);
        Uri media = await client.GetMediaServiceAsync(None);

        Assert.True(await client.RequestKeyframeAsync(media, "main", None));
        OnvifException refused = await Assert.ThrowsAsync<OnvifException>(() => client.SetSynchronizationPointAsync(media, "sub", media2: false, None));

        Assert.Equal(OnvifFailure.Fault, refused.Failure);
        Assert.False(refused.IsLoginRefused);
        Assert.Empty(asked);
    }

    [Fact]
    public async Task A_camera_without_a_second_media_service_refuses_the_request_there()
    {
        OnvifClient client = ClientFor(new OnvifResponder(SimulatedCamera.Open, _time), password: null);
        await client.SyncClockAsync(None);

        await Assert.ThrowsAsync<OnvifException>(() => client.SetSynchronizationPointAsync(new Uri("http://192.0.2.10:8581/onvif/media2"), "main", media2: true, None));
        Assert.Equal(new Uri("http://192.0.2.10:8581/onvif/media"), await client.FindMediaServiceAsync(None));
    }

    [Theory]
    [InlineData("GetStreamUri")]
    [InlineData("SetSynchronizationPoint")]
    [InlineData("GetVideoEncoderConfigurationOptions")]
    public void A_profile_the_camera_does_not_have_gets_a_fault(string call)
    {
        var responder = new OnvifResponder(SimulatedCamera.Open, _time);

        OnvifReply reply = responder.Handle(
            OnvifMessages.Envelope($"<{call} xmlns=\"http://www.onvif.org/ver10/media/wsdl\"><ProfileToken>third</ProfileToken></{call}>"),
            "192.0.2.10:8581");

        Assert.Equal(400, reply.Status);
        Assert.Contains("NoProfile", OnvifMessages.ParseFault(reply.Body), StringComparison.Ordinal);
    }

    [Fact]
    public void A_discovery_probe_is_answered_with_what_the_discovery_client_reads()
    {
        var responder = new OnvifResponder(SimulatedCamera.Cam1, _time);

        string match = responder.ProbeMatch(OnvifMessages.DiscoveryProbe(Guid.NewGuid()), [Device]);

        DiscoveredDevice device = Assert.Single(OnvifMessages.ParseProbeMatches(match));
        Assert.Equal(Device, device.DeviceService);
        Assert.Equal("Sim cam1", device.Name);
        Assert.Equal("H264 Dual", device.Hardware);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not xml")]
    [InlineData("<a/>")]
    [InlineData("<Envelope><Body><NoSuchCall/></Body></Envelope>")]
    [InlineData("<!DOCTYPE a [<!ENTITY e \"x\">]><Envelope><Body><GetSystemDateAndTime>&e;</GetSystemDateAndTime></Body></Envelope>")]
    public void A_request_it_cannot_use_gets_a_fault_and_never_an_exception(string request)
    {
        OnvifReply reply = new OnvifResponder(SimulatedCamera.Cam1, _time).Handle(request, "192.0.2.10:8581");

        Assert.Equal(400, reply.Status);
        Assert.NotNull(OnvifMessages.ParseFault(reply.Body));
    }

    [Fact]
    public void A_call_that_is_not_simulated_gets_a_fault_that_names_it()
    {
        OnvifReply reply = new OnvifResponder(SimulatedCamera.Open, _time).Handle(
            OnvifMessages.Envelope("<GetNetworkInterfaces xmlns=\"http://www.onvif.org/ver10/device/wsdl\"/>"),
            "192.0.2.10:8581");

        Assert.Equal(400, reply.Status);
        Assert.Equal("GetNetworkInterfaces is not simulated (ter:ActionNotSupported)", OnvifMessages.ParseFault(reply.Body));
    }

    [Fact]
    public void Every_port_has_its_camera()
    {
        Assert.Equal([8581, 8582, 8583, 8584, 8585, 8586, 8587, 8588, 8589, 8590], SimulatedCamera.ByPort.Keys.Order());
        Assert.Same(SimulatedCamera.Cam1, SimulatedCamera.ByPort[8581]);
        Assert.Same(SimulatedCamera.Cam2, SimulatedCamera.ByPort[8582]);
        Assert.Same(SimulatedCamera.Secure, SimulatedCamera.ByPort[8583]);
        Assert.Same(SimulatedCamera.Gop15, SimulatedCamera.ByPort[8589]);
        Assert.Same(SimulatedCamera.Deaf15, SimulatedCamera.ByPort[8590]);
    }

    [Fact]
    public void The_moved_camera_is_cam1_on_a_known_onvif_port_outside_the_range_of_the_others()
    {
        Assert.Equal(8899, SimulatedCamera.MovedPort);
        Assert.DoesNotContain(SimulatedCamera.MovedPort, SimulatedCamera.ByPort.Keys);
        Assert.Contains(Bullseye.Control.Host.Adoption.OnvifPorts.Known, known => known.Port == SimulatedCamera.MovedPort && known.Scheme == "http");
        Assert.Equal((SimulatedCamera.Cam1.Profiles, SimulatedCamera.Cam1.UserName), (SimulatedCamera.Moved.Profiles, SimulatedCamera.Moved.UserName));
        Assert.NotEqual(SimulatedCamera.Cam1.Name, SimulatedCamera.Moved.Name);
    }

    private string Signed(string body) =>
        OnvifMessages.Envelope(body, OnvifMessages.UsernameToken("viewer", "sim-password", [1, 2, 3, 4], _time.GetUtcNow()));
}
