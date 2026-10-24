using System.Net;
using System.Text.Json;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Onvif;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// A camera that answers ONVIF and still cannot be added says which check failed, and a camera with
/// one usable profile is offered with that one. The cameras are shaped like the vendors' (the
/// simulator's Dahua and Xiongmai-style units, and variants of them), on addresses of this class.
/// </summary>
public class CameraReadDiagnosisTests
{
    private const string Password = "sim-password";
    private const string RealMonitor = "cam/realmonitor?channel=1&subtype=0&unicast=true&proto=Onvif";

    /// <summary>The cameras of this class by address, for the connector of <see cref="AdoptionApiTests.HostWithCamerasAsync"/>.</summary>
    internal static IReadOnlyDictionary<string, SimulatedCamera> Cameras { get; } = new Dictionary<string, SimulatedCamera>(StringComparer.Ordinal)
    {
        ["192.0.2.110"] = SimulatedCamera.Dahua,
        ["192.0.2.111"] = SimulatedCamera.Dahua with { Profiles = [Profile("MediaProfile00000", "H265", $"{RealMonitor}&user=viewer&password={Password}")] },
        ["192.0.2.112"] = SimulatedCamera.NvtPathLogin,
        ["192.0.2.113"] = SimulatedCamera.NvtPathLogin with { Profiles = [Profile("000", "H264", "user=streamer_password=a_b@c%41_channel=1_stream=0.sdp?real_stream")] },
        ["192.0.2.114"] = SimulatedCamera.Cam1 with { HasSecondMediaService = false, Profiles = [Profile("snap", "JPEG", "snap")] },
        ["192.0.2.121"] = SimulatedCamera.Cam1 with { Profiles = [Profile("snap", "JPEG", "snap")] },
        ["192.0.2.115"] = SimulatedCamera.Cam1 with { Profiles = [Profile("main", "H264", "main"), Profile("odd", "H264", "live;secret=sim-password/odd")] },
        ["192.0.2.116"] = SimulatedCamera.Cam1 with { HasSecondMediaService = false, Profiles = [] },
        ["192.0.2.122"] = SimulatedCamera.Cam1 with { Profiles = [] },
        ["192.0.2.123"] = SimulatedCamera.Cam1 with { RefusesFirstMediaService = true },
        ["192.0.2.125"] = SimulatedCamera.Cam1 with { Profiles = [Profile("a", "H264", "a?user=xuser&pwd=xpass"), Profile("b", "H264", "b"), Profile("c", "H264", "c")] },
        ["192.0.2.126"] = SimulatedCamera.Cam1 with { Profiles = [new SimulatedProfile("big", "big", string.Empty, 1920, 1080, 25, "big"), new SimulatedProfile("small", "small", "H264", 640, 360, 25, "small")] },
        ["192.0.2.124"] = SimulatedCamera.Cam1 with { RefusesFirstMediaService = true, HasSecondMediaService = false },
        ["192.0.2.117"] = SimulatedCamera.Cam1 with { Profiles = [Profile("main", "H264", "a?user=one&pwd=1"), Profile("sub", "H264", "b?user=one&pwd=1"), Profile("third", "H264", "c?user=two&pwd=2")] },
        ["192.0.2.118"] = SimulatedCamera.Cam1 with { Profiles = [Profile("main", string.Empty, "main")] },
        ["192.0.2.119"] = SimulatedCamera.Cam1 with { Profiles = [Profile("main", "H.264+", "main")] },
        ["192.0.2.120"] = SimulatedCamera.Cam1 with { Profiles = [Profile("a", "H264", "live;secret=sim-password/a"), Profile("b", "H264", "user=x_password=y_channel=1_secret=z")] },
        ["192.0.2.127"] = SimulatedCamera.Cam1 with { StreamScheme = "rtsps" },
    };

    private static SimulatedProfile Profile(string token, string encoding, string path) => new(token, token, encoding, 1280, 720, 25, path);

    private static async Task<(ControlHostFixture Host, HttpStatusCode Status, JsonElement Body, string Text)> StartAsync(string address)
    {
        (ControlHostFixture host, _) = await AdoptionApiTests.HostWithCamerasAsync();
        (_, JsonElement camera, _) = await AdoptionApiTests.SendAsync(host.Client, HttpMethod.Post, "discovery/probe", new { address });
        (HttpStatusCode status, JsonElement body, string text) = await AdoptionApiTests.SendAsync(host.Client, HttpMethod.Post, "adoptions", new { cameraId = camera.GetProperty("id").GetString(), username = "viewer", password = Password });
        return (host, status, body, text);
    }

    [Fact]
    public async Task A_dahua_shaped_h265_camera_with_a_realmonitor_address_is_offered_as_it_is()
    {
        (ControlHostFixture host, HttpStatusCode status, JsonElement body, _) = await StartAsync("192.0.2.110");
        await using ControlHostFixture owned = host;

        Assert.Equal(HttpStatusCode.Created, status);
        JsonElement profile = Assert.Single(body.GetProperty("profiles").EnumerateArray());
        Assert.Equal(("MediaProfile00000", "H265"), (profile.GetProperty("token").GetString(), profile.GetProperty("codec").GetString()));
        PendingAdoption adoption = host.Services.GetRequiredService<AdoptionService>().Find(body.GetProperty("id").GetString()!)!;
        Assert.Equal("rtsp://192.0.2.110:8554/cam/realmonitor?channel=1&subtype=0&unicast=true&proto=Onvif", adoption.Profiles[0].Address.OriginalString);
        Assert.Null(adoption.StreamLogin);
    }

    [Fact]
    public async Task A_dahua_address_with_the_onvif_login_in_its_query_has_it_taken_out()
    {
        (ControlHostFixture host, HttpStatusCode status, JsonElement body, string text) = await StartAsync("192.0.2.111");
        await using ControlHostFixture owned = host;

        Assert.Equal(HttpStatusCode.Created, status);
        PendingAdoption adoption = host.Services.GetRequiredService<AdoptionService>().Find(body.GetProperty("id").GetString()!)!;
        Assert.Equal("rtsp://192.0.2.111:8554/cam/realmonitor?channel=1&subtype=0&unicast=true&proto=Onvif&user=%7Busername%7D&password=%7Bpassword%7D", adoption.Profiles[0].Address.OriginalString);
        Assert.Null(adoption.StreamLogin);
        Assert.DoesNotContain(Password, text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_xiongmai_style_camera_with_the_onvif_login_in_the_path_has_it_taken_out()
    {
        (ControlHostFixture host, HttpStatusCode status, JsonElement body, string text) = await StartAsync("192.0.2.112");
        await using ControlHostFixture owned = host;

        Assert.Equal(HttpStatusCode.Created, status);
        PendingAdoption adoption = host.Services.GetRequiredService<AdoptionService>().Find(body.GetProperty("id").GetString()!)!;
        Assert.Equal(
            ["rtsp://192.0.2.112:8554/user=%7Busername%7D_password=%7Bpassword%7D_channel=1_stream=0.sdp?real_stream", "rtsp://192.0.2.112:8554/user=%7Busername%7D_password=%7Bpassword%7D_channel=1_stream=1.sdp?real_stream"],
            adoption.Profiles.Select(profile => profile.Address.OriginalString));
        Assert.Null(adoption.StreamLogin);
        Assert.DoesNotContain(Password, text, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, host.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_path_login_that_is_not_the_onvif_login_becomes_the_streams_own_with_an_at_a_percent_and_an_underscore_kept()
    {
        (ControlHostFixture host, HttpStatusCode status, JsonElement body, string text) = await StartAsync("192.0.2.113");
        await using ControlHostFixture owned = host;

        Assert.Equal(HttpStatusCode.Created, status);
        PendingAdoption adoption = host.Services.GetRequiredService<AdoptionService>().Find(body.GetProperty("id").GetString()!)!;
        Assert.Equal(("streamer", "a_b@c%41"), (adoption.StreamUserName, adoption.StreamPassword));
        Assert.Equal(("viewer", Password), (adoption.UserName, adoption.Password));
        Assert.DoesNotContain("a_b@c", text + host.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_camera_whose_only_profile_is_a_snapshot_says_the_codec_and_nothing_else_does()
    {
        (ControlHostFixture host, HttpStatusCode status, JsonElement body, _) = await StartAsync("192.0.2.114");
        await using ControlHostFixture owned = host;

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "urn:bullseye:problem:camera-no-stream", "The camera has no H.264 or H.265 stream"), (status, body.GetProperty("type").GetString(), body.GetProperty("title").GetString()));
        JsonElement profile = Assert.Single(body.GetProperty("profiles").EnumerateArray());
        Assert.Equal(("snap", "NotRecordableCodec", "profile snap reports the video codec JPEG, which is not H.264 or H.265"), (profile.GetProperty("token").GetString(), profile.GetProperty("reason").GetString(), profile.GetProperty("detail").GetString()));
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("profile snap reports the video codec JPEG", StringComparison.Ordinal));
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("NoUsableStream", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_camera_whose_stream_addresses_are_rtsps_says_so_plainly_and_repeats_no_address()
    {
        (ControlHostFixture host, HttpStatusCode status, JsonElement body, string text) = await StartAsync("192.0.2.127");
        await using ControlHostFixture owned = host;

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "urn:bullseye:problem:camera-no-stream", "RTSPS streams are not supported yet; use rtsp://."), (status, body.GetProperty("type").GetString(), body.GetProperty("detail").GetString()));
        Assert.All(body.GetProperty("profiles").EnumerateArray(), profile => Assert.Equal("RtspsNotSupported", profile.GetProperty("reason").GetString()));
        Assert.DoesNotContain("192.0.2.127", text + host.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_camera_with_no_recordable_codec_that_has_a_second_media_service_says_this_version_does_not_read_it()
    {
        (ControlHostFixture host, HttpStatusCode status, JsonElement body, _) = await StartAsync("192.0.2.121");
        await using ControlHostFixture owned = host;

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "urn:bullseye:problem:camera-no-stream"), (status, body.GetProperty("type").GetString()));
        Assert.Contains("Media2", body.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_camera_with_one_usable_profile_and_one_refused_is_offered_with_the_usable_one()
    {
        (ControlHostFixture host, HttpStatusCode status, JsonElement body, _) = await StartAsync("192.0.2.115");
        await using ControlHostFixture owned = host;

        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal(["main"], body.GetProperty("profiles").EnumerateArray().Select(profile => profile.GetProperty("token").GetString()));
        string left = Assert.Single(host.Logs.Lines, line => line.Message.Contains("was not offered", StringComparison.Ordinal)).Message;
        Assert.Contains("profile odd: the path of the stream address has a password parameter `secret`", left, StringComparison.Ordinal);
        Assert.Contains("rtsp://<camera>/live;secret=…/odd", left, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, left, StringComparison.Ordinal);
        Assert.DoesNotContain("192.0.2.115", left, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_camera_that_lists_no_profile_says_so()
    {
        (ControlHostFixture host, HttpStatusCode status, JsonElement body, _) = await StartAsync("192.0.2.116");
        await using ControlHostFixture owned = host;

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "urn:bullseye:problem:camera-no-stream", "The camera lists no streams"), (status, body.GetProperty("type").GetString(), body.GetProperty("title").GetString()));
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("the camera lists no media profiles", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_camera_whose_first_media_service_lists_nothing_but_which_has_a_second_says_this_version_does_not_read_it()
    {
        (ControlHostFixture host, HttpStatusCode status, JsonElement body, _) = await StartAsync("192.0.2.122");
        await using ControlHostFixture owned = host;

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "urn:bullseye:problem:camera-no-stream", "The camera lists no streams"), (status, body.GetProperty("type").GetString(), body.GetProperty("title").GetString()));
        Assert.Contains("Media2", body.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_camera_that_refuses_the_first_media_service_and_has_a_second_says_so_and_the_log_names_the_fault()
    {
        (ControlHostFixture host, HttpStatusCode status, JsonElement body, _) = await StartAsync("192.0.2.123");
        await using ControlHostFixture owned = host;

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "urn:bullseye:problem:camera-no-stream", "The camera would not list its streams"), (status, body.GetProperty("type").GetString(), body.GetProperty("title").GetString()));
        Assert.Contains("Media2", body.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("GetProfiles answered Fault ter:ActionNotSupported", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_camera_that_refuses_the_first_media_service_and_has_no_second_does_not_mention_one()
    {
        (ControlHostFixture host, HttpStatusCode status, JsonElement body, _) = await StartAsync("192.0.2.124");
        await using ControlHostFixture owned = host;

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "The camera would not list its streams"), (status, body.GetProperty("title").GetString()));
        Assert.DoesNotContain("Media2", body.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Profiles_with_different_stream_logins_keep_the_commonest_and_leave_the_other_out_by_name()
    {
        (ControlHostFixture host, HttpStatusCode status, JsonElement body, string text) = await StartAsync("192.0.2.117");
        await using ControlHostFixture owned = host;

        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal(["main", "sub"], body.GetProperty("profiles").EnumerateArray().Select(profile => profile.GetProperty("token").GetString()));
        PendingAdoption adoption = host.Services.GetRequiredService<AdoptionService>().Find(body.GetProperty("id").GetString()!)!;
        Assert.Equal(("one", "1"), (adoption.StreamUserName, adoption.StreamPassword));
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("profile third would be dialled with a login unlike that of 2 other profile(s)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Profiles_without_a_login_count_as_having_the_onvif_login_and_the_one_with_another_is_dropped()
    {
        (ControlHostFixture host, HttpStatusCode status, JsonElement body, string text) = await StartAsync("192.0.2.125");
        await using ControlHostFixture owned = host;

        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal(["b", "c"], body.GetProperty("profiles").EnumerateArray().Select(profile => profile.GetProperty("token").GetString()));
        PendingAdoption adoption = host.Services.GetRequiredService<AdoptionService>().Find(body.GetProperty("id").GetString()!)!;
        Assert.Null(adoption.StreamLogin);
        Assert.Equal(("viewer", Password), (adoption.StreamUserName, adoption.StreamPassword));
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("profile a would be dialled with a login unlike that of 2 other profile(s)", StringComparison.Ordinal));
        Assert.DoesNotContain("xuser", text + host.Logs.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("xpass", text + host.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_profile_that_does_not_say_its_codec_is_asked_for_its_stream_and_offered()
    {
        (ControlHostFixture host, HttpStatusCode status, JsonElement body, _) = await StartAsync("192.0.2.118");
        await using ControlHostFixture owned = host;

        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal(["main"], body.GetProperty("profiles").EnumerateArray().Select(profile => profile.GetProperty("token").GetString()));
    }

    [Fact]
    public async Task A_profile_with_no_codec_is_the_last_choice_for_main_and_sub()
    {
        (ControlHostFixture host, HttpStatusCode status, JsonElement body, _) = await StartAsync("192.0.2.126");
        await using ControlHostFixture owned = host;

        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal(["big", "small"], body.GetProperty("profiles").EnumerateArray().Select(profile => profile.GetProperty("token").GetString()));
        Assert.Equal(("small", "small"), (body.GetProperty("roles").GetProperty("mainProfileToken").GetString(), body.GetProperty("roles").GetProperty("subProfileToken").GetString()));
    }

    [Fact]
    public async Task A_codec_spelled_h264_plus_is_still_h264()
    {
        (ControlHostFixture host, HttpStatusCode status, _, _) = await StartAsync("192.0.2.119");
        await using ControlHostFixture owned = host;

        Assert.Equal(HttpStatusCode.Created, status);
    }

    [Fact]
    public async Task A_camera_whose_profiles_all_hold_a_login_the_box_cannot_take_out_is_its_own_problem_listing_each()
    {
        (ControlHostFixture host, HttpStatusCode status, JsonElement body, string text) = await StartAsync("192.0.2.120");
        await using ControlHostFixture owned = host;

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "urn:bullseye:problem:camera-login-in-address"), (status, body.GetProperty("type").GetString()));
        Assert.Equal(["a", "b"], body.GetProperty("profiles").EnumerateArray().Select(profile => profile.GetProperty("token").GetString()));
        Assert.DoesNotContain(Password, text + host.Logs.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("192.0.2.120", text + host.Logs.Text, StringComparison.Ordinal);
    }
}
