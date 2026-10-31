using System.Net;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Audio;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// <c>audio.auto_aac</c> (D11): the "AAC recommended" click done by the server at adoption and at each refresh, only for a stream that is
/// on and offers AAC, never turning audio on, audited each time.
/// </summary>
public class AutoAacTests
{
    private static void AutoAacGlobally(ControlHostFixture host, bool on)
    {
        SettingsStore settings = host.Services.GetRequiredService<SettingsStore>();
        settings.SaveGlobal(settings.Global() with { AutoAac = on });
    }

    [Fact]
    public async Task With_auto_aac_off_adoption_never_writes_the_audio_encoder()
    {
        await using AudioEncoderApiTests.Rig rig = await AudioEncoderApiTests.HostAsync(SimulatedCamera.Cam1);

        await rig.Host.Services.GetRequiredService<AutoAac>().AdoptedAsync("gate", CancellationToken.None);

        Assert.Equal(new SimulatedAudioSetting("G711", 8, 64), rig.Responder.AudioOf("main", out _));
        CameraAudioFacts facts = rig.Host.Services.GetRequiredService<CameraStore>().AudioFacts("gate")!;
        Assert.True(facts.HasInput);
        Assert.Equal(new AudioEncoderSettings("G711", 8, 64), facts.For("main")!.Current);
        Assert.True(facts.For("main")!.RecommendAac);
        Assert.Equal((0UL, 0UL), rig.Host.Services.GetRequiredService<CameraStore>().RestartGenerations()["gate"]);
    }

    [Fact]
    public async Task With_auto_aac_on_a_g711_stream_offering_aac_is_switched_and_audited()
    {
        await using AudioEncoderApiTests.Rig rig = await AudioEncoderApiTests.HostAsync(SimulatedCamera.Cam1);
        await AuditHooksTests.StartAuditAsync(rig.Host);
        AutoAacGlobally(rig.Host, on: true);

        await rig.Host.Services.GetRequiredService<AutoAac>().AdoptedAsync("gate", CancellationToken.None);

        Assert.Equal(new SimulatedAudioSetting("AAC", 16, 32), rig.Responder.AudioOf("main", out _));
        CameraStore cameras = rig.Host.Services.GetRequiredService<CameraStore>();
        Assert.Equal(new AudioEncoderSettings("AAC", 16, 32), cameras.AudioFacts("gate")!.For("main")!.Current);
        Assert.Equal((1UL, 0UL), cameras.RestartGenerations()["gate"]);
        StoredAudit row = Assert.Single(await AuditHooksTests.FlushAuditAsync(rig.Host), row => row.Action == "device_changed");
        Assert.Equal(("system", "gate"), (row.ActorKind, row.CameraId));
        Assert.Equal("The server switched the main stream audio of Gate to AAC (automatic AAC is on).", row.Description);
    }

    [Fact]
    public async Task Auto_aac_never_attaches_an_audio_encoder_that_was_off()
    {
        await using AudioEncoderApiTests.Rig rig = await AudioEncoderApiTests.HostAsync(SimulatedCamera.Cam1);
        AutoAacGlobally(rig.Host, on: true);

        using HttpResponseMessage response = await rig.Host.Client.PostAsync("api/v1/devices/gate/audio/refresh", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        rig.Responder.AudioOf("sub", out bool attached);
        Assert.False(attached);
        Assert.Equal(AudioStates.Off, rig.Host.Services.GetRequiredService<CameraStore>().AudioFacts("gate")!.For("sub")!.State);
        Assert.Equal((1UL, 0UL), rig.Host.Services.GetRequiredService<CameraStore>().RestartGenerations()["gate"]);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task A_camera_override_of_auto_aac_beats_the_global_value(bool global, bool camera)
    {
        await using AudioEncoderApiTests.Rig rig = await AudioEncoderApiTests.HostAsync(SimulatedCamera.Cam1);
        AutoAacGlobally(rig.Host, global);
        SettingsStore settings = rig.Host.Services.GetRequiredService<SettingsStore>();
        settings.SaveCamera("gate", settings.Camera("gate") with { AutoAac = camera });

        using HttpResponseMessage response = await rig.Host.Client.PostAsync("api/v1/devices/gate/audio/refresh", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(camera ? "AAC" : "G711", rig.Responder.AudioOf("main", out _)!.Encoding);
    }

    [Fact]
    public async Task A_stream_that_is_aac_already_or_offers_no_aac_is_left_alone()
    {
        await using AudioEncoderApiTests.Rig aac = await AudioEncoderApiTests.HostAsync(SimulatedCamera.Cam2);
        await using AudioEncoderApiTests.Rig g726 = await AudioEncoderApiTests.HostAsync(SimulatedCamera.Porch, withSub: false);
        AutoAacGlobally(aac.Host, on: true);
        AutoAacGlobally(g726.Host, on: true);

        await aac.Host.Services.GetRequiredService<AutoAac>().AdoptedAsync("gate", CancellationToken.None);
        await g726.Host.Services.GetRequiredService<AutoAac>().AdoptedAsync("gate", CancellationToken.None);

        Assert.Equal(new SimulatedAudioSetting("AAC", 16, 32), aac.Responder.AudioOf("main", out _));
        Assert.Equal(new SimulatedAudioSetting("G726", 8, 32), g726.Responder.AudioOf("main", out _));
        Assert.Equal((0UL, 0UL), g726.Host.Services.GetRequiredService<CameraStore>().RestartGenerations()["gate"]);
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
        AutoAacGlobally(rig.Host, on: true);
        CameraStore cameras = rig.Host.Services.GetRequiredService<CameraStore>();

        await rig.Host.Services.GetRequiredService<AutoAac>().RefreshAsync("gate", cancel.Token);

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
        AutoAac audio = rig.Host.Services.GetRequiredService<AutoAac>();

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
    public void The_plan_is_aac_only_for_a_stream_that_is_on_is_not_aac_and_offers_it()
    {
        AudioEncodingOption[] both = [new("G711", [8], [64]), new("AAC", [16], [32])];

        Assert.Equal(new AudioEncoderSettings("AAC", null, null), AutoAac.Plan(new StreamAudioFacts("main", AudioStates.On, new AudioEncoderSettings("G711", 8, 64), both, true)));
        Assert.Null(AutoAac.Plan(new StreamAudioFacts("main", AudioStates.On, new AudioEncoderSettings("AAC", 16, 32), both, true)));
        Assert.Null(AutoAac.Plan(new StreamAudioFacts("sub", AudioStates.Off, null, both, true)));
        Assert.Null(AutoAac.Plan(new StreamAudioFacts("main", AudioStates.None, null, [], false)));
        Assert.Null(AutoAac.Plan(new StreamAudioFacts("main", AudioStates.On, new AudioEncoderSettings("G726", 8, 32), [new("G726", [8], [32])], true)));
    }
}
