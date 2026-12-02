using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

public class DeviceApiTests
{
    private const string Password = "a-password-nobody-else-uses";

    private static readonly string[] Measured = ["codec", "width", "height", "frameRate", "gopSeconds", "bitrateKbps"];

    private static async Task<ControlHostFixture> HostWithGateAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord("gate", "Gate", "CameraSim", "H264 Dual", "192.0.2.10", new Uri("http://192.0.2.10/onvif/device_service"), "main", "sub", host.Time.GetUtcNow()),
            new CameraSecret("viewer", Password, new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")));
        return host;
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static async Task<JsonElement> DeviceAsync(ControlHostFixture host) =>
        (await JsonAsync(await host.Client.GetAsync("api/v1/devices"))).GetProperty("items")[0];

    [Fact]
    public async Task A_device_is_listed_with_what_the_media_core_measures_and_never_with_its_login()
    {
        await using ControlHostFixture host = await HostWithGateAsync();
        host.Media.Status.Streams.Add(new Wire.StreamStatus { CameraId = "gate", Role = Wire.StreamRole.Main, State = Wire.StreamStatusState.Receiving, Codec = "hvc1.1.6.L120.90", Width = 2560, Height = 1440, FramesPerSecond = 20, GopSeconds = 2, BitsPerSecond = 4_000_000 });
        host.Media.Status.Streams.Add(new Wire.StreamStatus { CameraId = "gate", Role = Wire.StreamRole.Sub, State = Wire.StreamStatusState.Reconnecting });
        await host.SyncAsync();

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/devices");
        string text = await response.Content.ReadAsStringAsync();
        JsonElement device = JsonDocument.Parse(text).RootElement.GetProperty("items")[0];

        Assert.Equal(("gate", "camera", "Gate", "online", "CameraSim H264 Dual", "192.0.2.10", "always"),
            (device.GetProperty("id").GetString(), device.GetProperty("kind").GetString(), device.GetProperty("name").GetString(), device.GetProperty("status").GetString(), device.GetProperty("model").GetString(), device.GetProperty("address").GetString(), device.GetProperty("recordingMode").GetString()));
        Assert.Equal(JsonValueKind.Null, device.GetProperty("linkQuality").ValueKind);
        Assert.Equal(JsonValueKind.Null, device.GetProperty("lastEventAt").ValueKind);
        JsonElement main = device.GetProperty("streams")[0];
        Assert.Equal(("main", "receiving", "hvc1.1.6.L120.90", 2560, 1440, 20d, 2d, 4000d),
            (main.GetProperty("role").GetString(), main.GetProperty("state").GetString(), main.GetProperty("codec").GetString(), main.GetProperty("width").GetInt32(), main.GetProperty("height").GetInt32(), main.GetProperty("frameRate").GetDouble(), main.GetProperty("gopSeconds").GetDouble(), main.GetProperty("bitrateKbps").GetDouble()));
        JsonElement sub = device.GetProperty("streams")[1];
        Assert.Equal(("sub", "reconnecting"), (sub.GetProperty("role").GetString(), sub.GetProperty("state").GetString()));
        Assert.All(Measured, name => Assert.Equal(JsonValueKind.Null, sub.GetProperty(name).ValueKind));
        Assert.DoesNotContain(Password, text, StringComparison.Ordinal);
        Assert.DoesNotContain("rtsp://", text, StringComparison.Ordinal);
        Assert.DoesNotContain("viewer", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, host.Logs.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(new[] { Wire.StreamStatusState.Receiving, Wire.StreamStatusState.Stopped }, "online")]
    [InlineData(new[] { Wire.StreamStatusState.Connecting, Wire.StreamStatusState.Reconnecting }, "connecting")]
    [InlineData(new[] { Wire.StreamStatusState.Unspecified }, "connecting")]
    [InlineData(new[] { Wire.StreamStatusState.Stopped, Wire.StreamStatusState.Stopped }, "connecting")]
    [InlineData(new Wire.StreamStatusState[0], "connecting")]
    public async Task A_device_is_online_while_a_stream_is_received_and_connecting_when_none_is_yet(Wire.StreamStatusState[] states, string expected)
    {
        await using ControlHostFixture host = await HostWithGateAsync();
        Wire.StreamRole[] roles = [Wire.StreamRole.Main, Wire.StreamRole.Sub];
        for (int i = 0; i < states.Length; i++)
        {
            host.Media.Status.Streams.Add(new Wire.StreamStatus { CameraId = "gate", Role = roles[i], State = states[i] });
        }

        await host.SyncAsync();

        Assert.Equal(expected, (await DeviceAsync(host)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_stream_without_a_role_is_skipped_and_one_in_a_state_this_release_does_not_know_is_never_receiving()
    {
        await using ControlHostFixture host = await HostWithGateAsync();
        host.Media.Status.Streams.Add(new Wire.StreamStatus { CameraId = "gate", Role = Wire.StreamRole.Unspecified, State = Wire.StreamStatusState.Receiving });
        host.Media.Status.Streams.Add(new Wire.StreamStatus { CameraId = "gate", Role = Wire.StreamRole.Sub, State = (Wire.StreamStatusState)42 });
        await host.SyncAsync();

        JsonElement device = await DeviceAsync(host);

        JsonElement only = Assert.Single(device.GetProperty("streams").EnumerateArray());
        Assert.Equal(("sub", "connecting"), (only.GetProperty("role").GetString(), only.GetProperty("state").GetString()));
        Assert.Equal("connecting", device.GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_camera_set_never_to_record_says_so()
    {
        await using ControlHostFixture host = await HostWithGateAsync();
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Mode = RecordingMode.Never });

        Assert.Equal("never", (await DeviceAsync(host)).GetProperty("recordingMode").GetString());
    }

    [Fact]
    public async Task A_camera_says_which_streams_it_records()
    {
        await using ControlHostFixture host = await HostWithGateAsync();
        Assert.Equal("both", (await DeviceAsync(host)).GetProperty("recordedStreams").GetString());

        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Streams = RecordedStreams.Sub });

        Assert.Equal("sub", (await DeviceAsync(host)).GetProperty("recordedStreams").GetString());
    }

    [Fact]
    public async Task A_camera_whose_login_does_not_open_shows_what_the_media_core_runs_for_it()
    {
        await using ControlHostFixture host = await HostWithGateAsync();
        host.Media.Status.Streams.Add(new Wire.StreamStatus { CameraId = "gate", Role = Wire.StreamRole.Main, State = Wire.StreamStatusState.Receiving });
        MediaLinkTests.SpoilLogin(host, "gate");
        await host.SyncAsync();

        JsonElement device = await DeviceAsync(host);

        Assert.Equal(("gate", "online"), (device.GetProperty("id").GetString(), device.GetProperty("status").GetString()));
        Assert.Contains(host.Link.Snapshot.NeedsLogin, id => id == "gate");
    }

    [Fact]
    public async Task While_the_media_core_is_down_the_devices_are_still_listed_as_unknown_and_health_says_why()
    {
        await using ControlHostFixture host = await HostWithGateAsync();
        host.Media.Down = true;
        await host.SyncAsync();

        JsonElement devices = await JsonAsync(await host.Client.GetAsync("api/v1/devices"));
        JsonElement health = await JsonAsync(await host.Client.GetAsync("api/v1/health"));

        Assert.Equal("unknown", devices.GetProperty("items")[0].GetProperty("status").GetString());
        Assert.Equal("error", health.GetProperty("status").GetString());
        Assert.Equal("media-core-unreachable", health.GetProperty("alerts")[0].GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, health.GetProperty("storage").ValueKind);
    }

    [Fact]
    public async Task Deleting_a_device_forgets_it_and_tells_the_media_core_and_a_second_delete_is_404()
    {
        await using ControlHostFixture host = await HostWithGateAsync();
        await host.SyncAsync();

        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync("api/v1/devices/gate")).StatusCode);

        // The push happens on the link's own task, a moment after the answer.
        Wire.DesiredConfiguration pushed = await host.Media.AppliedAsync(desired => desired.Cameras.Count == 0);
        Assert.Equal(2, pushed.Version);
        Assert.Null(host.Services.GetRequiredService<CameraStore>().Find("gate"));
        Assert.Contains(host.Services.GetRequiredService<CameraStore>().RetiredIds(), id => id.Id == "gate");
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.DeleteAsync("api/v1/devices/gate")).StatusCode);
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("Camera gate was deleted by admin", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_device_is_renamed_and_keeps_its_id()
    {
        await using ControlHostFixture host = await HostWithGateAsync();

        using HttpResponseMessage response = await host.Client.PatchAsJsonAsync("api/v1/devices/gate", new { name = "Front gate" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonElement device = await JsonAsync(response);
        Assert.Equal(("gate", "Front gate"), (device.GetProperty("id").GetString(), device.GetProperty("name").GetString()));
        Assert.Equal("Front gate", host.Services.GetRequiredService<CameraStore>().Find("gate")!.Name);
    }

    [Fact]
    public async Task Every_change_is_followed_by_a_push_even_one_that_takes_no_version()
    {
        await using ControlHostFixture host = await HostWithGateAsync();
        await host.SyncAsync();
        host.Media.ExpectApply();

        // A rename takes no version: the media core does not know names. The push follows all the same.
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PatchAsJsonAsync("api/v1/devices/gate", new { name = "Front gate" })).StatusCode);
        await host.Media.ApplyBegun.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await host.SyncAsync();

        Assert.Equal([1L, 1L], host.Media.Applied.Select(desired => desired.Version));
    }

    [Theory]
    [InlineData("{}", "name")]
    [InlineData("{\"name\":\"   \"}", "name")]
    public async Task A_rename_without_a_usable_name_is_refused_with_the_field(string body, string path)
    {
        await using ControlHostFixture host = await HostWithGateAsync();

        using HttpResponseMessage response = await host.Client.PatchAsync("api/v1/devices/gate", new StringContent(body, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(path, (await JsonAsync(response)).GetProperty("errors")[0].GetProperty("path").GetString());
    }

    [Fact]
    public async Task A_rename_of_a_device_that_is_not_there_is_404_and_a_body_that_is_not_json_is_415()
    {
        await using ControlHostFixture host = await HostWithGateAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.PatchAsJsonAsync("api/v1/devices/nowhere", new { name = "X" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await host.Client.PatchAsync("api/v1/devices/gate", new StringContent("name=X", Encoding.UTF8, "application/x-www-form-urlencoded"))).StatusCode);
    }

    [Fact]
    public async Task A_camera_that_needs_its_login_is_given_it_again_and_pushed_with_it()
    {
        await using ControlHostFixture host = await HostWithGateAsync();
        MediaLinkTests.SpoilLogin(host, "gate");
        await host.SyncAsync();
        Assert.Contains("gate", host.Link.Snapshot.NeedsLogin);
        const string newPassword = "another-made-up-password-41";

        using HttpResponseMessage response = await host.Client.PutAsJsonAsync("api/v1/devices/gate/login", new { username = "viewer", password = newPassword, mainAddress = "rtsp://192.0.2.10/main", subAddress = (string?)null });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Wire.DesiredConfiguration pushed = await host.Media.AppliedAsync(desired => desired.Cameras.Any(camera => camera.Id == "gate"));
        Assert.Equal(newPassword, pushed.Cameras[0].Password);
        Assert.Single(pushed.Cameras[0].Streams);

        // The fake has the push before the link has its answer: a pass of the test's own waits for the link's to end.
        await host.SyncAsync();
        Assert.DoesNotContain("gate", host.Link.Snapshot.NeedsLogin);
        Assert.DoesNotContain(newPassword, host.Logs.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("rtsp://192.0.2.10/main", "streamer", "a-stream-password")]
    [InlineData("rtsp://linked:linked-password@192.0.2.10/main", "linked", "linked-password")]
    public async Task A_new_login_keeps_the_streams_own_login_unless_the_links_give_one(string link, string streamUser, string streamPassword)
    {
        await using ControlHostFixture host = await HostWithGateAsync();
        CameraStore store = host.Services.GetRequiredService<CameraStore>();
        store.ReplaceSecret("gate", new CameraSecret("viewer", Password, new Uri("rtsp://192.0.2.10/main"), null) { StreamLogin = new StreamCredential("streamer", "a-stream-password") });

        using HttpResponseMessage response = await host.Client.PutAsJsonAsync("api/v1/devices/gate/login", new { username = link.Contains('@', StringComparison.Ordinal) ? "" : "viewer", password = link.Contains('@', StringComparison.Ordinal) ? "" : "a-new-onvif-password", mainAddress = link, subAddress = (string?)null });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        CameraSecret secret = store.ListWithSecrets().Single().Secret!;
        Assert.Equal((streamUser, streamPassword), (secret.StreamUserName, secret.StreamPassword));
        Wire.DesiredConfiguration pushed = await host.Media.AppliedAsync(desired => desired.Cameras.Any(camera => camera.Id == "gate" && camera.UserName == streamUser));
        Assert.Equal(streamPassword, pushed.Cameras[0].Password);
    }

    [Theory]
    [InlineData("rtsp://198.51.100.7/main", null)]
    [InlineData("rtsp://192.0.2.10:8554/main", null)]
    [InlineData("rtsp://192.0.2.10/main", "rtsp://198.51.100.7/sub")]
    public async Task A_new_login_for_another_host_or_port_drops_the_streams_own_login(string main, string? sub)
    {
        await using ControlHostFixture host = await HostWithGateAsync();
        CameraStore store = host.Services.GetRequiredService<CameraStore>();
        store.ReplaceSecret("gate", new CameraSecret("viewer", Password, new Uri("rtsp://192.0.2.10/main"), null) { StreamLogin = new StreamCredential("streamer", "a-stream-password") });

        using HttpResponseMessage response = await host.Client.PutAsJsonAsync("api/v1/devices/gate/login", new { username = "viewer", password = "a-new-onvif-password", mainAddress = main, subAddress = sub });

        // The stream login stays with the camera it was given for: an editor who points the streams elsewhere must know it.
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        CameraSecret secret = store.ListWithSecrets().Single().Secret!;
        Assert.Null(secret.StreamLogin);
        Wire.DesiredConfiguration pushed = await host.Media.AppliedAsync(desired => desired.Cameras.Any(camera => camera.Id == "gate" && camera.UserName == "viewer"));
        Assert.Equal("a-new-onvif-password", pushed.Cameras[0].Password);
        Assert.DoesNotContain(pushed.Cameras, camera => camera.Password == "a-stream-password");
    }

    [Theory]
    [InlineData("rtsp://viewer:p@ss:w0rd-41@192.0.2.10/main", "rtsp://192.0.2.10/main")]
    [InlineData("rtsp://192.0.2.10/main?user=viewer&pwd=p%40ss%3Aw0rd-41", "rtsp://192.0.2.10/main?user=%7Busername%7D&pwd=%7Bpassword%7D")]
    public async Task A_new_login_given_in_the_link_is_taken_out_of_it_like_in_the_wizard(string link, string stored)
    {
        await using ControlHostFixture host = await HostWithGateAsync();

        using HttpResponseMessage response = await host.Client.PutAsJsonAsync("api/v1/devices/gate/login", new { username = "", password = "", mainAddress = link, subAddress = (string?)null });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Wire.DesiredConfiguration pushed = await host.Media.AppliedAsync(desired => desired.Cameras.Any(camera => camera.Id == "gate" && camera.Password == "p@ss:w0rd-41"));
        Assert.Equal(("viewer", stored), (pushed.Cameras[0].UserName, pushed.Cameras[0].Streams[0].Address));
        await host.SyncAsync();
        Assert.DoesNotContain("w0rd-41", host.Logs.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{\"username\":\"viewer\",\"password\":\"x\"}", "mainAddress")]
    [InlineData("{\"password\":\"a-secret-in-it\",\"mainAddress\":\"rtsp://192.0.2.10/main\"}", "username")]
    [InlineData("{\"mainAddress\":\"http://192.0.2.10/main\"}", "mainAddress")]
    [InlineData("{\"mainAddress\":\"rtsp://192.0.2.10/live;password=a-secret-in-it/main\"}", "mainAddress")]
    [InlineData("{\"mainAddress\":\"rtsp://viewer:a-secret#in-it@192.0.2.10/main\"}", "mainAddress")]
    [InlineData("{\"mainAddress\":\"rtsp://viewer:a-secret-in-it@192.0.2.10/main\",\"username\":\"other\",\"password\":\"x\"}", "mainAddress")]
    [InlineData("{\"mainAddress\":\"rtsp://192.0.2.10/main?user=%7Busername%7D&pwd=%7Bpassword%7D\"}", "mainAddress")]
    [InlineData("{\"mainAddress\":\"rtsp://192.0.2.10/main\",\"subAddress\":\"not an address a-secret-in-it\"}", "subAddress")]
    public async Task A_login_that_cannot_be_used_is_refused_without_repeating_it(string body, string path)
    {
        await using ControlHostFixture host = await HostWithGateAsync();

        using HttpResponseMessage response = await host.Client.PutAsync("api/v1/devices/gate/login", new StringContent(body, Encoding.UTF8, "application/json"));
        string text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(path, JsonDocument.Parse(text).RootElement.GetProperty("errors")[0].GetProperty("path").GetString());
        Assert.DoesNotContain("a-secret-in-it", text, StringComparison.Ordinal);
        Assert.DoesNotContain("192.0.2.10", text, StringComparison.Ordinal);
        Assert.DoesNotContain("a-secret-in-it", host.Logs.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("rtsps://192.0.2.20/stream1", null, "mainAddress")]
    [InlineData("rtsp://192.0.2.20/stream1", "rtsps://192.0.2.20/stream2", "subAddress")]
    public async Task A_new_login_with_an_rtsps_address_is_refused_with_a_plain_reason(string main, string? sub, string path)
    {
        await using ControlHostFixture host = await HostWithGateAsync();

        using HttpResponseMessage response = await host.Client.PutAsJsonAsync("api/v1/devices/gate/login", new { username = "viewer", password = "a-new-onvif-password", mainAddress = main, subAddress = sub });
        string text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        JsonElement error = JsonDocument.Parse(text).RootElement.GetProperty("errors")[0];
        Assert.Equal((path, "RTSPS streams are not supported yet; use rtsp://."), (error.GetProperty("path").GetString(), error.GetProperty("message").GetString()));
        Assert.DoesNotContain("192.0.2.20", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_new_login_for_a_device_that_is_not_there_is_404()
    {
        await using ControlHostFixture host = await HostWithGateAsync();

        using HttpResponseMessage response = await host.Client.PutAsJsonAsync("api/v1/devices/nowhere/login", new { mainAddress = "rtsp://192.0.2.10/main" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Without_a_session_no_device_route_answers()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        using HttpClient stranger = host.NewBrowser();

        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync("api/v1/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync("api/v1/health")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.DeleteAsync("api/v1/devices/gate")).StatusCode);
    }
}
