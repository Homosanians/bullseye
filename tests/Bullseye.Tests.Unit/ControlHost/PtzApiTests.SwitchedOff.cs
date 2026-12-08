using System.Net;
using System.Text.Json;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// PTZ controls switched off (<c>ptz.enabled</c>, per camera): a fixed camera that says it has PTZ counts as fixed everywhere. The probe still runs,
/// and the capabilities say it reports PTZ, switched off.
/// </summary>
public partial class PtzApiTests
{
    private static readonly string[] PtzEnabledPath = ["ptz.enabled"];

    private static void SwitchPtz(Rig rig, bool on) =>
        rig.Host.Services.GetRequiredService<SettingsStore>().UpdateCamera("gate", new Dictionary<string, JsonElement> { ["ptz.enabled"] = JsonSerializer.SerializeToElement(on) });

    [Fact]
    public async Task A_camera_with_ptz_switched_off_offers_nothing_and_says_it_reports_ptz()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        JsonElement on = await JsonAsync(await rig.Client.GetAsync(Base + "capabilities"));
        SwitchPtz(rig, on: false);

        JsonElement off = await JsonAsync(await rig.Client.GetAsync(Base + "capabilities"));

        Assert.True(on.GetProperty("hasPtz").GetBoolean());
        Assert.False(on.GetProperty("switchedOff").GetBoolean());
        Assert.False(off.GetProperty("hasPtz").GetBoolean());
        Assert.True(off.GetProperty("switchedOff").GetBoolean());
        JsonElement offer = off.GetProperty("offer");
        foreach (string what in new[] { "move", "zoom", "center", "presets", "goHome", "selfTest", "nudge", "follow", "followZoom" })
        {
            Assert.False(offer.GetProperty(what).GetBoolean(), what);
        }

        // The probe's answer is kept: switched back on, the controls are there again.
        SwitchPtz(rig, on: true);
        JsonElement again = await JsonAsync(await rig.Client.GetAsync(Base + "capabilities"));
        Assert.True(again.GetProperty("hasPtz").GetBoolean());
    }

    [Fact]
    public async Task A_camera_with_ptz_switched_off_cannot_follow()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await PatchSettingsAsync(rig, new Dictionary<string, object> { ["autotrack.enabled"] = true, ["detection.enabled"] = true, ["ptz.enabled"] = false });

        JsonElement refused = await PostAsync(rig, "follow", new { x = 0.5, y = 0.5 }, HttpStatusCode.Conflict);

        Assert.Equal("no_ptz", refused.GetProperty("reason").GetString());
        Assert.Equal("PTZ is off for this camera", refused.GetProperty("title").GetString());
    }

    [Fact]
    public async Task A_camera_switched_off_away_from_home_is_taken_home_first_and_stays_away_to_the_analysis_until_then()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await SelfTestAsync(rig);
        await PatchSettingsAsync(rig, new Dictionary<string, object> { ["detection.enabled"] = true });
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 600 });
        await Task.Delay(500);
        await PostAsync(rig, "stop");
        Assert.True((await PositionAsync(rig.Responder)).Pan > 0.05);

        // The person's lease has run out: only the box's own way home moves the camera from here.
        rig.Host.Time.Advance(PtzLeases.Grace + TimeSpan.FromSeconds(1));
        PtzParking parking = rig.Host.Services.GetRequiredService<PtzParking>();
        AnalysisConfigurationPusher pusher = rig.Host.Services.GetRequiredService<AnalysisConfigurationPusher>();
        SwitchPtz(rig, on: false);
        bool awayWhileGoing = parking.Holds("gate") && pusher.CameraOf("gate")!.Ptz;
        await rig.Host.Services.GetRequiredService<PtzSwitchWatch>().Returning("gate").WaitAsync(TimeSpan.FromSeconds(20));

        Assert.True(awayWhileGoing);
        Assert.Equal(0, (await PositionAsync(rig.Responder)).Pan!.Value, 2);
        Assert.False(parking.Holds("gate"));
        Assert.False(pusher.CameraOf("gate")!.Ptz);
    }

    [Fact]
    public async Task A_camera_switched_off_away_that_cannot_go_home_stays_position_unknown_until_five_minutes_with_no_idle_time_set()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzBlind, picture: true);
        await SelfTestAsync(rig);
        await PatchSettingsAsync(rig, new Dictionary<string, object> { ["detection.enabled"] = true });
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 200 });
        await PostAsync(rig, "stop");
        rig.Host.Time.Advance(PtzLeases.Grace + TimeSpan.FromSeconds(1));
        AnalysisConfigurationPusher pusher = rig.Host.Services.GetRequiredService<AnalysisConfigurationPusher>();

        SwitchPtz(rig, on: false);
        await rig.Host.Services.GetRequiredService<PtzSwitchWatch>().Returning("gate").WaitAsync(TimeSpan.FromSeconds(20));

        JsonElement lost = await JsonAsync(await rig.Client.GetAsync(Base + "capabilities"));
        Assert.True(lost.GetProperty("switchedOff").GetBoolean());
        Assert.True(lost.GetProperty("positionUnknown").GetBoolean());
        Assert.True(pusher.CameraOf("gate")!.Ptz);

        // No person can say it is home any more: with Return home after idle at 0 it is counted home after five minutes.
        using HttpResponseMessage confirmed = await rig.Client.PostAsync(Base + "home/confirm", null);
        Assert.Equal(HttpStatusCode.NotFound, confirmed.StatusCode);
        rig.Host.Time.Advance(TimeSpan.FromMinutes(5));
        await rig.Host.Services.GetRequiredService<PtzIdleHome>().RunOnceAsync(CancellationToken.None);
        Assert.False((await JsonAsync(await rig.Client.GetAsync(Base + "capabilities"))).GetProperty("positionUnknown").GetBoolean());
        Assert.False(pusher.CameraOf("gate")!.Ptz);
    }

    [Fact]
    public async Task A_camera_switched_off_away_whose_way_home_failed_is_counted_home_after_five_minutes_never_paused_for_good()
    {
        // Its home does nothing: the move home goes out, the camera stays where it was and says so.
        await using Rig rig = await RigAsync(SimulatedCamera.PtzHomeLies);
        await SelfTestAsync(rig);
        await PatchSettingsAsync(rig, new Dictionary<string, object> { ["detection.enabled"] = true });
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 600 });
        await Task.Delay(500);
        await PostAsync(rig, "stop");
        rig.Host.Time.Advance(PtzLeases.Grace + TimeSpan.FromSeconds(1));
        AnalysisConfigurationPusher pusher = rig.Host.Services.GetRequiredService<AnalysisConfigurationPusher>();
        PtzIdleHome idle = rig.Host.Services.GetRequiredService<PtzIdleHome>();

        SwitchPtz(rig, on: false);
        await rig.Host.Services.GetRequiredService<PtzSwitchWatch>().Returning("gate").WaitAsync(TimeSpan.FromSeconds(20));
        await idle.RunOnceAsync(CancellationToken.None);
        JsonElement lost = await JsonAsync(await rig.Client.GetAsync(Base + "capabilities"));

        Assert.True(lost.GetProperty("positionUnknown").GetBoolean());
        Assert.Equal(JsonValueKind.Number, lost.GetProperty("zonesResumeInMs").ValueKind);
        Assert.True(pusher.CameraOf("gate")!.Ptz);

        rig.Host.Time.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        await idle.RunOnceAsync(CancellationToken.None);
        Assert.False((await JsonAsync(await rig.Client.GetAsync(Base + "capabilities"))).GetProperty("positionUnknown").GetBoolean());
        Assert.False(pusher.CameraOf("gate")!.Ptz);
    }

    [Fact]
    public async Task A_camera_with_ptz_switched_off_refuses_every_move_whoever_asks()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        PtzPosition before = await PositionAsync(rig.Responder);
        SwitchPtz(rig, on: false);

        foreach ((string path, object body) in new (string, object)[]
        {
            ("move", new { pan = 0.5, tilt = 0.0, zoom = 0.0 }),
            ("zoom", new { velocity = 0.5 }),
            ("center", new { x = 1.0, y = 0.5 }),
            ("home/go", new { }),
        })
        {
            JsonElement refused = await PostAsync(rig, path, body, HttpStatusCode.UnprocessableEntity);
            Assert.Equal("PTZ is off for this camera", refused.GetProperty("title").GetString());
        }

        // A stop still goes through: it never turns the camera.
        await PostAsync(rig, "stop");
        Assert.Equal(before, await PositionAsync(rig.Responder));
    }

    [Fact]
    public async Task A_camera_with_a_privacy_mask_offers_no_pad_says_why_and_cannot_be_switched_back_on()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        SwitchPtz(rig, on: false);
        Assert.True(rig.Host.Services.GetRequiredService<ZoneStore>().Replace("gate",
            [new Bullseye.Control.Domain.Analysis.Zone("p1", "Window", Bullseye.Control.Domain.Analysis.ZoneKind.PrivacyMask,
                [new(0.1, 0.1), new(0.4, 0.1), new(0.4, 0.5)], [], null, null, "series-2")]));

        using HttpResponseMessage refused = await PatchSettingsAsync(rig, new Dictionary<string, object> { ["ptz.enabled"] = true });
        using var inherit = new HttpRequestMessage(HttpMethod.Patch, Settings) { Content = System.Net.Http.Json.JsonContent.Create(new { inherit = PtzEnabledPath }) };
        using HttpResponseMessage reset = await rig.Client.SendAsync(inherit);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("Remove the mask", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, reset.StatusCode);

        // Switched on by a store that skipped the check: the pad, zoom and click to move are not offered, and the capabilities say why.
        SwitchPtz(rig, on: true);
        JsonElement caps = await JsonAsync(await rig.Client.GetAsync(Base + "capabilities"));
        Assert.True(caps.GetProperty("masked").GetBoolean());
        JsonElement offer = caps.GetProperty("offer");
        foreach (string what in new[] { "move", "zoom", "center", "nudge", "follow" })
        {
            Assert.False(offer.GetProperty(what).GetBoolean(), what);
        }
    }

    [Fact]
    public async Task A_camera_with_ptz_switched_off_is_fixed_to_the_analysis_so_it_is_never_away()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        rig.Host.Services.GetRequiredService<PtzStore>().SaveCapabilities("gate", new PtzCapabilities { CanMove = true });
        await PatchSettingsAsync(rig, new Dictionary<string, object> { ["detection.enabled"] = true });
        AnalysisConfigurationPusher pusher = rig.Host.Services.GetRequiredService<AnalysisConfigurationPusher>();
        bool before = pusher.CameraOf("gate")!.Ptz;

        SwitchPtz(rig, on: false);

        Assert.True(before);
        Assert.False(pusher.CameraOf("gate")!.Ptz);
    }
}
