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
    public async Task A_camera_with_ptz_switched_off_is_never_sent_home()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await SelfTestAsync(rig);
        rig.Host.Services.GetRequiredService<SettingsStore>().UpdateCamera("gate", new Dictionary<string, JsonElement> { ["ptz.return_home_after"] = JsonDocument.Parse("5").RootElement });
        await PostAsync(rig, "move", new { pan = 1, timeoutMs = 600 });
        await Task.Delay(500);
        await PostAsync(rig, "stop");
        PtzPosition moved = await PositionAsync(rig.Responder);
        SwitchPtz(rig, on: false);

        rig.Host.Time.Advance(TimeSpan.FromMinutes(5));
        await rig.Host.Services.GetRequiredService<PtzIdleHome>().RunOnceAsync(CancellationToken.None);

        Assert.Equal(moved, await PositionAsync(rig.Responder));
        Assert.DoesNotContain("was sent home after idle time", rig.Host.Logs.Text, StringComparison.Ordinal);
        Assert.Empty(rig.Host.Services.GetRequiredService<PtzLeases>().Idle());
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
