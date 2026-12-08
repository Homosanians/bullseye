using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>A camera's stream encoder through the API, against the simulated camera behind the connector.</summary>
public class StreamTuneApiTests
{
    private const string CameraPassword = "sim-password";
    private const string Path = "api/v1/devices/gate/streams/main/encoder";

    private static async Task<ControlHostFixture> HostAsync(SimulatedCamera camera, bool withDeviceService = true, Func<HttpMessageHandler, HttpMessageHandler>? wrap = null)
    {
        var responder = new OnvifResponder(camera, TimeProvider.System);
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<OnvifConnector>();
            services.AddSingleton<OnvifConnector>(_ => _ => wrap is null ? new SimulatedCameraHandler(responder) : wrap(new SimulatedCameraHandler(responder)));
        });
        await host.SignInAsync();
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord("gate", "Gate", camera.Manufacturer, camera.Model, "192.0.2.10", withDeviceService ? new Uri("http://192.0.2.10:8581/onvif/device_service") : null, withDeviceService ? "main" : null, withDeviceService ? "sub" : null, host.Time.GetUtcNow()),
            new CameraSecret("viewer", CameraPassword, new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")));
        return host;
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    [Fact]
    public async Task A_stream_shows_what_its_encoder_holds_what_it_can_be_set_to_and_what_onvif_does_not_carry()
    {
        await using ControlHostFixture host = await HostAsync(SimulatedCamera.Cam2);

        using HttpResponseMessage response = await host.Client.GetAsync(Path);
        string text = await response.Content.ReadAsStringAsync();
        JsonElement body = JsonDocument.Parse(text).RootElement;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(body.GetProperty("adjustable").GetBoolean());
        JsonElement current = body.GetProperty("current");
        Assert.Equal(("H265", 1280, 720, 25d, 30, 2048, "vbr"), (current.GetProperty("encoding").GetString(), current.GetProperty("width").GetInt32(), current.GetProperty("height").GetInt32(), current.GetProperty("frameRate").GetDouble(), current.GetProperty("govLength").GetInt32(), current.GetProperty("bitrateKbps").GetInt32(), current.GetProperty("rateControl").GetString()));
        JsonElement[] codecs = [.. body.GetProperty("options").EnumerateArray()];
        Assert.Equal(["H265", "H264"], codecs.Select(codec => codec.GetProperty("encoding").GetString()));
        Assert.Equal(25, codecs[0].GetProperty("frameRates").GetArrayLength());
        Assert.Equal(["vbr", "cbr"], codecs[0].GetProperty("rateControls").EnumerateArray().Select(item => item.GetString()));
        Assert.Contains(body.GetProperty("notes").EnumerateArray(), note => note.GetString() == "B-frames are not offered by ONVIF.");
        Assert.DoesNotContain(CameraPassword, text, StringComparison.Ordinal);
        Assert.DoesNotContain("192.0.2", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_change_of_frame_rate_and_bitrate_is_applied_read_back_and_logged_without_a_login()
    {
        await using ControlHostFixture host = await HostAsync(SimulatedCamera.Cam1);

        using HttpResponseMessage response = await host.Client.PutAsJsonAsync(Path, new { frameRate = 15, bitrateKbps = 3000 });
        JsonElement body = await JsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((15d, 3000), (body.GetProperty("applied").GetProperty("frameRate").GetDouble(), body.GetProperty("applied").GetProperty("bitrateKbps").GetInt32()));
        Assert.Equal((15d, 3000, 1280), (body.GetProperty("readBack").GetProperty("frameRate").GetDouble(), body.GetProperty("readBack").GetProperty("bitrateKbps").GetInt32(), body.GetProperty("readBack").GetProperty("width").GetInt32()));
        Assert.Equal(0, body.GetProperty("differences").GetArrayLength());
        Assert.True(body.GetProperty("restartExpected").GetBoolean());
        string logs = host.Logs.Text;
        Assert.Contains("Stream main of device gate was tuned by admin: frameRate=15, bitrateKbps=3000", logs, StringComparison.Ordinal);
        Assert.DoesNotContain(CameraPassword, logs, StringComparison.Ordinal);
        Assert.DoesNotContain("viewer", logs, StringComparison.Ordinal);
        Assert.DoesNotContain("device_service", logs, StringComparison.Ordinal);
        using HttpResponseMessage again = await host.Client.GetAsync(Path);
        Assert.Equal(15d, (await JsonAsync(again)).GetProperty("current").GetProperty("frameRate").GetDouble());
    }

    [Fact]
    public async Task A_codec_set_by_hand_is_read_back_as_the_streams_hand_choice()
    {
        await using ControlHostFixture host = await HostAsync(SimulatedCamera.Cam1);
        using (HttpResponseMessage before = await host.Client.GetAsync(Path))
        {
            Assert.Equal(JsonValueKind.Null, (await JsonAsync(before)).GetProperty("videoByHand").ValueKind);
        }

        using (HttpResponseMessage set = await host.Client.PutAsJsonAsync(Path, new { encoding = "H264" }))
        {
            Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        }

        using HttpResponseMessage after = await host.Client.GetAsync(Path);
        Assert.Equal("H264", (await JsonAsync(after)).GetProperty("videoByHand").GetString());
        using HttpResponseMessage sub = await host.Client.GetAsync("api/v1/devices/gate/streams/sub/encoder");
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(sub)).GetProperty("videoByHand").ValueKind);
    }

    [Fact]
    public async Task A_codec_the_camera_refuses_is_not_kept_as_a_hand_choice()
    {
        await using ControlHostFixture host = await HostAsync(SimulatedCamera.Picky);

        using HttpResponseMessage response = await host.Client.PutAsJsonAsync(Path, new { width = 2560, height = 1440, frameRate = 20, encoding = "H264" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Null(host.Services.GetRequiredService<CameraStore>().VideoCodecByHand("gate", "main"));
    }

    [Fact]
    public async Task Following_the_wanted_codecs_on_a_stream_of_no_camera_is_a_404()
    {
        await using ControlHostFixture host = await HostAsync(SimulatedCamera.Cam1);

        using HttpResponseMessage missing = await host.Client.DeleteAsync("api/v1/devices/nobody/streams/main/encoder/by-hand");
        using HttpResponseMessage noRole = await host.Client.DeleteAsync("api/v1/devices/gate/streams/third/encoder/by-hand");

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (missing.StatusCode, noRole.StatusCode));
    }

    [Fact]
    public async Task A_change_of_the_encoder_is_audited_without_the_values()
    {
        await using ControlHostFixture host = await HostAsync(SimulatedCamera.Cam1);
        await AuditHooksTests.StartAuditAsync(host);

        using HttpResponseMessage response = await host.Client.PutAsJsonAsync(Path, new { frameRate = 15, bitrateKbps = 3000 });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IReadOnlyList<Bullseye.Control.Host.Store.StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);

        Bullseye.Control.Host.Store.StoredAudit row = Assert.Single(rows, row => row.Action == "device_changed");
        Assert.Equal(("admin changed the main stream settings of Gate.", "gate"), (row.Description, row.CameraId));
    }

    [Fact]
    public async Task A_change_of_bitrate_alone_does_not_expect_a_restart()
    {
        await using ControlHostFixture host = await HostAsync(SimulatedCamera.Cam2);

        using HttpResponseMessage response = await host.Client.PutAsJsonAsync(Path, new { bitrateKbps = 1000, rateControl = "cbr" });
        JsonElement body = await JsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(body.GetProperty("restartExpected").GetBoolean());
        Assert.Equal("cbr", body.GetProperty("readBack").GetProperty("rateControl").GetString());
    }

    [Fact]
    public async Task A_camera_that_clamps_is_answered_200_with_the_difference_listed()
    {
        await using ControlHostFixture host = await HostAsync(SimulatedCamera.Clamp);

        using HttpResponseMessage response = await host.Client.PutAsJsonAsync(Path, new { frameRate = 25 });
        JsonElement body = await JsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonElement difference = Assert.Single(body.GetProperty("differences").EnumerateArray());
        Assert.Equal(("frameRate", "25", "15"), (difference.GetProperty("field").GetString(), difference.GetProperty("wanted").GetString(), difference.GetProperty("actual").GetString()));
        Assert.Equal(15d, body.GetProperty("readBack").GetProperty("frameRate").GetDouble());
    }

    [Fact]
    public async Task A_resolution_the_camera_refuses_is_a_422_in_this_boxs_words_and_the_cameras_words_do_not_appear()
    {
        await using ControlHostFixture host = await HostAsync(SimulatedCamera.Picky);

        using HttpResponseMessage response = await host.Client.PutAsJsonAsync(Path, new { width = 2560, height = 1440, frameRate = 20, encoding = "H264" });
        string text = await response.Content.ReadAsStringAsync();
        JsonElement body = JsonDocument.Parse(text).RootElement;

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("urn:bullseye:problem:camera-settings-refused", body.GetProperty("type").GetString());
        Assert.Equal("The camera refused 2560×1440 at 20 fps for H.264.", body.GetProperty("detail").GetString());
        Assert.DoesNotContain("not supported", text, StringComparison.Ordinal);
        Assert.DoesNotContain("not supported", host.Logs.Text, StringComparison.Ordinal);
        using HttpResponseMessage current = await host.Client.GetAsync(Path);
        Assert.Equal(1280, (await JsonAsync(current)).GetProperty("current").GetProperty("width").GetInt32());
    }

    [Fact]
    public async Task A_value_the_camera_does_not_offer_is_refused_before_the_camera_is_asked()
    {
        await using ControlHostFixture host = await HostAsync(SimulatedCamera.Cam1);

        using HttpResponseMessage response = await host.Client.PutAsJsonAsync(Path, new { frameRate = 60, bitrateKbps = 10, width = 1000, height = 1000 });
        JsonElement body = await JsonAsync(response);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("urn:bullseye:problem:validation", body.GetProperty("type").GetString());
        Assert.Equal(["bitrateKbps", "frameRate", "width"], body.GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("path").GetString()).Order(StringComparer.Ordinal));
        Assert.DoesNotContain("tuned", host.Logs.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"rateControl":"fixed"}""")]
    [InlineData("""{"encoding":"MPEG4"}""")]
    public async Task A_change_that_names_nothing_or_a_word_this_box_does_not_know_is_refused(string json)
    {
        await using ControlHostFixture host = await HostAsync(SimulatedCamera.Cam1);

        using HttpResponseMessage response = await host.Client.PutAsync(Path, new StringContent(json, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task A_camera_is_set_once_every_two_seconds_at_most()
    {
        await using ControlHostFixture host = await HostAsync(SimulatedCamera.Cam1);

        using HttpResponseMessage first = await host.Client.PutAsJsonAsync(Path, new { frameRate = 20 });
        using HttpResponseMessage second = await host.Client.PutAsJsonAsync(Path, new { frameRate = 10 });
        host.Time.Advance(TimeSpan.FromSeconds(2));
        using HttpResponseMessage third = await host.Client.PutAsJsonAsync(Path, new { frameRate = 10 });

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        Assert.Equal("urn:bullseye:problem:too-many-changes", (await JsonAsync(second)).GetProperty("type").GetString());
        Assert.True(second.Headers.RetryAfter?.Delta >= TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.OK, third.StatusCode);
    }

    [Fact]
    public async Task A_stream_or_camera_that_does_not_exist_is_a_404()
    {
        await using ControlHostFixture host = await HostAsync(SimulatedCamera.Cam1);

        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("api/v1/devices/gate/streams/third/encoder")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("api/v1/devices/nowhere/streams/main/encoder")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.PutAsJsonAsync("api/v1/devices/nowhere/streams/main/encoder", new { frameRate = 10 })).StatusCode);
    }

    [Fact]
    public async Task A_camera_added_by_its_stream_addresses_is_not_adjustable_and_says_why()
    {
        await using ControlHostFixture host = await HostAsync(SimulatedCamera.Cam1, withDeviceService: false);

        JsonElement read = await JsonAsync(await host.Client.GetAsync(Path));
        using HttpResponseMessage put = await host.Client.PutAsJsonAsync(Path, new { frameRate = 10 });

        Assert.False(read.GetProperty("adjustable").GetBoolean());
        Assert.Contains("stream addresses", read.GetProperty("notes")[0].GetString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, put.StatusCode);
    }

    [Fact]
    public async Task A_camera_that_cannot_be_reached_is_a_422_that_names_no_address()
    {
        var responder = new OnvifResponder(SimulatedCamera.Cam1, TimeProvider.System);
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<OnvifConnector>();
            services.AddSingleton<OnvifConnector>(_ => _ => new SimulatedCameraHandler(responder) { Unreachable = true });
        });
        await host.SignInAsync();
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord("gate", "Gate", "CameraSim", "H264 Dual", "192.0.2.10", new Uri("http://192.0.2.10:8581/onvif/device_service"), "main", "sub", host.Time.GetUtcNow()),
            new CameraSecret("viewer", CameraPassword, new Uri("rtsp://192.0.2.10/main"), null));

        using HttpResponseMessage response = await host.Client.GetAsync(Path);
        string text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("camera-unreachable", text, StringComparison.Ordinal);
        Assert.DoesNotContain("192.0.2.10", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_camera_being_adopted_is_tuned_with_the_login_the_adoption_holds()
    {
        var responder = new OnvifResponder(SimulatedCamera.Cam1, TimeProvider.System);
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<OnvifConnector>();
            services.AddSingleton<OnvifConnector>(_ => _ => new SimulatedCameraHandler(responder));
        });
        await host.SignInAsync();
        PendingAdoption adoption = host.Services.GetRequiredService<AdoptionService>().Begin(
            new FoundCamera("found", new Uri("http://192.0.2.10:8581/onvif/device_service"), "Sim cam1", "H264 Dual"),
            "Gate",
            "CameraSim",
            "H264 Dual",
            "192.0.2.10",
            "viewer",
            CameraPassword,
            [
                new AdoptionProfile("main", "Main stream", "H264", 1280, 720, 25, new Uri("rtsp://192.0.2.10/main")),
                new AdoptionProfile("sub", "Sub stream", "H264", 640, 360, 25, new Uri("rtsp://192.0.2.10/sub")),
            ]);

        JsonElement read = await JsonAsync(await host.Client.GetAsync($"api/v1/adoptions/{adoption.Id}/streams/sub/encoder"));
        using HttpResponseMessage put = await host.Client.PutAsJsonAsync($"api/v1/adoptions/{adoption.Id}/streams/sub/encoder", new { frameRate = 10 });
        JsonElement applied = await JsonAsync(put);

        Assert.Equal(640, read.GetProperty("current").GetProperty("width").GetInt32());
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal(10d, applied.GetProperty("readBack").GetProperty("frameRate").GetDouble());
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("api/v1/adoptions/nowhere/streams/sub/encoder")).StatusCode);
        Assert.DoesNotContain(CameraPassword, host.Logs.Text, StringComparison.Ordinal);
    }

    private static void BecomeRole(ControlHostFixture host, string role)
    {
        using Microsoft.Data.Sqlite.SqliteConnection connection = host.Services.GetRequiredService<ControlDatabase>().Connect();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE users SET role = $role, edit_scope = '{\"kind\":\"allExcept\",\"cameras\":[]}';";
        command.Parameters.AddWithValue("$role", role);
        command.ExecuteNonQuery();
    }

    [Theory]
    [InlineData("Editor")]
    [InlineData("Viewer")]
    public async Task Only_an_admin_may_read_or_set_a_stream_of_a_camera_or_of_an_adoption(string role)
    {
        await using ControlHostFixture host = await HostAsync(SimulatedCamera.Cam1);
        BecomeRole(host, role);

        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.GetAsync(Path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.PutAsJsonAsync(Path, new { frameRate = 10 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.GetAsync("api/v1/adoptions/any/streams/main/encoder")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.PutAsJsonAsync("api/v1/adoptions/any/streams/main/encoder", new { frameRate = 10 })).StatusCode);
    }

    [Fact]
    public async Task A_change_that_restarts_the_stream_raises_its_counter_and_a_change_of_bitrate_does_not()
    {
        await using ControlHostFixture host = await HostAsync(SimulatedCamera.Cam1);
        CameraStore cameras = host.Services.GetRequiredService<CameraStore>();

        using HttpResponseMessage bitrate = await host.Client.PutAsJsonAsync(Path, new { bitrateKbps = 3000 });
        Assert.Equal((0UL, 0UL), cameras.RestartGenerations()["gate"]);
        host.Time.Advance(TimeSpan.FromSeconds(3));
        using HttpResponseMessage rate = await host.Client.PutAsJsonAsync(Path, new { frameRate = 12 });
        host.Time.Advance(TimeSpan.FromSeconds(3));
        using HttpResponseMessage sub = await host.Client.PutAsJsonAsync("api/v1/devices/gate/streams/sub/encoder", new { govLength = 20 });

        Assert.Equal(HttpStatusCode.OK, rate.StatusCode);
        Assert.Equal(HttpStatusCode.OK, sub.StatusCode);
        Assert.Equal((1UL, 1UL), cameras.RestartGenerations()["gate"]);

        // The next configuration pushed to the media core carries the counters.
        Bullseye.Contracts.Media.DesiredConfiguration desired = Bullseye.Control.Host.Media.DesiredConfigurationBuilder.Build(1, cameras.ListWithSecrets(), host.Services.GetRequiredService<SettingsStore>().Snapshot(), cameras.RestartGenerations());
        Assert.All(desired.Cameras[0].Streams, stream => Assert.Equal(1UL, stream.RestartGeneration));
    }

    [Fact]
    public async Task A_stream_that_was_never_restarted_sends_no_generation_at_all()
    {
        await using ControlHostFixture host = await HostAsync(SimulatedCamera.Cam1);
        CameraStore cameras = host.Services.GetRequiredService<CameraStore>();

        Bullseye.Contracts.Media.DesiredConfiguration desired = Bullseye.Control.Host.Media.DesiredConfigurationBuilder.Build(1, cameras.ListWithSecrets(), host.Services.GetRequiredService<SettingsStore>().Snapshot(), cameras.RestartGenerations());

        Assert.All(desired.Cameras[0].Streams, stream => Assert.False(stream.HasRestartGeneration));
    }

    [Fact]
    public async Task A_second_change_while_one_is_in_flight_is_a_409_and_the_first_goes_through()
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using ControlHostFixture host = await HostAsync(SimulatedCamera.Cam1, wrap: inner => new HookedHandler(inner, async (body, _) =>
        {
            if (body.Contains("SetVideoEncoderConfiguration", StringComparison.Ordinal))
            {
                reached.TrySetResult();
                await release.Task;
            }

            return null;
        }));

        Task<HttpResponseMessage> first = host.Client.PutAsJsonAsync(Path, new { bitrateKbps = 1000 });
        await reached.Task;
        using HttpResponseMessage second = await host.Client.PutAsJsonAsync(Path, new { bitrateKbps = 2000 });
        release.SetResult();
        using HttpResponseMessage done = await first;

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("urn:bullseye:problem:stream-busy", (await JsonAsync(second)).GetProperty("type").GetString());
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        Assert.Equal(1000, (await JsonAsync(done)).GetProperty("readBack").GetProperty("bitrateKbps").GetInt32());
    }

    [Fact]
    public async Task A_change_that_went_through_and_could_not_be_read_back_is_a_200_with_no_read_back_and_a_note()
    {
        bool set = false;
        await using ControlHostFixture host = await HostAsync(SimulatedCamera.Cam1, wrap: inner => new HookedHandler(inner, (body, _) =>
        {
            if (set)
            {
                return Task.FromResult<HttpResponseMessage?>(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            }

            set = body.Contains("SetVideoEncoderConfiguration", StringComparison.Ordinal);
            return Task.FromResult<HttpResponseMessage?>(null);
        }));

        using HttpResponseMessage response = await host.Client.PutAsJsonAsync(Path, new { frameRate = 12 });
        JsonElement body = await JsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("readBack").ValueKind);
        Assert.Contains("could not be read back", body.GetProperty("note").GetString(), StringComparison.Ordinal);
        Assert.True(body.GetProperty("restartExpected").GetBoolean());
    }

    [Fact]
    public async Task A_camera_that_answers_the_set_with_an_http_error_is_said_to_have_refused_it()
    {
        await using ControlHostFixture host = await HostAsync(SimulatedCamera.Cam1, wrap: inner => new HookedHandler(inner, (body, _) =>
            Task.FromResult<HttpResponseMessage?>(body.Contains("SetVideoEncoderConfiguration", StringComparison.Ordinal) ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : null)));

        using HttpResponseMessage response = await host.Client.PutAsJsonAsync(Path, new { frameRate = 12 });
        JsonElement body = await JsonAsync(response);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("urn:bullseye:problem:camera-settings-refused", body.GetProperty("type").GetString());
        Assert.Equal("The camera refused 12 fps.", body.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task A_codec_change_that_leaves_a_kept_member_the_new_codec_does_not_offer_is_refused_with_the_member_named()
    {
        await using ControlHostFixture host = await HostAsync(SimulatedCamera.Cam1);

        using HttpResponseMessage response = await host.Client.PutAsJsonAsync(Path, new { encoding = "H265", width = 123, height = 45 });
        JsonElement body = await JsonAsync(response);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains(body.GetProperty("errors").EnumerateArray(), error => error.GetProperty("path").GetString() == "width");
    }
}
