using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Audio;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The wanted camera settings, applied by the server at adoption and at each refresh of a camera's audio: for each stream the
/// first listed codec the camera offers is set if the stream holds another; an empty list leaves the camera as it is; audio is never turned
/// on; each change is audited.
/// </summary>
public class WantedCodecAdoptionTests
{
    private static void WantGlobally(ControlHostFixture host, IReadOnlyList<string>? video = null, IReadOnlyList<string>? audio = null)
    {
        SettingsStore settings = host.Services.GetRequiredService<SettingsStore>();
        settings.SaveGlobal(settings.Global() with { PreferVideoCodecs = video, PreferAudioCodecs = audio });
    }

    private static async Task<string?> VideoEncodingAsync(ControlHostFixture host, string role)
    {
        using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/devices/gate/streams/{role}/encoder");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("current").GetProperty("encoding").GetString();
    }

    [Fact]
    public async Task With_nothing_wanted_adoption_never_asks_for_the_video_encoder_and_writes_no_encoder()
    {
        var calls = new CountCalls();
        await using AudioEncoderApiTests.Rig rig = await AudioEncoderApiTests.HostAsync(SimulatedCamera.Cam2, wrap: inner => calls.Wrap(inner));

        await rig.Host.Services.GetRequiredService<CameraRefresh>().AdoptedAsync("gate", CancellationToken.None);

        Assert.Equal(0, calls.Of("VideoEncoderConfiguration"));
        Assert.Equal(0, calls.Of("SetAudioEncoderConfiguration"));
        CameraAudioFacts facts = rig.Host.Services.GetRequiredService<CameraStore>().AudioFacts("gate")!;
        Assert.True(facts.HasInput);
        Assert.Equal((0UL, 0UL), rig.Host.Services.GetRequiredService<CameraStore>().RestartGenerations()["gate"]);
        Assert.Equal("H265", await VideoEncodingAsync(rig.Host, "main"));
    }

    /// <summary>Counts the ONVIF requests whose body names an operation.</summary>
    private sealed class CountCalls
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _bodies = new();

        public HttpMessageHandler Wrap(HttpMessageHandler inner) => new Counting(inner, _bodies);

        public int Of(string operation) => _bodies.Count(body => body.Contains(operation, StringComparison.Ordinal));

        private sealed class Counting(HttpMessageHandler inner, System.Collections.Concurrent.ConcurrentQueue<string> bodies) : DelegatingHandler(inner)
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                bodies.Enqueue(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
                return await base.SendAsync(request, cancellationToken);
            }
        }
    }

    [Fact]
    public async Task A_g711_stream_whose_camera_offers_the_first_wanted_audio_codec_is_switched_and_audited()
    {
        await using AudioEncoderApiTests.Rig rig = await AudioEncoderApiTests.HostAsync(SimulatedCamera.Cam1);
        await AuditHooksTests.StartAuditAsync(rig.Host);
        WantGlobally(rig.Host, audio: ["G726", "AAC", "G711"]);

        await rig.Host.Services.GetRequiredService<CameraRefresh>().AdoptedAsync("gate", CancellationToken.None);

        Assert.Equal(new SimulatedAudioSetting("AAC", 16, 32), rig.Responder.AudioOf("main", out _));
        CameraStore cameras = rig.Host.Services.GetRequiredService<CameraStore>();
        Assert.Equal(new AudioEncoderSettings("AAC", 16, 32), cameras.AudioFacts("gate")!.For("main")!.Current);
        Assert.Equal((1UL, 0UL), cameras.RestartGenerations()["gate"]);
        StoredAudit row = Assert.Single(await AuditHooksTests.FlushAuditAsync(rig.Host), row => row.Action == "device_changed");
        Assert.Equal(("system", "gate"), (row.ActorKind, row.CameraId));
        Assert.Equal("The server set the main stream audio of Gate to AAC (wanted camera settings).", row.Description);
    }

    [Fact]
    public async Task Each_stream_gets_the_first_wanted_video_codec_its_camera_offers_and_the_change_is_audited()
    {
        await using AudioEncoderApiTests.Rig rig = await AudioEncoderApiTests.HostAsync(SimulatedCamera.Cam2);
        await AuditHooksTests.StartAuditAsync(rig.Host);
        WantGlobally(rig.Host, video: ["MJPEG", "H264", "H265"]);

        using HttpResponseMessage response = await rig.Host.Client.PostAsync("api/v1/devices/gate/audio/refresh", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("H264", await VideoEncodingAsync(rig.Host, "main"));
        Assert.Equal("H264", await VideoEncodingAsync(rig.Host, "sub"));
        Assert.Equal((1UL, 1UL), rig.Host.Services.GetRequiredService<CameraStore>().RestartGenerations()["gate"]);
        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(rig.Host);
        Assert.Contains(rows, row => row.Description == "The server set the main stream video of Gate to H.264 (wanted camera settings).");
        Assert.Contains(rows, row => row.Description == "The server set the sub stream video of Gate to H.264 (wanted camera settings).");
    }

    [Fact]
    public async Task A_video_codec_set_by_hand_wins_over_the_wanted_list_and_the_other_stream_still_follows_it()
    {
        await using AudioEncoderApiTests.Rig rig = await AudioEncoderApiTests.HostAsync(SimulatedCamera.Cam2);
        WantGlobally(rig.Host, video: ["H264", "H265"]);
        using (HttpResponseMessage set = await rig.Host.Client.PutAsJsonAsync("api/v1/devices/gate/streams/main/encoder", new { encoding = "H265" }))
        {
            Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        }

        using HttpResponseMessage response = await rig.Host.Client.PostAsync("api/v1/devices/gate/audio/refresh", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("H265", await VideoEncodingAsync(rig.Host, "main"));
        Assert.Equal("H264", await VideoEncodingAsync(rig.Host, "sub"));
    }

    [Fact]
    public async Task A_stream_told_to_follow_the_wanted_codecs_again_loses_its_hand_choice_and_the_next_refresh_applies_the_list()
    {
        await using AudioEncoderApiTests.Rig rig = await AudioEncoderApiTests.HostAsync(SimulatedCamera.Cam2);
        WantGlobally(rig.Host, video: ["H264", "H265"]);
        using (HttpResponseMessage set = await rig.Host.Client.PutAsJsonAsync("api/v1/devices/gate/streams/main/encoder", new { encoding = "H265" }))
        {
            Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        }

        using HttpResponseMessage follow = await rig.Host.Client.DeleteAsync("api/v1/devices/gate/streams/main/encoder/by-hand");
        using HttpResponseMessage response = await rig.Host.Client.PostAsync("api/v1/devices/gate/audio/refresh", null);

        Assert.Equal(HttpStatusCode.NoContent, follow.StatusCode);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("H264", await VideoEncodingAsync(rig.Host, "main"));
        Assert.Null(rig.Host.Services.GetRequiredService<CameraStore>().VideoCodecByHand("gate", "main"));
    }

    [Fact]
    public async Task A_stream_that_holds_the_wanted_video_codec_already_is_left_alone()
    {
        await using AudioEncoderApiTests.Rig rig = await AudioEncoderApiTests.HostAsync(SimulatedCamera.Cam2);
        WantGlobally(rig.Host, video: ["H265", "H264"]);

        await rig.Host.Services.GetRequiredService<CameraRefresh>().AdoptedAsync("gate", CancellationToken.None);

        Assert.Equal("H265", await VideoEncodingAsync(rig.Host, "main"));
        Assert.Equal((0UL, 0UL), rig.Host.Services.GetRequiredService<CameraStore>().RestartGenerations()["gate"]);
    }

    [Fact]
    public async Task Wanted_audio_codecs_never_attach_an_audio_encoder_that_was_off()
    {
        await using AudioEncoderApiTests.Rig rig = await AudioEncoderApiTests.HostAsync(SimulatedCamera.Cam1);
        WantGlobally(rig.Host, audio: ["AAC"]);

        using HttpResponseMessage response = await rig.Host.Client.PostAsync("api/v1/devices/gate/audio/refresh", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        rig.Responder.AudioOf("sub", out bool attached);
        Assert.False(attached);
        Assert.Equal(AudioStates.Off, rig.Host.Services.GetRequiredService<CameraStore>().AudioFacts("gate")!.For("sub")!.State);
        Assert.Equal((1UL, 0UL), rig.Host.Services.GetRequiredService<CameraStore>().RestartGenerations()["gate"]);
    }

    [Fact]
    public async Task A_camera_that_lists_nothing_of_its_own_is_left_alone_under_a_global_list()
    {
        await using AudioEncoderApiTests.Rig rig = await AudioEncoderApiTests.HostAsync(SimulatedCamera.Cam1);
        WantGlobally(rig.Host, audio: ["AAC"]);
        SettingsStore settings = rig.Host.Services.GetRequiredService<SettingsStore>();
        settings.SaveCamera("gate", settings.Camera("gate") with { PreferAudioCodecs = [] });

        using HttpResponseMessage response = await rig.Host.Client.PostAsync("api/v1/devices/gate/audio/refresh", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("G711", rig.Responder.AudioOf("main", out _)!.Encoding);
    }

    [Fact]
    public async Task A_camera_list_beats_an_empty_global_one()
    {
        await using AudioEncoderApiTests.Rig rig = await AudioEncoderApiTests.HostAsync(SimulatedCamera.Cam1);
        SettingsStore settings = rig.Host.Services.GetRequiredService<SettingsStore>();
        settings.SaveCamera("gate", settings.Camera("gate") with { PreferAudioCodecs = ["AAC"] });

        using HttpResponseMessage response = await rig.Host.Client.PostAsync("api/v1/devices/gate/audio/refresh", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("AAC", rig.Responder.AudioOf("main", out _)!.Encoding);
    }

    [Fact]
    public async Task A_camera_that_offers_none_of_the_wanted_codecs_is_left_alone_and_the_log_says_so()
    {
        await using AudioEncoderApiTests.Rig rig = await AudioEncoderApiTests.HostAsync(SimulatedCamera.Porch, withSub: false);
        WantGlobally(rig.Host, video: ["MJPEG"], audio: ["AAC"]);

        await rig.Host.Services.GetRequiredService<CameraRefresh>().AdoptedAsync("gate", CancellationToken.None);

        Assert.Equal(new SimulatedAudioSetting("G726", 8, 32), rig.Responder.AudioOf("main", out _));
        Assert.Equal("H264", await VideoEncodingAsync(rig.Host, "main"));
        Assert.Equal((0UL, 0UL), rig.Host.Services.GetRequiredService<CameraStore>().RestartGenerations()["gate"]);
        Assert.Contains("offers none of the wanted audio codecs", rig.Host.Logs.Text, StringComparison.Ordinal);
        Assert.Contains("offers none of the wanted video codecs", rig.Host.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_encoder_gone_between_the_read_and_the_switch_is_not_turned_on_and_nothing_is_written()
    {
        await using AudioEncoderApiTests.Rig rig = await AudioEncoderApiTests.HostAsync(SimulatedCamera.Cam1);
        AudioFactsReader reader = rig.Host.Services.GetRequiredService<AudioFactsReader>();

        // The sub stream has no audio encoder: as one whose encoder went after it was read as on.
        StreamTuneException refused = await Assert.ThrowsAsync<StreamTuneException>(() => reader.ApplyAsync(
            new TuneTarget(new Uri("http://192.0.2.10:8581/onvif/device_service"), "viewer", "sim-password", "sub"),
            new AudioEncoderSettings("AAC", null, null),
            CancellationToken.None,
            allowTurnOn: false));

        Assert.Equal(TuneFailure.Refused, refused.Failure);
        Assert.Equal(new SimulatedAudioSetting("G711", 8, 64), rig.Responder.AudioOf("sub", out bool attached));
        Assert.False(attached);
    }

    [Fact]
    public async Task A_switch_cancelled_right_after_the_set_is_still_audited_counted_and_kept()
    {
        using var cancel = new CancellationTokenSource();
        await using AudioEncoderApiTests.Rig rig = await AudioEncoderApiTests.HostAsync(SimulatedCamera.Cam1, wrap: inner => new CancelAfterSet(inner, cancel));
        await AuditHooksTests.StartAuditAsync(rig.Host);
        WantGlobally(rig.Host, audio: ["AAC"]);
        CameraStore cameras = rig.Host.Services.GetRequiredService<CameraStore>();

        await rig.Host.Services.GetRequiredService<CameraRefresh>().RefreshAsync("gate", cancel.Token);

        Assert.True(cancel.IsCancellationRequested);
        Assert.Equal(new SimulatedAudioSetting("AAC", 16, 32), rig.Responder.AudioOf("main", out _));
        Assert.Equal((1UL, 0UL), cameras.RestartGenerations()["gate"]);
        Assert.Equal(new AudioEncoderSettings("AAC", 16, 32), cameras.AudioFacts("gate")!.For("main")!.Current);
        StoredAudit row = Assert.Single(await AuditHooksTests.FlushAuditAsync(rig.Host), row => row.Action == "device_changed");
        Assert.Equal("system", row.ActorKind);
    }

    [Fact]
    public async Task The_adoption_read_runs_in_the_background_and_a_failure_never_escapes()
    {
        await using AudioEncoderApiTests.Rig rig = await AudioEncoderApiTests.HostAsync(SimulatedCamera.Cam1);
        CameraRefresh audio = rig.Host.Services.GetRequiredService<CameraRefresh>();

        await audio.StartAdopted("gate", CancellationToken.None);
        await audio.StartAdopted("nowhere", new CancellationToken(canceled: true));

        Assert.NotNull(rig.Host.Services.GetRequiredService<CameraStore>().AudioFacts("gate"));
    }

    /// <summary>Cancels <paramref name="cancel"/> as soon as the camera has taken an audio encoder set, before its answer reaches the client.</summary>
    private sealed class CancelAfterSet(HttpMessageHandler inner, CancellationTokenSource cancel) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            HttpResponseMessage response = await base.SendAsync(request, cancellationToken);
            if (body.Contains("SetAudioEncoderConfiguration", StringComparison.Ordinal))
            {
                await cancel.CancelAsync();
            }

            return response;
        }
    }

    [Fact]
    public void The_audio_plan_is_the_first_wanted_codec_only_for_a_stream_that_is_on_and_holds_another()
    {
        AudioEncodingOption[] both = [new("G711", [8], [64]), new("AAC", [16], [32])];
        var g711 = new StreamAudioFacts("main", AudioStates.On, new AudioEncoderSettings("G711", 8, 64), both, true);

        Assert.Equal(new AudioEncoderSettings("AAC", null, null), CameraRefresh.PlanAudio(["AAC"], g711));
        Assert.Null(CameraRefresh.PlanAudio(["G711", "AAC"], g711));
        Assert.Null(CameraRefresh.PlanAudio([], g711));
        Assert.Null(CameraRefresh.PlanAudio(["AAC"], new StreamAudioFacts("main", AudioStates.On, new AudioEncoderSettings("AAC", 16, 32), both, true)));
        Assert.Null(CameraRefresh.PlanAudio(["AAC"], new StreamAudioFacts("sub", AudioStates.Off, null, both, true)));
        Assert.Null(CameraRefresh.PlanAudio(["AAC"], new StreamAudioFacts("main", AudioStates.None, null, [], false)));
        Assert.Null(CameraRefresh.PlanAudio(["AAC"], new StreamAudioFacts("main", AudioStates.On, new AudioEncoderSettings("G726", 8, 32), [new("G726", [8], [32])], true)));
    }
}
