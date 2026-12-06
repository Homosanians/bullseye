using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// A camera that can't say where it points and whose own home did not pass the test: Bullseye has no home for it and does not follow with it. It
/// goes home by itself, as set up in the camera's own app. Presets and manual moves stay; a move Bullseye sent leaves its position unknown, its zones
/// paused, until a person says it is home. A camera that reports where it points, or whose home works, is as before.
/// </summary>
public partial class PtzApiTests
{
    /// <summary>Steps only, nothing read back, no home of its own.</summary>
    private static readonly SimulatedPtz NoHomeSteps = new() { RelativeOnly = true, ReportsPosition = false, HomeClaimed = false, MoveTime = TimeSpan.FromMilliseconds(1) };

    /// <summary>Its test's verdict: it moves and saves presets; no position, no home.</summary>
    private static readonly PtzCapabilities NoWayHomeTested = new() { CanMove = true, CanSavePreset = true, Node = new PtzNodeFacts { RelativePanTilt = true, RelativeFov = true } };

    private static readonly string[] HeadMoves = ["RelativeMove", "AbsoluteMove", "ContinuousMove", "GotoPreset", "GotoHomePosition"];

    private static async Task<StepRig> NoWayHomeRigAsync() => await StepRigAsync(NoHomeSteps, tested: NoWayHomeTested);

    private static int HeadMovesSent(StepRig rig) => HeadMoves.Sum(rig.Count);

    /// <summary>A person's tap, and their lease let go: only Bullseye itself would move the camera from here.</summary>
    private static async Task TappedAsync(StepRig rig)
    {
        PtzHolder person = PtzHolder.Session("alice");
        await rig.Host.Services.GetRequiredService<PtzService>().NudgeAsync("gate", person, 1, 0, 0, CancellationToken.None);
        rig.Host.Services.GetRequiredService<PtzLeases>().Release("gate", person);
    }

    [Fact]
    public async Task A_camera_with_no_way_home_is_offered_no_home_and_no_follow_and_keeps_its_presets_and_moves()
    {
        await using StepRig rig = await NoWayHomeRigAsync();

        JsonElement caps = await CapsAsync(rig);
        JsonElement offer = caps.GetProperty("offer");

        Assert.True(caps.GetProperty("noWayHome").GetBoolean());
        Assert.False(caps.TryGetProperty("autotrackExperimental", out _));
        foreach (string gone in new[] { "goHome", "setHome", "follow", "followZoom" })
        {
            Assert.False(offer.GetProperty(gone).GetBoolean(), gone);
        }

        foreach (string kept in new[] { "presets", "savePreset", "nudge", "center" })
        {
            Assert.True(offer.GetProperty(kept).GetBoolean(), kept);
        }
    }

    [Fact]
    public async Task Go_home_and_set_home_are_refused_and_send_the_camera_nothing()
    {
        await using StepRig rig = await NoWayHomeRigAsync();
        await TappedAsync(rig);
        rig.Forget();

        using HttpResponseMessage home = await rig.Client.PostAsync("api/v1/devices/gate/ptz/home/go", null);
        using HttpResponseMessage set = await rig.Client.PostAsync("api/v1/devices/gate/ptz/home/set", null);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, home.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, set.StatusCode);
        Assert.Equal(0, HeadMovesSent(rig));
    }

    [Fact]
    public async Task The_move_home_after_idle_time_sends_the_camera_nothing()
    {
        await using StepRig rig = await NoWayHomeRigAsync();
        await TappedAsync(rig);
        rig.Forget();

        PtzActionResult? returned = await rig.Host.Services.GetRequiredService<PtzService>().ReturnHomeAsync("gate", CancellationToken.None);

        Assert.Null(returned);
        Assert.Equal(0, HeadMovesSent(rig));
    }

    [Fact]
    public async Task A_move_Bullseye_sent_leaves_the_position_unknown_until_Camera_is_home()
    {
        await using StepRig rig = await NoWayHomeRigAsync();
        bool before = (await CapsAsync(rig)).GetProperty("positionUnknown").GetBoolean();

        await TappedAsync(rig);
        bool after = (await CapsAsync(rig)).GetProperty("positionUnknown").GetBoolean();
        using HttpResponseMessage confirmed = await rig.Client.PostAsync("api/v1/devices/gate/ptz/home/confirm", null);

        Assert.False(before);
        Assert.True(after);
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        Assert.False((await CapsAsync(rig)).GetProperty("positionUnknown").GetBoolean());
    }

    [Fact]
    public async Task Presets_are_saved_and_gone_to_as_before()
    {
        await using StepRig rig = await NoWayHomeRigAsync();
        PtzService service = rig.Host.Services.GetRequiredService<PtzService>();
        PtzHolder person = PtzHolder.Session("alice");

        PtzActionResult saved = await service.SavePresetAsync("gate", person, "Gate", null, CancellationToken.None);
        rig.Forget();
        PtzActionResult went = await service.GoToPresetAsync("gate", person, saved.Preset!.Key, CancellationToken.None);

        Assert.True(saved.Ok);
        Assert.True(went.Ok);
        Assert.Equal(1, rig.Count("GotoPreset"));
    }

    [Fact]
    public async Task Pick_a_target_is_refused_even_with_autotrack_left_on_for_the_camera()
    {
        await using StepRig rig = await NoWayHomeRigAsync();

        // A switch the old experimental autotrack left on, on the camera's own layer: it counts for nothing now.
        rig.Host.Services.GetRequiredService<SettingsStore>().UpdateCamera("gate", new Dictionary<string, JsonElement>
        {
            ["autotrack.enabled"] = JsonSerializer.SerializeToElement(true),
            ["detection.enabled"] = JsonSerializer.SerializeToElement(true),
        });
        rig.Forget();
        using HttpResponseMessage follow = await rig.Client.PostAsJsonAsync("api/v1/devices/gate/ptz/follow", new { x = 0.5, y = 0.5 });
        JsonElement refused = await JsonAsync(follow);

        Assert.Equal(HttpStatusCode.Conflict, follow.StatusCode);
        Assert.Equal("no_way_home", refused.GetProperty("reason").GetString());
        Assert.Equal(0, HeadMovesSent(rig));
    }

    [Fact]
    public async Task A_filter_can_not_follow_with_it_and_says_why()
    {
        await using StepRig rig = await NoWayHomeRigAsync();
        rig.Host.Services.GetRequiredService<SettingsStore>().UpdateCamera("gate", new Dictionary<string, JsonElement>
        {
            ["autotrack.enabled"] = JsonSerializer.SerializeToElement(true),
            ["detection.enabled"] = JsonSerializer.SerializeToElement(true),
        });
        IServiceProvider services = rig.Host.Services;

        IResult? refused = Bullseye.Control.Host.Api.FiltersApi.CameraMayNotFollow(
            "gate", services.GetRequiredService<CameraStore>(), services.GetRequiredService<SettingsStore>(), services.GetRequiredService<PtzStore>(), services.GetRequiredService<PtzService>());

        Assert.NotNull(refused);
        HttpContext context = new DefaultHttpContext { RequestServices = services };
        context.Response.Body = new MemoryStream();
        await refused.ExecuteAsync(context);
        context.Response.Body.Position = 0;
        string body = await new StreamReader(context.Response.Body).ReadToEndAsync();
        Assert.Contains("its own home did not pass the PTZ test, so it can't follow", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_camera_with_a_working_home_still_goes_to_it_and_follows()
    {
        await using StepRig rig = await StepRigAsync(new SimulatedPtz { RelativeOnly = true, MoveTime = TimeSpan.FromMilliseconds(1) }, tested: Reports with { HomeWorks = true, CanAbsolute = true, Node = NoWayHomeTested.Node });
        PtzService service = rig.Host.Services.GetRequiredService<PtzService>();
        PtzHolder person = PtzHolder.Session("alice");
        await service.NudgeAsync("gate", person, 1, 0, 0, CancellationToken.None);
        rig.Forget();

        await service.GoHomeAsync("gate", person, PtzLeases.ManualPriority, CancellationToken.None);
        JsonElement caps = await CapsAsync(rig);

        Assert.Equal(1, rig.Count("GotoHomePosition"));
        Assert.Equal(0, rig.Count("RelativeMove"));
        Assert.False(caps.GetProperty("positionUnknown").GetBoolean());
        Assert.False(caps.GetProperty("noWayHome").GetBoolean());
        Assert.True(caps.GetProperty("offer").GetProperty("goHome").GetBoolean());
        Assert.True(caps.GetProperty("offer").GetProperty("follow").GetBoolean());
    }

    [Fact]
    public async Task A_camera_that_reports_where_it_points_with_no_home_of_its_own_is_as_before()
    {
        await using StepRig rig = await StepRigAsync(new SimulatedPtz { RelativeOnly = true, HomeClaimed = false, MoveTime = TimeSpan.FromMilliseconds(1) }, tested: Reports with { Node = NoWayHomeTested.Node });
        await TappedAsync(rig);

        JsonElement caps = await CapsAsync(rig);

        Assert.False(caps.GetProperty("noWayHome").GetBoolean());
        Assert.False(caps.GetProperty("positionUnknown").GetBoolean());
        Assert.True(caps.GetProperty("offer").GetProperty("follow").GetBoolean());
    }
}
