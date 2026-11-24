using System.Net;
using System.Net.Http.Json;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Autotrack;
using Bullseye.Control.Host.HomeAway;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;
using static Bullseye.Tests.Unit.ControlHost.AutotrackServiceTests;

namespace Bullseye.Tests.Unit.Autotrack;

/// <summary>
/// Automatic autotrack per mode (modes plan, Task 4): Home off and Away on, through the mode layer of <c>autotrack.enabled</c>. Only automatic follows (a
/// filter's, Everything's) read it; a person's "Pick a target" follows in every mode (O1). A switch that turns it off ends an automatic follow at once and
/// brings the camera back to its return point, as a follow that ends by itself does; a camera whose position is unknown is sent no move.
/// </summary>
public sealed class AutotrackModeTests
{
    /// <summary>The moves that turn the camera; a Stop is not one of them.</summary>
    private static readonly string[] Moves = ["GotoPreset", "GotoHomePosition", "RelativeMove", "AbsoluteMove", "ContinuousMove"];

    private static readonly ModeActor Anna = new(ModeActor.User, "user-anna", "Anna");

    private static async Task<Rig> ModesAsync(SimulatedPtz? ptz = null, PtzCapabilities? capabilities = null)
    {
        Rig rig = await RigAsync(ptz, capabilities: capabilities);
        ModeStore modes = rig.Host.Services.GetRequiredService<ModeStore>();
        modes.SaveLayer(BuiltInModes.Home, new SettingsLayer { AutotrackEnabled = false });
        modes.SaveLayer(BuiltInModes.Away, new SettingsLayer { AutotrackEnabled = true });
        return rig;
    }

    private static ModeClock Clock(Rig rig) => rig.Host.Services.GetRequiredService<ModeClock>();

    private static void Switch(Rig rig, string mode) => Clock(rig).Switch(mode, ManualHold.Indefinite, Anna);

    private static Task<AutotrackRuleStart> AutomaticAsync(Rig rig) =>
        rig.Autotrack.StartRuleAsync("gate", "gate:7", 0.5, 0.5, AutotrackStarter.Everything(), CancellationToken.None);

    private static int MovesSent(Rig rig) => Moves.Sum(rig.Count);

    /// <summary>A few of the follow's steps with the target in the middle, so it is neither lost nor moved.</summary>
    private static async Task StepsAsync(Rig rig, int steps = 5)
    {
        for (int i = 0; i < steps; i++)
        {
            rig.Box(0.5, 0.5);
            rig.Host.Time.Advance(AutotrackService.TickEvery);
            await rig.Autotrack.SettledAsync();
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task SwitchOffEndsAutomaticFollow()
    {
        await using Rig rig = await ModesAsync();
        Switch(rig, BuiltInModes.Away);
        Assert.Equal(AutotrackRuleOutcome.Started, (await AutomaticAsync(rig)).Outcome);
        int stops = rig.Count("Stop");

        Switch(rig, BuiltInModes.Home);
        await rig.UntilAsync(() => Ended(rig) is not null && rig.Count("GotoHomePosition") > 0, "the end and the return home", TimeSpan.Zero);

        // Stopped, as Live's Stop is, but no one is looking at the camera: it stops, then goes back to its return point (home, unset).
        Assert.Equal(AutotrackService.Reason(FollowEnd.Stopped), Ended(rig)!.Reason);
        Assert.Null(Ended(rig)!.By);
        Assert.True(rig.Count("Stop") > stops, string.Join(", ", rig.Calls));
        Assert.True(rig.Calls.ToList().LastIndexOf("Stop") < rig.Calls.ToList().LastIndexOf("GotoHomePosition"));
        Assert.Empty(rig.Autotrack.Following);
    }

    [Fact]
    public async Task A_switch_to_home_during_the_pick_stops_the_follow_it_starts()
    {
        await using Rig rig = await ModesAsync();
        Switch(rig, BuiltInModes.Away);

        // The mode changes while the AI host picks: after the start's own check, before the follow's loop is there to hear it.
        Func<FollowRequest, FollowReply> reply = rig.Ai.FollowReply!;
        rig.Ai.FollowAnswer = (request, _) =>
        {
            if (!request.Stop)
            {
                Switch(rig, BuiltInModes.Home);
            }

            return Task.FromResult(reply(request));
        };
        Assert.Equal(AutotrackRuleOutcome.Started, (await AutomaticAsync(rig)).Outcome);

        await rig.UntilAsync(() => Ended(rig) is not null, "the end", TimeSpan.Zero);

        Assert.Equal(AutotrackService.Reason(FollowEnd.Stopped), Ended(rig)!.Reason);
        Assert.Empty(rig.Autotrack.Following);
    }

    [Fact]
    public async Task An_automatic_start_in_home_starts_nothing()
    {
        await using Rig rig = await ModesAsync();

        // Home is the mode on the first run: no schedule and no switch.
        Assert.Equal(AutotrackRuleOutcome.Off, (await AutomaticAsync(rig)).Outcome);
        Assert.Empty(rig.Autotrack.Following);
    }

    [Fact]
    public async Task ManualFollowSurvivesHome()
    {
        await using Rig rig = await ModesAsync();
        Switch(rig, BuiltInModes.Away);
        using (HttpResponseMessage started = await rig.FollowAsync())
        {
            Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        }

        Switch(rig, BuiltInModes.Home);
        await StepsAsync(rig);

        Assert.Null(Ended(rig));
        Assert.Contains("gate", rig.Autotrack.Following);
    }

    [Fact]
    public async Task ClickStartsFollowInHome()
    {
        await using Rig rig = await ModesAsync();

        using HttpResponseMessage started = await rig.FollowAsync();

        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        Assert.Contains("gate", rig.Autotrack.Following);
    }

    [Fact]
    public async Task SwitchOffEndsFollowWithoutMoveWhenPositionUnknown()
    {
        // A camera like Fence: steps only, nothing read back, no home of its own. Autotrack is experimental there, and the rig switches it on on the camera.
        await using Rig rig = await ModesAsync(
            new SimulatedPtz { ReportsPosition = false, HomeClaimed = false },
            new PtzCapabilities { CanMove = true, CanSavePreset = true, CanMoveDiagonally = true, TestedAt = DateTimeOffset.UnixEpoch });
        PtzService ptz = rig.Host.Services.GetRequiredService<PtzService>();
        PtzHolder person = PtzHolder.Session("alice");

        // A preset the box can't undo: the camera's position is unknown.
        PtzActionResult saved = await ptz.SavePresetAsync("gate", person, "Gate", null, CancellationToken.None);
        await ptz.GoToPresetAsync("gate", person, saved.Preset!.Key, CancellationToken.None);
        rig.Leases.Release("gate", person);
        Assert.True(ptz.PositionUnknown("gate"));

        // A return preset: a return would go there, and nothing would count the camera home after it.
        rig.Set(new() { ["autotrack.return_preset"] = saved.Preset.Key });

        Switch(rig, BuiltInModes.Away);
        Assert.Equal(AutotrackRuleOutcome.Started, (await AutomaticAsync(rig)).Outcome);
        await rig.Autotrack.SettledAsync();
        int moves = MovesSent(rig);

        Switch(rig, BuiltInModes.Home);
        await rig.UntilAsync(() => Ended(rig) is not null && rig.Leases.Current("gate") is null, "the end, and the camera let go", TimeSpan.Zero);

        Assert.Equal(AutotrackService.Reason(FollowEnd.Stopped), Ended(rig)!.Reason);
        Assert.Equal(moves, MovesSent(rig));
        Assert.True(ptz.PositionUnknown("gate"));
    }

    [Fact]
    public async Task SwitchOnStartsNothing()
    {
        await using Rig rig = await ModesAsync();
        int moves = MovesSent(rig);

        Switch(rig, BuiltInModes.Away);
        await rig.Autotrack.SettledAsync();

        Assert.Empty(rig.Autotrack.Following);
        Assert.Null(Ended(rig));
        Assert.Equal(moves, MovesSent(rig));
    }

    [Fact]
    public async Task Saving_the_active_modes_value_ends_an_automatic_follow()
    {
        await using Rig rig = await ModesAsync();
        Switch(rig, BuiltInModes.Away);
        Assert.Equal(AutotrackRuleOutcome.Started, (await AutomaticAsync(rig)).Outcome);

        using HttpResponseMessage saved = await rig.Client.PutAsJsonAsync("api/v1/settings/modes/away", new { values = new Dictionary<string, object> { ["autotrack.enabled"] = false } });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        await rig.UntilAsync(() => Ended(rig) is not null, "the end", TimeSpan.Zero);

        Assert.Equal(AutotrackService.Reason(FollowEnd.Stopped), Ended(rig)!.Reason);
    }

    [Fact]
    public async Task Switching_autotrack_off_on_the_camera_leaves_a_persons_follow_where_it_is()
    {
        // The setting itself switched off under a person's follow, as before modes: the camera stays where the person had it, as Stop leaves it.
        await using Rig rig = await ModesAsync();
        using (HttpResponseMessage started = await rig.FollowAsync())
        {
            Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        }

        await rig.Autotrack.SettledAsync();
        int moves = MovesSent(rig);

        rig.Set(new() { ["autotrack.enabled"] = false });
        await rig.UntilAsync(() => Ended(rig) is not null && rig.Leases.Current("gate") is null, "the end", TimeSpan.Zero);

        Assert.Equal(AutotrackService.Reason(FollowEnd.Stopped), Ended(rig)!.Reason);
        Assert.Equal(moves, MovesSent(rig));
    }

    [Fact]
    public async Task Switching_autotrack_off_on_the_camera_brings_an_automatic_follow_back()
    {
        // No mode value: the camera's own off ends Everything's follow, and the camera goes back as after a mode switch, since no one drives it.
        await using Rig rig = await ModesAsync();
        rig.Host.Services.GetRequiredService<ModeStore>().SaveLayer(BuiltInModes.Home, SettingsLayer.Empty);
        Assert.Equal(AutotrackRuleOutcome.Started, (await AutomaticAsync(rig)).Outcome);

        rig.Set(new() { ["autotrack.enabled"] = false });
        await rig.UntilAsync(() => Ended(rig) is not null && rig.Count("GotoHomePosition") > 0, "the end and the return home", TimeSpan.Zero);

        Assert.Equal(AutotrackService.Reason(FollowEnd.Stopped), Ended(rig)!.Reason);
    }
}
