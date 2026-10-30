using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Audio;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>A camera's audio and each stream's audio encoder through the API, against the simulated camera behind the connector.</summary>
public class AudioEncoderApiTests
{
    private const string CameraPassword = "sim-password";
    private const string Encoder = "api/v1/devices/gate/streams/main/audio-encoder";
    private const string Audio = "api/v1/devices/gate/audio";

    /// <summary>A control host with the camera <c>gate</c> adopted, and the simulated camera behind it.</summary>
    internal sealed class Rig(ControlHostFixture host, OnvifResponder responder) : IAsyncDisposable
    {
        public ControlHostFixture Host => host;

        public OnvifResponder Responder => responder;

        public ValueTask DisposeAsync() => host.DisposeAsync();
    }

    internal static async Task<Rig> HostAsync(SimulatedCamera camera, bool withSub = true, Func<HttpMessageHandler, HttpMessageHandler>? wrap = null)
    {
        var responder = new OnvifResponder(camera, TimeProvider.System);
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<OnvifConnector>();
            services.AddSingleton<OnvifConnector>(_ => _ => wrap is null ? new SimulatedCameraHandler(responder) : wrap(new SimulatedCameraHandler(responder)));
        });
        await host.SignInAsync();
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord("gate", "Gate", camera.Manufacturer, camera.Model, "192.0.2.10", new Uri("http://192.0.2.10:8581/onvif/device_service"), "main", withSub ? "sub" : null, host.Time.GetUtcNow()),
            new CameraSecret("viewer", CameraPassword, new Uri("rtsp://192.0.2.10/main"), withSub ? new Uri("rtsp://192.0.2.10/sub") : null));
        return new Rig(host, responder);
    }

    internal static void BecomeRole(ControlHostFixture host, string role)
    {
        using Microsoft.Data.Sqlite.SqliteConnection connection = host.Services.GetRequiredService<ControlDatabase>().Connect();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE users SET role = $role, edit_scope = '{\"kind\":\"allExcept\",\"cameras\":[]}';";
        command.Parameters.AddWithValue("$role", role);
        command.ExecuteNonQuery();
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    [Fact]
    public async Task A_g711_stream_shows_its_encoder_its_options_and_aac_recommended()
    {
        await using Rig rig = await HostAsync(SimulatedCamera.Cam1);
        ControlHostFixture host = rig.Host;

        using HttpResponseMessage response = await host.Client.GetAsync(Encoder);
        JsonElement body = await JsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(("main", "on"), (body.GetProperty("role").GetString(), body.GetProperty("state").GetString()));
        JsonElement current = body.GetProperty("current");
        Assert.Equal(("G711", 8, 64), (current.GetProperty("encoding").GetString(), current.GetProperty("sampleRateKhz").GetInt32(), current.GetProperty("bitrateKbps").GetInt32()));
        Assert.Equal(["G711", "AAC"], body.GetProperty("options").EnumerateArray().Select(option => option.GetProperty("encoding").GetString()));
        Assert.True(body.GetProperty("recommendAac").GetBoolean());
        Assert.True(body.GetProperty("canTurnOn").GetBoolean());
    }

    [Fact]
    public async Task A_profile_without_an_audio_encoder_reads_as_off_with_turn_on_offered_and_a_set_turns_it_on()
    {
        await using Rig rig = await HostAsync(SimulatedCamera.Cam1);
        OnvifResponder responder = rig.Responder;
        ControlHostFixture host = rig.Host;
        CameraStore cameras = host.Services.GetRequiredService<CameraStore>();

        JsonElement off = await JsonAsync(await host.Client.GetAsync("api/v1/devices/gate/streams/sub/audio-encoder"));
        using HttpResponseMessage turnedOn = await host.Client.PutAsJsonAsync("api/v1/devices/gate/streams/sub/audio-encoder", new { encoding = "G711" });

        Assert.Equal("off", off.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, off.GetProperty("current").ValueKind);
        Assert.True(off.GetProperty("canTurnOn").GetBoolean());
        Assert.False(off.GetProperty("recommendAac").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, turnedOn.StatusCode);
        Assert.Equal("G711", (await JsonAsync(turnedOn)).GetProperty("applied").GetProperty("encoding").GetString());
        responder.AudioOf("sub", out bool attached);
        Assert.True(attached);
        Assert.Equal((0UL, 1UL), cameras.RestartGenerations()["gate"]);
    }

    [Fact]
    public async Task A_switch_to_aac_is_read_back_and_a_refusal_is_reported()
    {
        await using Rig rig = await HostAsync(SimulatedCamera.Cam1);
        OnvifResponder responder = rig.Responder;
        ControlHostFixture host = rig.Host;
        await AuditHooksTests.StartAuditAsync(host);
        CameraStore cameras = host.Services.GetRequiredService<CameraStore>();

        using HttpResponseMessage switched = await host.Client.PutAsJsonAsync(Encoder, new { encoding = "AAC" });
        JsonElement body = await JsonAsync(switched);
        host.Time.Advance(TimeSpan.FromSeconds(3));
        using HttpResponseMessage refused = await host.Client.PutAsJsonAsync(Encoder, new { sampleRateKhz = 48 });
        string refusal = await refused.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, switched.StatusCode);
        JsonElement applied = body.GetProperty("applied");
        Assert.Equal(("AAC", 16, 32), (applied.GetProperty("encoding").GetString(), applied.GetProperty("sampleRateKhz").GetInt32(), applied.GetProperty("bitrateKbps").GetInt32()));
        Assert.Equal(0, body.GetProperty("differences").GetArrayLength());
        Assert.Equal(new SimulatedAudioSetting("AAC", 16, 32), responder.AudioOf("main", out _));
        Assert.Equal((1UL, 0UL), cameras.RestartGenerations()["gate"]);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("sampleRateKhz", refusal, StringComparison.Ordinal);
        Assert.Equal(new SimulatedAudioSetting("AAC", 16, 32), responder.AudioOf("main", out _));
        Bullseye.Control.Host.Store.StoredAudit row = Assert.Single(await AuditHooksTests.FlushAuditAsync(host), row => row.Action == "device_changed");
        Assert.Equal(("admin changed the main stream audio of Gate.", "gate"), (row.Description, row.CameraId));
        Assert.Contains("The main stream audio of camera gate was set by admin: encoding=AAC, sampleRateKhz=16, bitrateKbps=32", host.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_encoding_the_camera_does_not_offer_is_refused_and_nothing_is_written()
    {
        await using Rig rig = await HostAsync(SimulatedCamera.Cam1);
        OnvifResponder responder = rig.Responder;
        ControlHostFixture host = rig.Host;

        // The camera does not offer Opus, so nothing is written.
        using HttpResponseMessage response = await host.Client.PutAsJsonAsync(Encoder, new { encoding = "OPUS" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(new SimulatedAudioSetting("G711", 8, 64), responder.AudioOf("main", out _));
    }

    [Fact]
    public async Task A_camera_with_no_audio_source_reads_as_none()
    {
        await using Rig rig = await HostAsync(SimulatedCamera.Mute, withSub: false);
        ControlHostFixture host = rig.Host;

        JsonElement encoder = await JsonAsync(await host.Client.GetAsync(Encoder));
        using HttpResponseMessage refreshed = await host.Client.PostAsync(Audio + "/refresh", null);
        JsonElement facts = await JsonAsync(refreshed);
        using HttpResponseMessage set = await host.Client.PutAsJsonAsync(Encoder, new { encoding = "AAC" });

        Assert.Equal(("none", false, false), (encoder.GetProperty("state").GetString(), encoder.GetProperty("canTurnOn").GetBoolean(), encoder.GetProperty("recommendAac").GetBoolean()));
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        Assert.False(facts.GetProperty("hasInput").GetBoolean());
        Assert.Equal("none", Assert.Single(facts.GetProperty("streams").EnumerateArray()).GetProperty("state").GetString());
        Assert.NotEqual(JsonValueKind.Null, facts.GetProperty("readAt").ValueKind);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, set.StatusCode);
    }

    [Fact]
    public async Task The_facts_take_the_codec_from_what_the_media_core_receives_and_the_state_from_onvif()
    {
        await using Rig rig = await HostAsync(SimulatedCamera.Cam1);
        ControlHostFixture host = rig.Host;
        host.Media.Status = new Wire.StatusReply
        {
            Streams =
            {
                new Wire.StreamStatus { CameraId = "gate", Role = Wire.StreamRole.Main, AudioCodec = "PCMA", AudioSampleRate = 8000, AudioChannels = 1 },
                new Wire.StreamStatus { CameraId = "gate", Role = Wire.StreamRole.Sub },
            },
        };

        JsonElement before = await JsonAsync(await host.Client.GetAsync(Audio));
        using HttpResponseMessage refreshed = await host.Client.PostAsync(Audio + "/refresh", null);
        JsonElement after = await JsonAsync(refreshed);

        Assert.Equal(JsonValueKind.Null, before.GetProperty("readAt").ValueKind);
        Assert.Equal(["on", "none"], before.GetProperty("streams").EnumerateArray().Select(stream => stream.GetProperty("state").GetString()));
        JsonElement[] streams = [.. after.GetProperty("streams").EnumerateArray()];
        Assert.True(after.GetProperty("hasInput").GetBoolean());
        Assert.Equal(("on", "PCMA", 8000, 1, true), (streams[0].GetProperty("state").GetString(), streams[0].GetProperty("codec").GetString(), streams[0].GetProperty("sampleRate").GetInt32(), streams[0].GetProperty("channels").GetInt32(), streams[0].GetProperty("recordable").GetBoolean()));
        Assert.Equal(("off", JsonValueKind.Null), (streams[1].GetProperty("state").GetString(), streams[1].GetProperty("codec").ValueKind));
        Assert.Equal(JsonValueKind.Null, after.GetProperty("transcodeTarget").ValueKind);
        // Talk is checked with the refresh (Task 16): cam1 has no backchannel (the fake media core's probe says so) and no talk profile.
        Assert.Equal(JsonValueKind.Null, before.GetProperty("talk").ValueKind);
        Assert.Equal("""{"supported":false}""", after.GetProperty("talk").GetRawText());
    }

    [Fact]
    public async Task A_camera_that_refuses_the_audio_output_calls_still_has_its_audio_read()
    {
        await using Rig rig = await HostAsync(SimulatedCamera.Cam1 with { RefusesAudioOutputs = true });

        using HttpResponseMessage refreshed = await rig.Host.Client.PostAsync(Audio + "/refresh", null);
        JsonElement after = await JsonAsync(refreshed);

        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        Assert.True(after.GetProperty("hasInput").GetBoolean());
        Assert.Equal("on", after.GetProperty("streams")[0].GetProperty("state").GetString());
    }

    [Fact]
    public async Task A_codec_the_media_core_cannot_read_is_not_recordable()
    {
        await using Rig rig = await HostAsync(SimulatedCamera.Cam1);
        ControlHostFixture host = rig.Host;
        host.Media.Status = new Wire.StatusReply
        {
            Streams = { new Wire.StreamStatus { CameraId = "gate", Role = Wire.StreamRole.Main, AudioCodec = "unsupported:G729" } },
        };

        JsonElement main = (await JsonAsync(await host.Client.GetAsync(Audio))).GetProperty("streams")[0];

        Assert.False(main.GetProperty("recordable").GetBoolean());
    }

    [Theory]
    [InlineData("Editor")]
    [InlineData("Viewer")]
    public async Task A_viewer_cannot_read_or_set_the_audio_encoder(string role)
    {
        await using Rig rig = await HostAsync(SimulatedCamera.Cam1);
        OnvifResponder responder = rig.Responder;
        ControlHostFixture host = rig.Host;
        BecomeRole(host, role);

        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.GetAsync(Encoder)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.PutAsJsonAsync(Encoder, new { encoding = "AAC" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync(Audio)).StatusCode);
        Assert.Equal(new SimulatedAudioSetting("G711", 8, 64), responder.AudioOf("main", out _));
    }

    [Fact]
    public async Task A_viewer_cannot_refresh_the_audio()
    {
        await using Rig rig = await HostAsync(SimulatedCamera.Cam1);
        ControlHostFixture host = rig.Host;
        BecomeRole(host, "Viewer");

        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.PostAsync(Audio + "/refresh", null)).StatusCode);
    }

    [Fact]
    public async Task The_answer_holds_no_address_and_no_login()
    {
        await using Rig rig = await HostAsync(SimulatedCamera.Cam1);
        ControlHostFixture host = rig.Host;

        var texts = new List<string>();
        foreach (HttpResponseMessage response in new[]
        {
            await host.Client.PostAsync(Audio + "/refresh", null),
            await host.Client.GetAsync(Audio),
            await host.Client.GetAsync(Encoder),
            await host.Client.PutAsJsonAsync(Encoder, new { encoding = "AAC" }),
        })
        {
            using (response)
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                texts.Add(await response.Content.ReadAsStringAsync());
            }
        }

        Assert.All(texts, text =>
        {
            Assert.DoesNotContain(CameraPassword, text, StringComparison.Ordinal);
            Assert.DoesNotContain("192.0.2", text, StringComparison.Ordinal);
            Assert.DoesNotContain("device_service", text, StringComparison.Ordinal);
            Assert.DoesNotContain("viewer", text, StringComparison.Ordinal);
        });

        // The log names the signed-in user's address, which is not the camera's; the camera's address and login are never in it.
        string logs = host.Logs.Text;
        Assert.DoesNotContain(CameraPassword, logs, StringComparison.Ordinal);
        Assert.DoesNotContain("device_service", logs, StringComparison.Ordinal);
        Assert.DoesNotContain("rtsp://", logs, StringComparison.Ordinal);
        Assert.DoesNotContain("viewer", logs, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_camera_or_stream_is_not_found()
    {
        await using Rig rig = await HostAsync(SimulatedCamera.Cam1, withSub: false);
        ControlHostFixture host = rig.Host;

        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("api/v1/devices/nowhere/audio")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("api/v1/devices/gate/streams/sub/audio-encoder")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("api/v1/devices/gate/streams/third/audio-encoder")).StatusCode);
    }
}
