using System.Diagnostics;
using System.Text.Json;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Click to move on a slow camera: a camera that takes a move seconds late, whose position never changes and whose frame
/// clock drifts from the box's. A click answers in its budget, never 504; a move is judged once it landed, and a slow answer alone is no verdict; a pulse taken
/// late is still stopped; a picture is judged fresh by newer frames.
/// </summary>
public partial class PtzApiTests
{
    /// <summary>The fast options with a short send bound, a short picture wait and a click budget of <paramref name="budget"/> (the chain's bounds run on real time).</summary>
    private static PtzOptions SlowCameraOptions(TimeSpan budget, TimeSpan? callLimit = null) => new()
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
        SendTimeout = TimeSpan.FromMilliseconds(300),
        PictureLimit = TimeSpan.FromSeconds(1),
        ClickBudget = budget,
        CallLimit = callLimit ?? TimeSpan.FromSeconds(9),
    };

    /// <summary>
    /// The fence camera: one step listed (no field-of-view space, no absolute counted), a position that never changes, a step it does not turn on, and moves
    /// that land <paramref name="late"/>.
    /// </summary>
    private static SimulatedPtz Fence(TimeSpan late) => new() { FovTranslation = false, IgnoresRelativeMove = true, FrozenPosition = true, MoveReplyDelay = late, MovesLandLate = true };

    private static readonly PtzCapabilities PictureOnly = new() { CanMove = true, CanReportPosition = false };

    private static async Task<(JsonElement Answer, TimeSpan Took)> TimedClickAsync(StepRig rig)
    {
        var clock = Stopwatch.StartNew();
        JsonElement answer = await ClickAsync(rig);
        return (answer, clock.Elapsed);
    }

    private static PtzStepsRecord? Steps(StepRig rig) => rig.Host.Services.GetRequiredService<PtzStore>().Capabilities("gate")?.Steps;

    private static async Task UntilStillAsync(StepRig rig, TimeSpan within)
    {
        var clock = Stopwatch.StartNew();
        while (rig.Responder.PtzMoving && clock.Elapsed < within)
        {
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task A_camera_that_takes_its_steps_late_is_judged_once_they_landed_and_later_clicks_reach_the_pulses()
    {
        await using StepRig rig = await StepRigAsync(Fence(TimeSpan.FromSeconds(1)), picture: true, tested: PictureOnly, options: SlowCameraOptions(TimeSpan.FromSeconds(5)));

        (JsonElement first, TimeSpan firstTook) = await TimedClickAsync(rig);
        PtzStepsRecord? afterFirst = Steps(rig);
        await ClickAsync(rig);
        PtzStepsRecord? afterSecond = Steps(rig);
        await ClickAsync(rig);
        rig.Forget();
        JsonElement last = await ClickAsync(rig);
        JsonElement caps = await CapsAsync(rig);

        // Answered in its budget, never a 504 (ClickAsync wants a 200); the step seen not to turn once it landed is missed once, then ignored.
        Assert.True(firstTook < TimeSpan.FromSeconds(6), $"the first click took {firstTook}");
        Assert.False(first.GetProperty("verified").GetBoolean());
        Assert.Equal(1, afterFirst?.StepsMissed);
        Assert.Equal(PtzStepVerdict.Ignored, afterSecond?.Steps);
        Assert.Equal("pulse", last.GetProperty("method").GetString());
        Assert.Equal(0, rig.Count("RelativeMove"));
        Assert.Equal("works", caps.GetProperty("steps").GetProperty("pulses").GetString());
        Assert.Equal("pulses", caps.GetProperty("steps").GetProperty("route").GetString());
    }

    [Fact]
    public async Task A_step_unanswered_and_not_seen_to_turn_when_the_budget_ends_is_a_miss_with_nothing_pulsed_on_top()
    {
        await using StepRig rig = await StepRigAsync(Fence(TimeSpan.FromSeconds(8)), picture: true, tested: PictureOnly, options: SlowCameraOptions(TimeSpan.FromSeconds(3)));

        (JsonElement first, TimeSpan took) = await TimedClickAsync(rig);

        // The picture is evidence from the send on (2026-11-16, the fence after PR 328): not seen to turn, it counts once the click ends. The step may still
        // land, so nothing is pulsed on top of it in this click.
        Assert.True(took < TimeSpan.FromSeconds(5), $"the click took {took}");
        Assert.True(first.GetProperty("ok").GetBoolean());
        Assert.False(first.GetProperty("verified").GetBoolean());
        Assert.Equal(1, Steps(rig)?.StepsMissed);
        Assert.Equal(0, rig.Count("ContinuousMove"));
    }

    /// <summary>The fence camera as the box saw it after PR 328: RelativeMove taken and never answered nor turned; ContinuousMove turns it at once.</summary>
    private static readonly SimulatedPtz Unanswering = new() { FovTranslation = false, IgnoresRelativeMove = true, NeverAnswersRelativeMove = true, FrozenPosition = true };

    [Fact]
    public async Task A_camera_that_never_answers_its_step_is_turned_by_a_pulse_by_the_second_click_and_its_steps_are_ignored()
    {
        await using StepRig rig = await StepRigAsync(Unanswering, picture: true, tested: PictureOnly, options: SlowCameraOptions(TimeSpan.FromSeconds(5), callLimit: TimeSpan.FromSeconds(1)));
        SimulatedPosition start = rig.Responder.PtzHead!.Value;

        await ClickAsync(rig);
        int stepsAfterFirst = rig.Count("RelativeMove");
        JsonElement second = await ClickAsync(rig);
        JsonElement caps = await CapsAsync(rig);

        Assert.True(rig.Responder.PtzHead!.Value.Pan > start.Pan + 0.01, "no pulse turned the camera");
        Assert.True(rig.Count("ContinuousMove") >= 1);
        Assert.Equal("pulse", second.GetProperty("method").GetString());
        Assert.Equal(PtzStepVerdict.Ignored, Steps(rig)?.Steps);
        Assert.Equal("works", caps.GetProperty("steps").GetProperty("pulses").GetString());

        // One step a click, each sent only once the one before was over: never a second on top.
        Assert.Equal(1, stepsAfterFirst);
        Assert.Equal(2, rig.Count("RelativeMove"));
        Assert.Equal(2, rig.Responder.HeldMoves);
    }

    [Fact]
    public async Task Impatient_clicks_on_a_slow_camera_that_turns_never_make_its_steps_ignored()
    {
        // Steps land three seconds late; the picture has given up on each before that, and a newer click takes over while it waits for the landing.
        await using StepRig rig = await StepRigAsync(
            new SimulatedPtz { FrozenPosition = true, MoveReplyDelay = TimeSpan.FromSeconds(3), MovesLandLate = true, MoveTime = TimeSpan.FromMilliseconds(400) },
            picture: true,
            tested: PictureOnly,
            options: SlowCameraOptions(TimeSpan.FromSeconds(8)) is var slow ? new PtzOptions
            {
                MinInterval = slow.MinInterval, MinMove = slow.MinMove, DirectionGap = slow.DirectionGap, HeldCameraTimeout = slow.HeldCameraTimeout, HeldRefresh = slow.HeldRefresh,
                VerifyPoll = slow.VerifyPoll, Nudge = slow.Nudge, VerifyAttempts = slow.VerifyAttempts, IdleHomeTimer = false, ReadInterval = slow.ReadInterval,
                SessionIdle = slow.SessionIdle, SendTimeout = slow.SendTimeout, ClickBudget = slow.ClickBudget, PictureLimit = TimeSpan.FromMilliseconds(500),
            } : null);

        var clicks = new List<Task<JsonElement>>();
        for (int click = 1; click <= 3; click++)
        {
            clicks.Add(ClickAsync(rig));
            for (int i = 0; i < 800 && rig.Count("RelativeMove") < click; i++)
            {
                await Task.Delay(10);
            }

            if (click < 3)
            {
                await Task.Delay(1500);
            }
        }

        await Task.WhenAll(clicks);

        Assert.NotEqual(PtzStepVerdict.Ignored, Steps(rig)?.Steps ?? PtzStepVerdict.Unknown);
        Assert.Equal(0, rig.Count("ContinuousMove"));
        Assert.Equal(PtzStepVerdict.Works, Steps(rig)?.Steps);
    }

    [Fact]
    public async Task A_step_answered_late_that_turns_the_camera_still_works()
    {
        await using StepRig rig = await StepRigAsync(
            new SimulatedPtz { FrozenPosition = true, MoveReplyDelay = TimeSpan.FromSeconds(1.5), MovesLandLate = true },
            picture: true,
            tested: PictureOnly,
            options: SlowCameraOptions(TimeSpan.FromSeconds(6)));

        JsonElement first = await ClickAsync(rig);

        Assert.Equal("fov", first.GetProperty("method").GetString());
        Assert.Equal(1, rig.Count("RelativeMove"));
        Assert.Equal(0, rig.Count("ContinuousMove"));
        Assert.Equal(PtzStepVerdict.Works, Steps(rig)?.Steps);
    }

    [Fact]
    public async Task A_click_while_an_earlier_step_has_not_landed_waits_for_it_and_never_sends_a_second_step_on_top()
    {
        await using StepRig rig = await StepRigAsync(Fence(TimeSpan.FromSeconds(8)), picture: true, tested: PictureOnly, options: SlowCameraOptions(TimeSpan.FromSeconds(1.5)));
        await ClickAsync(rig);

        // The first step lands eight seconds after it was sent: the next click waits its budget for it, then says the camera is still moving.
        JsonElement refused = await ClickAsync(rig, expected: System.Net.HttpStatusCode.Conflict);

        Assert.Equal("The camera is still moving", refused.GetProperty("title").GetString());
        Assert.Equal(1, rig.Count("RelativeMove"));
    }

    [Fact]
    public async Task A_click_after_an_earlier_step_landed_late_sends_its_own_once_that_one_landed()
    {
        await using StepRig rig = await StepRigAsync(Fence(TimeSpan.FromSeconds(1.5)), picture: true, tested: PictureOnly, options: SlowCameraOptions(TimeSpan.FromSeconds(1)));
        await ClickAsync(rig);
        Task<JsonElement> second = ClickAsync(rig);
        int landedWhenSent = -1;
        for (int i = 0; i < 300 && !second.IsCompleted; i++)
        {
            if (landedWhenSent < 0 && rig.Count("RelativeMove") == 2)
            {
                landedWhenSent = rig.Responder.LateMovesLanded;
            }

            await Task.Delay(10);
        }

        await second;

        Assert.Equal(2, rig.Count("RelativeMove"));
        Assert.True(landedWhenSent >= 1, "the second step went out before the first one landed");
    }

    [Fact]
    public async Task A_step_answered_late_that_nothing_can_check_is_no_miss()
    {
        // No picture and a position that never changes: nothing can tell whether it turned, however late it answered.
        await using StepRig rig = await StepRigAsync(Fence(TimeSpan.FromSeconds(1)), tested: PictureOnly, options: SlowCameraOptions(TimeSpan.FromSeconds(5)));

        JsonElement first = await ClickAsync(rig);
        await ClickAsync(rig);

        Assert.Equal("proportional", first.GetProperty("method").GetString());
        Assert.Equal(0, Steps(rig)?.StepsMissed ?? 0);
        Assert.Equal(PtzStepVerdict.Unknown, Steps(rig)?.Steps ?? PtzStepVerdict.Unknown);
        Assert.Equal(0, rig.Count("ContinuousMove"));
    }

    [Fact]
    public async Task A_step_that_lands_late_is_credited_to_itself_and_not_to_a_retry()
    {
        // Its position is read for 0.6 s, well before the step lands at 1.5 s: a retry sent then would be credited with the first step's turn.
        await using StepRig rig = await StepRigAsync(
            new SimulatedPtz { MoveReplyDelay = TimeSpan.FromSeconds(1.5), MovesLandLate = true },
            tested: Reports,
            options: SlowCameraOptions(TimeSpan.FromSeconds(6)));

        JsonElement first = await ClickAsync(rig);

        Assert.Equal("fov", first.GetProperty("method").GetString());
        Assert.Equal(1, rig.Count("RelativeMove"));
        Assert.Equal(PtzStepVerdict.Works, Steps(rig)?.Steps);
        Assert.Equal(PtzStepKind.Fov, Steps(rig)?.WorkingStep);
    }

    [Fact]
    public async Task A_pulse_the_camera_takes_late_is_stopped_after_it_landed()
    {
        // Continuous moves only, taken a second late, and a camera that never ends one by itself: a stop sent before the pulse landed would leave it turning.
        await using StepRig rig = await StepRigAsync(
            new SimulatedPtz { NoRelativeMove = true, SupportsAbsolute = false, MoveReplyDelay = TimeSpan.FromSeconds(1), MovesLandLate = true, IgnoresMoveTimeout = true },
            options: SlowCameraOptions(TimeSpan.FromSeconds(5)));

        JsonElement first = await ClickAsync(rig);
        await UntilStillAsync(rig, TimeSpan.FromSeconds(3));

        Assert.Equal("pulse", first.GetProperty("method").GetString());
        Assert.Equal(1, rig.Responder.LateMovesLanded);
        Assert.False(rig.Responder.PtzMoving, "the camera was left turning");
    }

    [Fact]
    public async Task A_pulse_still_unanswered_when_the_budget_ends_is_stopped_by_the_camera_loop_once_it_lands()
    {
        await using StepRig rig = await StepRigAsync(
            new SimulatedPtz { NoRelativeMove = true, SupportsAbsolute = false, MoveReplyDelay = TimeSpan.FromSeconds(1.5), MovesLandLate = true, IgnoresMoveTimeout = true },
            options: SlowCameraOptions(TimeSpan.FromSeconds(0.8)));

        JsonElement first = await ClickAsync(rig);
        int landedWhenAnswered = rig.Responder.LateMovesLanded;
        for (int i = 0; i < 150 && rig.Responder.LateMovesLanded == 0; i++)
        {
            await Task.Delay(20);
        }

        await UntilStillAsync(rig, TimeSpan.FromSeconds(3));

        Assert.True(first.GetProperty("ok").GetBoolean());
        Assert.Equal(0, landedWhenAnswered);
        Assert.Equal(1, rig.Responder.LateMovesLanded);
        Assert.False(rig.Responder.PtzMoving, "the camera was left turning");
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
    public async Task A_click_cut_by_its_budget_after_its_step_landed_counts_as_a_miss_and_answers_honestly()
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
    public void A_camera_call_an_opening_and_a_click_fit_inside_their_limits()
    {
        var options = new PtzOptions();

        // A single call is under a script; an opening (a clock read, a login and the node) has longer, and a click's budget counts its opening too.
        Assert.True(options.CallLimit < options.ScriptLimit, "a camera call outlasts a script");
        Assert.True(options.OpenLimit > options.CallLimit);
        Assert.True(options.ClickBudget + options.StopSendTimeout < options.ClickScriptLimit, "a click's chain and its last stop outlast its script");
        Assert.True(options.OpenLimit <= options.ClickBudget, "a click's opening outlasts its budget");
        Assert.True(options.SendTimeout < options.ClickBudget);

        // The lease is renewed while a click runs, often enough for autotrack's short one.
        Assert.True(PtzService.LeaseRenewal(PtzLeases.AutotrackTimeToLive) * 2 < PtzLeases.AutotrackTimeToLive);
        Assert.True(PtzService.LeaseRenewal(PtzLeases.ManualTimeToLive) * 2 < PtzLeases.ManualTimeToLive);
    }

    [Fact]
    public async Task A_click_that_outlasts_the_manual_lease_keeps_it()
    {
        await using StepRig rig = await StepRigAsync(Fence(TimeSpan.FromSeconds(1)), picture: true, tested: PictureOnly, options: SlowCameraOptions(TimeSpan.FromSeconds(5), callLimit: TimeSpan.FromMinutes(1)));

        // The host clock jumps past the lease here; a camera call bounded on it would run out with it, which a real one, on real time, would not.
        Task<JsonElement> clicking = ClickAsync(rig);
        for (int i = 0; i < 200 && rig.Count("RelativeMove") == 0; i++)
        {
            await Task.Delay(10);
        }

        // The lease runs on the host's clock: past its life in small steps while the click waits for its step to land.
        for (int i = 0; i < 16; i++)
        {
            rig.Host.Time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(20);
        }

        PtzLease? held = rig.Host.Services.GetRequiredService<PtzLeases>().Current("gate");
        await clicking;

        Assert.NotNull(held);
    }
}
