using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Click to move on a slow camera: a camera that holds a step's answer for seconds, whose position never changes and whose
/// frame clock drifts from the box's. A click answers in its budget, never 504; a chain cut short still counts; a picture is judged fresh by newer frames.
/// </summary>
public partial class PtzApiTests
{
    /// <summary>The fast options with a short send bound and a click budget of <paramref name="budget"/> (the chain's own bounds run on real time).</summary>
    private static PtzOptions SlowCameraOptions(TimeSpan budget, TimeSpan? send = null) => new()
    {
        MinInterval = TimeSpan.Zero,
        MinMove = TimeSpan.Zero,
        DirectionGap = TimeSpan.Zero,
        HeldCameraTimeout = TimeSpan.Zero,
        HeldRefresh = TimeSpan.Zero,
        VerifyPoll = TimeSpan.FromMilliseconds(15),
        Nudge = TimeSpan.FromMilliseconds(200),
        VerifyAttempts = 40,
        IdleHomeTimer = false,
        ReadInterval = TimeSpan.Zero,
        SessionIdle = TimeSpan.FromSeconds(5),
        SendTimeout = send ?? TimeSpan.FromMilliseconds(300),
        ClickBudget = budget,
    };

    /// <summary>The fence camera: one step listed (no field-of-view space, no absolute counted), a position that never changes, a step it does not turn on.</summary>
    private static readonly SimulatedPtz Fence = new() { FovTranslation = false, IgnoresRelativeMove = true, FrozenPosition = true, MoveReplyDelay = TimeSpan.FromSeconds(8) };

    private static readonly PtzCapabilities PictureOnly = new() { CanMove = true, CanReportPosition = false };

    private static async Task<(JsonElement Answer, TimeSpan Took)> TimedClickAsync(StepRig rig)
    {
        var clock = Stopwatch.StartNew();
        JsonElement answer = await ClickAsync(rig);
        return (answer, clock.Elapsed);
    }

    private static PtzStepsRecord? Steps(StepRig rig) => rig.Host.Services.GetRequiredService<PtzStore>().Capabilities("gate")?.Steps;

    [Fact]
    public async Task A_camera_that_holds_its_step_answer_gets_a_quick_honest_answer_and_later_clicks_reach_the_pulses()
    {
        await using StepRig rig = await StepRigAsync(Fence, picture: true, tested: PictureOnly, options: SlowCameraOptions(TimeSpan.FromSeconds(3.5)));

        (JsonElement first, TimeSpan firstTook) = await TimedClickAsync(rig);
        PtzStepsRecord? afterFirst = Steps(rig);
        (JsonElement second, TimeSpan secondTook) = await TimedClickAsync(rig);
        PtzStepsRecord? afterSecond = Steps(rig);
        rig.Forget();
        (JsonElement third, TimeSpan thirdTook) = await TimedClickAsync(rig);
        JsonElement caps = await CapsAsync(rig);

        // Never the eight seconds the camera holds its answer for, and never a 504 (ClickAsync wants a 200).
        Assert.True(firstTook < TimeSpan.FromSeconds(6), $"the first click took {firstTook}");
        Assert.True(secondTook < TimeSpan.FromSeconds(6), $"the second click took {secondTook}");
        Assert.True(thirdTook < TimeSpan.FromSeconds(6), $"the third click took {thirdTook}");
        Assert.False(first.GetProperty("verified").GetBoolean());
        Assert.Equal(1, afterFirst?.StepsMissed);
        Assert.Equal(PtzStepVerdict.Ignored, afterSecond?.Steps);

        // The second miss confirms it, and what is left of the click goes to a pulse (its send held too, and given up on).
        Assert.Equal("pulse", second.GetProperty("method").GetString());
        Assert.False(second.GetProperty("verified").GetBoolean());
        Assert.Equal("pulse", third.GetProperty("method").GetString());
        Assert.Equal(0, rig.Count("RelativeMove"));
        Assert.Equal(1, rig.Count("ContinuousMove"));
        Assert.Equal("works", caps.GetProperty("steps").GetProperty("pulses").GetString());
        Assert.Equal("pulses", caps.GetProperty("steps").GetProperty("route").GetString());
    }

    [Fact]
    public async Task Pulses_that_turn_a_camera_whose_frame_clock_is_five_seconds_behind_are_judged_as_turning()
    {
        await using StepRig rig = await StepRigAsync(new SimulatedPtz { IgnoresRelativeMove = true, FrozenPosition = true }, tested: PictureOnly);
        rig.Ai.Picture = _ => Scene(rig.Responder.PtzHead ?? default) with { At = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(5) };

        JsonElement first = await ClickAsync(rig);
        JsonElement steps = (await CapsAsync(rig)).GetProperty("steps");

        Assert.Equal("pulse", first.GetProperty("method").GetString());
        Assert.Equal("ignored", steps.GetProperty("steps").GetString());
        Assert.Equal("works", steps.GetProperty("pulses").GetString());
        Assert.Equal("picture", steps.GetProperty("seenBy").GetString());
    }

    [Fact]
    public async Task A_step_that_turns_a_camera_whose_frame_clock_runs_ahead_is_still_seen_to_turn()
    {
        // A guard: ahead by a minute, the frames are still judged by their own order, and the step is seen to turn.
        await using StepRig rig = await StepRigAsync(new SimulatedPtz { FrozenPosition = true }, tested: PictureOnly);
        rig.Ai.Picture = _ => Scene(rig.Responder.PtzHead ?? default) with { At = DateTimeOffset.UtcNow + TimeSpan.FromMinutes(1) };

        JsonElement first = await ClickAsync(rig);
        JsonElement steps = (await CapsAsync(rig)).GetProperty("steps");

        Assert.Equal("fov", first.GetProperty("method").GetString());
        Assert.Equal("works", steps.GetProperty("steps").GetString());
    }

    [Fact]
    public async Task A_click_cut_by_its_budget_counts_as_a_miss_and_answers_honestly()
    {
        // A position that holds still is read for 40 polls: far longer than this budget.
        await using StepRig rig = await StepRigAsync(new SimulatedPtz { IgnoresRelativeMove = true }, tested: Reports, options: SlowCameraOptions(TimeSpan.FromMilliseconds(250)));

        JsonElement first = await ClickAsync(rig);
        PtzStepsRecord? afterFirst = Steps(rig);
        JsonElement second = await ClickAsync(rig);

        Assert.True(first.GetProperty("ok").GetBoolean());
        Assert.False(first.GetProperty("verified").GetBoolean());
        Assert.Equal(1, afterFirst?.StepsMissed);
        Assert.False(second.GetProperty("verified").GetBoolean());
        Assert.Equal(PtzStepVerdict.Ignored, Steps(rig)?.Steps);
    }

    [Fact]
    public void A_camera_call_and_a_click_fit_inside_their_limits()
    {
        var options = new PtzOptions();

        Assert.True(options.CallLimit < options.ScriptLimit, "a camera call outlasts a script");
        Assert.True(options.ClickBudget + options.StopSendTimeout < options.ClickScriptLimit, "a click's chain and its last stop outlast its script");
        Assert.True(options.ClickScriptLimit < PtzLeases.ManualTimeToLive, "a click outlasts the lease it moves under");
        Assert.True(options.SendTimeout < options.ClickBudget);
    }
}
