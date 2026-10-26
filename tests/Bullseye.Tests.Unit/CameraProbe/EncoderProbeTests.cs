using Bullseye.Control.Onvif;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tools.CameraProbe;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.CameraProbe;

/// <summary>The probe's <c>encoders</c> table, over the simulated camera.</summary>
public class EncoderProbeTests
{
    private static readonly Uri Device = new("http://192.0.2.10:8581/onvif/device_service");
    private static readonly CancellationToken None = CancellationToken.None;
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 25, 8, 0, 0, TimeSpan.Zero));

    private async Task<string[]> TableOf(SimulatedCamera camera)
    {
        var responder = new OnvifResponder(camera, _time);
#pragma warning disable CA2000 // The client lives as long as the test.
        var client = new OnvifClient(new HttpClient(new SimulatedCameraHandler(responder)), Device, _time, NullLogger<OnvifClient>.Instance);
#pragma warning restore CA2000
        await client.SyncClockAsync(None);
        client.SetCredentials("viewer", "sim-password");
        Uri media = (await client.FindMediaServiceAsync(None))!;
        Uri? media2 = await client.GetMedia2ServiceAsync(None);
        ProfilesFound found = await ProfileDiscovery.FindAsync(client, media, media2, mediaNamedByCamera: true, None);
        IReadOnlyList<ProfileEncoderReport> reports = await EncoderProbe.ReadAsync(client, media, media2, found.Profiles, None);
        return [.. EncoderProbe.Rows("Sim (camera 1)", reports, text => text ?? string.Empty)];
    }

    [Fact]
    public async Task A_camera_that_lists_every_configuration_shows_each_one_for_the_profile_and_what_is_picked()
    {
        string[] rows = await TableOf(SimulatedCamera.Cam2 with { ListsEveryEncoderConfiguration = true });

        Assert.Equal(4, rows.Length);
        string[] sub = [.. rows.Where(row => row.StartsWith("| Sim (camera 1) | sub |", StringComparison.Ordinal))];
        Assert.Equal(2, sub.Length);
        Assert.Contains("| enc_sub | enc_sub | 2 | enc_main | H265 | 1280x720 | 25 | 30 | H265 640x360 25 fps GOP 30 |", sub[0], StringComparison.Ordinal);
        Assert.Contains("| enc_sub | H265 | 640x360 |", sub[1], StringComparison.Ordinal);
        Assert.All(rows, row => Assert.DoesNotContain("192.0.2", row, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_camera_that_lists_only_the_first_configuration_shows_that_the_code_picks_none_for_the_sub_stream()
    {
        string[] rows = await TableOf(SimulatedCamera.Cam2 with { ListsOnlyFirstEncoderConfiguration = true });

        string sub = Assert.Single(rows, row => row.StartsWith("| Sim (camera 1) | sub |", StringComparison.Ordinal));
        Assert.Contains("| 1 | enc_main |", sub, StringComparison.Ordinal);
        Assert.EndsWith("| none: it refuses to guess |", sub, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_first_media_service_camera_has_only_its_profile_tokens()
    {
        string[] rows = await TableOf(SimulatedCamera.Open);

        Assert.All(rows, row => Assert.Contains("| 0 |", row, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_camera_that_keeps_its_profiles_in_the_second_media_service_is_found_there_and_its_table_is_read()
    {
        string[] rows = await TableOf(SimulatedCamera.Cam2 with { RefusesFirstMediaService = true });

        Assert.Equal(2, rows.Length);
        Assert.Contains("| enc_sub |", rows[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task When_no_media_service_lists_a_profile_the_notes_say_why_in_fixed_words()
    {
        var responder = new OnvifResponder(SimulatedCamera.Cam2 with { RefusesFirstMediaService = true, RefusesMedia2Profiles = true }, _time);
#pragma warning disable CA2000 // The client lives as long as the test.
        var client = new OnvifClient(new HttpClient(new SimulatedCameraHandler(responder)), Device, _time, NullLogger<OnvifClient>.Instance);
#pragma warning restore CA2000
        await client.SyncClockAsync(None);
        client.SetCredentials("viewer", "sim-password");

        ProfilesFound found = await ProfileDiscovery.FindAsync(client, (await client.FindMediaServiceAsync(None))!, await client.GetMedia2ServiceAsync(None), mediaNamedByCamera: false, None);

        Assert.Empty(found.Profiles);
        Assert.Equal(
            [
                "the camera names no media service in GetCapabilities, so its device service was asked",
                "the first media service: refused GetProfiles (a SOAP fault)",
                "the second media service: refused GetProfiles (a SOAP fault)",
            ],
            found.Notes);
    }

    [Fact]
    public void A_bare_word_that_is_not_a_mode_is_an_error_and_an_address_is_not()
    {
        Assert.NotNull(ProbeOptions.Parse(["evnts", "192.0.2.5"]).Problem);
        Assert.NotNull(ProbeOptions.Parse(["192.0.2.5", "events"]).Problem);
        Assert.Null(ProbeOptions.Parse(["encoders", "192.0.2.5", "cam.example.test", "http://192.0.2.6/onvif/device_service", "[2001:db8::1]"]).Problem);
        Assert.Contains("events|encoders", ProbeOptions.Usage, StringComparison.Ordinal);
    }

    [Fact]
    public void Each_mode_is_chosen_by_its_first_word_and_the_plain_listing_by_none()
    {
        ProbeOptions events = ProbeOptions.Parse(["events", "--verbose", "192.0.2.5"]);
        ProbeOptions encoders = ProbeOptions.Parse(["encoders", "192.0.2.5"]);
        ProbeOptions plain = ProbeOptions.Parse(["192.0.2.5"]);

        Assert.Equal((true, false), (events.Events, events.Encoders));
        Assert.Equal((false, true), (encoders.Events, encoders.Encoders));
        Assert.Equal((false, false), (plain.Events, plain.Encoders));
        Assert.Equal(["192.0.2.5"], events.Addresses);
        Assert.True(events.Verbose);
        Assert.Null(events.Problem);
    }

    [Fact]
    public void The_encoders_word_selects_the_mode()
    {
        Assert.True(ProbeOptions.Parse(["encoders"]).Encoders);
        Assert.Empty(ProbeOptions.Parse(["encoders", "192.0.2.5"]).DebugCameras);
        Assert.False(ProbeOptions.Parse(["192.0.2.5"]).Encoders);
    }
}
