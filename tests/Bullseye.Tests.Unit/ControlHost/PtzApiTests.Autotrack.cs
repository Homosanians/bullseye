using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>Autotrack's contract (1k Task 7): its settings that depend on the camera, its preset use and the follow routes' own checks.</summary>
public partial class PtzApiTests
{
    private const string Settings = "api/v1/devices/gate/settings";

    private static readonly string[] FollowPosts = ["follow", "follow/stop"];
    private static readonly string[] FollowGets = ["follow", "follow/stream"];

    private static async Task<HttpResponseMessage> PatchSettingsAsync(Rig rig, object values)
    {
        using var patch = new HttpRequestMessage(HttpMethod.Patch, Settings) { Content = JsonContent.Create(new { values }) };
        return await rig.Client.SendAsync(patch);
    }

    private static void Measured(Rig rig, bool continuous) =>
        rig.Host.Services.GetRequiredService<PtzStore>().SaveResponse("gate", new PtzResponse
        {
            MeasuredAt = rig.Host.Time.GetUtcNow(),
            StepDelay = TimeSpan.FromMilliseconds(600),
            StepTime = TimeSpan.FromMilliseconds(700),
            PanContinuous = continuous,
        });

    [Fact]
    public async Task Move_mode_continuous_is_refused_without_a_measurement()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);

        using HttpResponseMessage unmeasured = await PatchSettingsAsync(rig, new Dictionary<string, object> { ["autotrack.move_mode"] = "continuous" });
        JsonElement unmeasuredBody = await JsonAsync(unmeasured);
        Measured(rig, continuous: false);
        using HttpResponseMessage none = await PatchSettingsAsync(rig, new Dictionary<string, object> { ["autotrack.move_mode"] = "continuous" });
        JsonElement noneBody = await JsonAsync(none);
        using HttpResponseMessage steps = await PatchSettingsAsync(rig, new Dictionary<string, object> { ["autotrack.move_mode"] = "steps" });
        Measured(rig, continuous: true);
        using HttpResponseMessage found = await PatchSettingsAsync(rig, new Dictionary<string, object> { ["autotrack.move_mode"] = "continuous" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, unmeasured.StatusCode);
        JsonElement error = Assert.Single(unmeasuredBody.GetProperty("errors").EnumerateArray());
        Assert.Equal("autotrack.move_mode", error.GetProperty("path").GetString());
        Assert.Contains("has not been measured", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, none.StatusCode);
        Assert.Contains("found no continuous moves", noneBody.GetProperty("errors")[0].GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, steps.StatusCode);
        Assert.Equal(HttpStatusCode.OK, found.StatusCode);
        Assert.Equal(AutotrackMoveMode.Continuous, rig.Host.Services.GetRequiredService<SettingsStore>().Resolve("gate").Settings.AutotrackMoveMode);
    }

    [Fact]
    public async Task The_return_preset_shows_as_a_use_before_delete()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        await rig.Client.GetAsync(Base + "presets");
        using HttpResponseMessage set = await PatchSettingsAsync(rig, new Dictionary<string, object> { ["autotrack.return_preset"] = "slot:1" });

        using HttpResponseMessage refused = await rig.Client.DeleteAsync(Base + "presets/slot:1");
        JsonElement body = await JsonAsync(refused);

        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("urn:bullseye:problem:ptz-preset-in-use", body.GetProperty("type").GetString());
        JsonElement use = Assert.Single(body.GetProperty("uses").EnumerateArray());
        Assert.Equal("autotrack-return", use.GetProperty("kind").GetString());
        Assert.NotNull(rig.Host.Services.GetRequiredService<PtzStore>().Find("gate", "slot:1"));
    }

    [Fact]
    public async Task A_return_preset_that_is_not_a_preset_key_is_refused()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);

        using HttpResponseMessage refused = await PatchSettingsAsync(rig, new Dictionary<string, object> { ["autotrack.return_preset"] = "door" });
        using HttpResponseMessage global = await rig.Client.PatchAsJsonAsync("api/v1/settings", new { values = new Dictionary<string, object> { ["autotrack.return_preset"] = "slot:1" } });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, global.StatusCode);
    }

    [Fact]
    public async Task Follow_needs_the_Ptz_permission_on_the_camera()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);
        BecomeRole(rig.Host, "Viewer", "live,playback,playbackDownload");

        foreach (string path in FollowPosts)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await rig.Client.PostAsJsonAsync(Base + path, new { x = 0.5, y = 0.5 })).StatusCode);
        }

        foreach (string path in FollowGets)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await rig.Client.GetAsync(Base + path)).StatusCode);
        }

        BecomeRole(rig.Host, "Viewer", "live,playback,playbackDownload,ptz");

        // With the permission, the follow's own answer: autotrack is off by default.
        Assert.Equal(HttpStatusCode.Conflict, (await rig.Client.PostAsJsonAsync(Base + "follow", new { x = 0.5, y = 0.5 })).StatusCode);
    }

    [Fact]
    public async Task Follow_with_autotrack_off_answers_why()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);

        async Task<string?> ReasonAsync()
        {
            using HttpResponseMessage response = await rig.Client.PostAsJsonAsync(Base + "follow", new { x = 0.5, y = 0.5 });
            if (response.StatusCode != HttpStatusCode.Conflict)
            {
                return ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            JsonElement body = await JsonAsync(response);
            Assert.Equal("urn:bullseye:problem:autotrack-off", body.GetProperty("type").GetString());
            Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("detail").GetString()));
            return body.GetProperty("reason").GetString();
        }

        string? off = await ReasonAsync();
        await PatchSettingsAsync(rig, new Dictionary<string, object> { ["autotrack.enabled"] = true });
        string? noDetection = await ReasonAsync();
        await PatchSettingsAsync(rig, new Dictionary<string, object> { ["detection.enabled"] = true });
        string? ready = await ReasonAsync();

        Assert.Equal("autotrack_off", off);
        Assert.Equal("detection_off", noDetection);
        // Everything allows it: the follow goes to the camera's analysis, which does not answer here, so the box says it can't follow now.
        Assert.Equal("503", ready);
    }

    [Fact]
    public async Task A_camera_without_a_ptz_cannot_follow_and_a_bad_point_is_refused()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull, withDeviceService: false);
        await PatchSettingsAsync(rig, new Dictionary<string, object> { ["autotrack.enabled"] = true, ["detection.enabled"] = true });

        JsonElement noPtz = await PostAsync(rig, "follow", new { x = 0.5, y = 0.5 }, HttpStatusCode.Conflict);
        JsonElement outside = await PostAsync(rig, "follow", new { x = 1.5, y = -0.1 }, HttpStatusCode.UnprocessableEntity);
        using HttpResponseMessage missing = await rig.Client.PostAsJsonAsync("api/v1/devices/nope/ptz/follow", new { x = 0.5, y = 0.5 });

        Assert.Equal("no_ptz", noPtz.GetProperty("reason").GetString());
        Assert.Equal(["x", "y"], outside.GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("path").GetString()));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task With_nothing_followed_stop_is_done_the_state_is_idle_and_the_stream_is_a_socket()
    {
        await using Rig rig = await RigAsync(SimulatedCamera.PtzFull);

        using HttpResponseMessage stop = await rig.Client.PostAsync(Base + "follow/stop", null);
        JsonElement state = await JsonAsync(await rig.Client.GetAsync(Base + "follow"));
        using HttpResponseMessage stream = await rig.Client.GetAsync(Base + "follow/stream");
        using HttpResponseMessage missing = await rig.Client.GetAsync("api/v1/devices/nope/ptz/follow");

        Assert.Equal(HttpStatusCode.NoContent, stop.StatusCode);
        Assert.Equal("idle", state.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, state.GetProperty("trackId").ValueKind);
        Assert.Equal(HttpStatusCode.BadRequest, stream.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }
}
