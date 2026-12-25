using System.Diagnostics;
using System.Text.Json;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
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
    private static PtzOptions SlowCameraOptions(TimeSpan budget, TimeSpan? callLimit = null, TimeSpan? silence = null) => new()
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
        StepSilence = silence ?? new PtzOptions().StepSilence,
    };

    /// <summary>
    /// The fence camera: one step listed (no field-of-view space, no absolute counted), a position that never changes, a step it does not turn on, and moves
    /// that land <paramref name="late"/>.
    /// </summary>
    private static SimulatedPtz Fence(TimeSpan late) => new() { FovTranslation = false, IgnoresRelativeMove = true, FrozenPosition = true, MoveReplyDelay = late, MovesLandLate = true };

    private static readonly PtzCapabilities PictureOnly = new() { CanMove = true, CanReportPosition = false };

    private static async Task<(JsonElement Answer, TimeSpan Took)> TimedClickAsync(StepRig rig, double x = 0.8)
    {
        var clock = Stopwatch.StartNew();
        JsonElement answer = await ClickAsync(rig, x: x);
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
        Assert.False(first.GetProperty("seenTurning").GetBoolean());
        Assert.Contains("not seen to move", first.GetProperty("note").GetString(), StringComparison.Ordinal);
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

    /// <summary>The fence camera as the box showed it on 2026-11-18: while its step is open it serves nothing else, until that connection closes.</summary>
    private static readonly SimulatedPtz Silent = Unanswering with { BlocksWhileMoveHeld = true };

    /// <summary>
    /// The silence is long enough for a look at the picture to end within it on a loaded machine (a look is given a second); without one a step has no verdict,
    /// and nothing is pulsed.
    /// </summary>
    private static PtzOptions SilentOptions(TimeSpan? callLimit = null) => SlowCameraOptions(TimeSpan.FromSeconds(12), callLimit, TimeSpan.FromSeconds(2));

    [Fact]
    public async Task A_step_that_blocks_the_camera_is_given_up_on_the_first_click_pulses_the_second_settles_it_and_later_clicks_go_straight_to_pulses()
    {
        await using StepRig rig = await StepRigAsync(Silent, picture: true, tested: PictureOnly, options: SilentOptions(callLimit: TimeSpan.FromSeconds(4)));
        SimulatedPosition start = rig.Responder.PtzHead!.Value;

        (JsonElement first, _) = await TimedClickAsync(rig);
        SimulatedPosition afterFirst = rig.Responder.PtzHead!.Value;
        PtzStepsRecord? once = Steps(rig);
        (JsonElement second, TimeSpan secondTook) = await TimedClickAsync(rig);
        PtzStepsRecord? twice = Steps(rig);
        int stepsSent = rig.Count("RelativeMove");

        // The first click turned the camera, but one silence settles nothing: its step may have landed late, and the turn may have been that step's.
        Assert.Equal("pulse", first.GetProperty("method").GetString());
        Assert.True(first.GetProperty("seenTurning").GetBoolean());
        Assert.True(afterFirst.Pan > start.Pan + 0.01, "the first click did not turn the camera");
        Assert.Equal(1, once?.StepsMissed);
        Assert.Equal(PtzStepVerdict.Unknown, once?.Steps);
        Assert.Equal(PtzStepVerdict.Unknown, once?.Pulses);

        // The second gives its step the whole call limit, as it decides, and settles the steps.
        Assert.Equal("pulse", second.GetProperty("method").GetString());
        Assert.True(secondTook >= TimeSpan.FromSeconds(3.9), $"the second click took {secondTook}");
        Assert.Equal(2, stepsSent);
        Assert.Equal(PtzStepVerdict.Ignored, twice?.Steps);
        Assert.Equal(PtzStepVerdict.Unknown, twice?.Pulses);

        // Once no step can land any more, a turn is the short turn's own.
        await Task.Delay(4100);
        rig.Forget();
        (JsonElement third, TimeSpan took) = await TimedClickAsync(rig, x: 0.2); // Back the other way: two turns right have reached the end of the pan.

        Assert.Equal("pulse", third.GetProperty("method").GetString());
        Assert.Equal(0, rig.Count("RelativeMove"));
        Assert.Equal(1, rig.Count("ContinuousMove"));
        Assert.Equal(PtzStepVerdict.Works, Steps(rig)?.Pulses);
        Assert.True(took < TimeSpan.FromSeconds(3), $"the third click took {took}");
    }

    /// <summary>
    /// Real time for the camera's head, and <paramref name="landings"/> for its timers: a move that lands late (<see cref="SimulatedPtz.MovesLandLate"/>) lands
    /// when the test moves that clock on, whatever the box's real-time bounds did meanwhile.
    /// </summary>
    private sealed class HeldLandings(ManualTimeProvider landings) : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => landings.CreateTimer(callback, state, dueTime, period);
    }

    [Fact]
    public async Task A_working_step_that_lands_after_it_was_given_up_on_is_not_ignored_by_one_click_and_does_not_credit_the_pulse()
    {
        // The step lands only once the click has given up on it and sent its pulse: the order the test is about, which on real time (a 2 s landing against a
        // 0.5 s silence) a loaded machine could turn around. The silence is long enough for a look at the picture to end within it.
        var landings = new ManualTimeProvider(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero));
        await using StepRig rig = await StepRigAsync(
            new SimulatedPtz { FovTranslation = false, FrozenPosition = true, MoveReplyDelay = TimeSpan.FromSeconds(2), MovesLandLate = true },
            picture: true,
            tested: PictureOnly,
            options: SlowCameraOptions(TimeSpan.FromSeconds(12), silence: TimeSpan.FromSeconds(2)),
            cameraClock: new HeldLandings(landings));

        Task<JsonElement> clicking = ClickAsync(rig);
        Task heldBoth = landings.UntilAsync(clock => clock.ActiveTimers >= 2 && rig.Count("ContinuousMove") > 0);
        await Task.WhenAny(clicking, heldBoth).WaitAsync(TimeSpan.FromMinutes(2));
        Assert.False(clicking.IsCompleted, "the click ended before its pulse reached the camera");
        Assert.Equal(1, rig.Count("RelativeMove"));
        landings.Advance(TimeSpan.FromSeconds(2));
        JsonElement answer = await clicking.WaitAsync(TimeSpan.FromMinutes(2));

        Assert.Equal("pulse", answer.GetProperty("method").GetString());
        Assert.True(answer.GetProperty("seenTurning").GetBoolean());
        Assert.NotEqual(PtzStepVerdict.Ignored, Steps(rig)?.Steps);
        Assert.Equal(1, Steps(rig)?.StepsMissed);
        Assert.NotEqual(PtzStepVerdict.Works, Steps(rig)?.Pulses);
    }

    [Fact]
    public async Task A_pulse_the_camera_never_answers_gives_no_verdict_and_cannot_take_click_to_move_away()
    {
        // Its continuous moves are answered later than the call limit, and do nothing: the picture stays, but that says nothing of a pulse never answered.
        await using StepRig rig = await StepRigAsync(
            Silent with { IgnoresContinuousMove = true, MoveReplyDelay = TimeSpan.FromSeconds(8) },
            picture: true,
            tested: PictureOnly,
            options: SilentOptions(callLimit: TimeSpan.FromSeconds(4)));

        JsonElement first = await ClickAsync(rig);
        await ClickAsync(rig);
        JsonElement caps = await CapsAsync(rig);

        Assert.Equal(JsonValueKind.Null, first.GetProperty("seenTurning").ValueKind);
        Assert.Equal(0, Steps(rig)?.PulsesMissed);
        Assert.Equal(PtzStepVerdict.Unknown, Steps(rig)?.Pulses);
        Assert.True(caps.GetProperty("offer").GetProperty("center").GetBoolean());
    }

    [Fact]
    public async Task A_blocking_step_on_a_camera_whose_position_counts_is_given_up_on_without_asking_it_anything_and_a_pulse_turns_it()
    {
        await using StepRig rig = await StepRigAsync(Silent with { FrozenPosition = false }, tested: Reports, options: SilentOptions());
        SimulatedPosition start = rig.Responder.PtzHead!.Value;

        (JsonElement first, TimeSpan took) = await TimedClickAsync(rig);

        // No read waited behind the open step, so no read could fail as a refused login or say anything of it.
        Assert.Equal(0, rig.Responder.CallsBlocked);
        Assert.Equal("pulse", first.GetProperty("method").GetString());
        Assert.True(first.GetProperty("seenTurning").GetBoolean());
        Assert.True(rig.Responder.PtzHead!.Value.Pan > start.Pan + 0.01, "no pulse turned the camera");
        Assert.Equal(1, Steps(rig)?.StepsMissed);
        Assert.Equal("position", Steps(rig)?.SeenBy);
        // Never the whole call limit, nine seconds.
        Assert.True(took < TimeSpan.FromSeconds(8), $"the click took {took}");
    }

    [Fact]
    public async Task A_blocking_step_given_up_on_is_over_before_the_camera_is_asked_where_it_points()
    {
        // Giving a request up closes its connection a moment later, not at once: a read sent in between waits behind the step it is to judge.
        await using StepRig rig = await StepRigAsync(Silent with { FrozenPosition = false, HeldMoveCloses = TimeSpan.FromMilliseconds(200) }, tested: Reports, options: SilentOptions());

        JsonElement first = await ClickAsync(rig);

        Assert.Equal(0, rig.Responder.CallsBlocked);
        Assert.Equal("pulse", first.GetProperty("method").GetString());
        Assert.True(first.GetProperty("seenTurning").GetBoolean());
    }

    [Fact]
    public async Task A_slow_camera_with_a_miss_on_record_gets_the_whole_call_limit_and_keeps_its_steps()
    {
        // The click that could make its steps ignored: its step answers long after the time a first silent step is given.
        await using StepRig rig = await StepRigAsync(
            new SimulatedPtz { FovTranslation = false, FrozenPosition = true, MoveReplyDelay = TimeSpan.FromSeconds(2), MovesLandLate = true },
            picture: true,
            tested: PictureOnly,
            options: SlowCameraOptions(TimeSpan.FromSeconds(7), callLimit: TimeSpan.FromSeconds(4), silence: TimeSpan.FromSeconds(0.5)));
        rig.Host.Services.GetRequiredService<PtzStore>().SaveSteps("gate", new PtzStepsRecord { StepsMissed = 1, SeenBy = "picture" });

        JsonElement first = await ClickAsync(rig);

        Assert.True(first.GetProperty("seenTurning").GetBoolean());
        Assert.Equal(PtzStepVerdict.Works, Steps(rig)?.Steps);
        Assert.Equal(1, rig.Count("RelativeMove"));
        Assert.Equal(0, rig.Count("ContinuousMove"));
    }

    [Fact]
    public async Task A_click_right_after_another_on_a_camera_that_does_not_answer_is_told_to_wait_and_the_first_finishes_on_time()
    {
        await using StepRig rig = await StepRigAsync(Silent, picture: true, tested: PictureOnly, options: SilentOptions());
        var clock = Stopwatch.StartNew();
        Task<JsonElement> first = ClickAsync(rig);
        for (int i = 0; i < 300 && rig.Count("RelativeMove") == 0; i++)
        {
            await Task.Delay(5);
        }

        // Inside the first click's send bound: it has not been given up on, and must not be taken over.
        JsonElement refused = await ClickAsync(rig, expected: System.Net.HttpStatusCode.Conflict);
        JsonElement judged = await first;
        TimeSpan took = clock.Elapsed;

        Assert.Equal("action", refused.GetProperty("heldBy").GetString());
        Assert.Equal("pulse", judged.GetProperty("method").GetString());
        Assert.False(judged.GetProperty("superseded").GetBoolean());
        Assert.Equal(1, rig.Count("RelativeMove"));
        Assert.Equal(1, Steps(rig)?.StepsMissed);
        Assert.True(took < TimeSpan.FromSeconds(12), $"the first click took {took}, past its budget");
    }

    [Fact]
    public async Task A_person_s_click_that_takes_the_camera_from_autotrack_is_not_told_to_wait_for_autotrack_s_unanswered_step()
    {
        await using StepRig rig = await StepRigAsync(Silent, picture: true, tested: PictureOnly, options: SilentOptions());
        PtzService service = rig.Host.Services.GetRequiredService<PtzService>();
        Task<PtzActionResult> following = service.CenterAsync("gate", PtzHolder.Autotrack("gate"), 0.8, 0.5, null, PtzLeases.AutotrackPriority, CancellationToken.None);
        for (int i = 0; i < 300 && rig.Count("RelativeMove") == 0; i++)
        {
            await Task.Delay(10);
        }

        await Task.Delay(450);
        JsonElement clicked = await ClickAsync(rig);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => following);

        Assert.True(clicked.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task A_step_given_up_on_is_followed_by_one_more_stop_in_case_it_lands()
    {
        // The step may land until the call limit, long after the click is over on a loaded machine too: the stop is never counted before it.
        await using StepRig rig = await StepRigAsync(Silent, picture: true, tested: PictureOnly, options: SilentOptions(callLimit: TimeSpan.FromSeconds(8)));

        await ClickAsync(rig);
        int stops = rig.Count("Stop");
        for (int i = 0; i < 1000 && rig.Count("Stop") == stops; i++)
        {
            await Task.Delay(10);
        }

        Assert.True(rig.Count("Stop") > stops, "no stop came after the time the step could have landed in");
    }

    [Fact]
    public async Task A_step_given_up_on_and_a_pulse_not_seen_to_turn_each_count_one_miss_and_two_clicks_settle_it()
    {
        await using StepRig rig = await StepRigAsync(Silent with { IgnoresContinuousMove = true }, picture: true, tested: PictureOnly, options: SilentOptions(callLimit: TimeSpan.FromSeconds(4)));

        JsonElement first = await ClickAsync(rig);
        PtzStepsRecord? once = Steps(rig);
        JsonElement second = await ClickAsync(rig);

        Assert.False(first.GetProperty("seenTurning").GetBoolean());
        Assert.Contains("not seen to move", first.GetProperty("note").GetString(), StringComparison.Ordinal);
        Assert.Equal(1, once?.StepsMissed);
        Assert.Equal(1, once?.PulsesMissed);
        Assert.Equal(PtzStepVerdict.Unknown, once?.Steps);
        Assert.False(second.GetProperty("seenTurning").GetBoolean());
        Assert.Equal(PtzStepVerdict.Ignored, Steps(rig)?.Steps);
        Assert.Equal(PtzStepVerdict.Ignored, Steps(rig)?.Pulses);
    }

    [Fact]
    public async Task A_click_while_another_is_judging_an_unanswered_step_is_told_to_wait_and_the_first_is_still_judged()
    {
        // The silence is long enough for a look at the picture to end within it on a loaded machine; without one the step has no verdict and nothing is pulsed.
        await using StepRig rig = await StepRigAsync(
            Silent,
            picture: true,
            tested: PictureOnly,
            options: SlowCameraOptions(TimeSpan.FromSeconds(12), silence: TimeSpan.FromSeconds(2)));
        Task<JsonElement> first = ClickAsync(rig);
        for (int i = 0; i < 300 && rig.Count("RelativeMove") == 0; i++)
        {
            await Task.Delay(10);
        }

        await Task.Delay(450);
        JsonElement refused = await ClickAsync(rig, expected: System.Net.HttpStatusCode.Conflict);
        JsonElement judged = await first;

        Assert.Equal("urn:bullseye:problem:ptz-busy", refused.GetProperty("type").GetString());
        Assert.Equal("action", refused.GetProperty("heldBy").GetString());
        Assert.Equal("pulse", judged.GetProperty("method").GetString());
        Assert.Equal(1, rig.Count("RelativeMove"));
        Assert.Equal(1, Steps(rig)?.StepsMissed);
    }

    [Fact]
    public async Task A_step_never_answered_with_no_picture_and_no_position_is_no_verdict_and_is_not_given_up_on()
    {
        await using StepRig rig = await StepRigAsync(Silent, tested: PictureOnly, options: SilentOptions());

        JsonElement first = await ClickAsync(rig);

        Assert.Equal("proportional", first.GetProperty("method").GetString());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("seenTurning").ValueKind);
        Assert.Equal(0, Steps(rig)?.StepsMissed ?? 0);
        Assert.Equal(PtzStepVerdict.Unknown, Steps(rig)?.Steps ?? PtzStepVerdict.Unknown);
        Assert.Equal(0, rig.Count("ContinuousMove"));
    }

    [Fact]
    public async Task A_step_never_answered_that_is_seen_to_turn_the_camera_works_and_nothing_is_pulsed()
    {
        await using StepRig rig = await StepRigAsync(
            new SimulatedPtz { FrozenPosition = true, NeverAnswersRelativeMove = true },
            picture: true,
            tested: PictureOnly,
            options: SlowCameraOptions(TimeSpan.FromSeconds(6), silence: TimeSpan.FromSeconds(2)));

        JsonElement first = await ClickAsync(rig);

        Assert.True(first.GetProperty("seenTurning").GetBoolean());
        Assert.Equal(PtzStepVerdict.Works, Steps(rig)?.Steps);
        Assert.Equal(0, rig.Count("ContinuousMove"));
    }

    [Fact]
    public async Task A_slow_camera_whose_step_lands_after_the_first_look_stays_on_its_steps()
    {
        // The first look has given up by about 2 s; the step lands at 2.5 s, inside the time a silent step is given.
        await using StepRig rig = await StepRigAsync(
            new SimulatedPtz { FrozenPosition = true, MoveReplyDelay = TimeSpan.FromSeconds(2.5), MovesLandLate = true },
            picture: true,
            tested: PictureOnly,
            options: SlowCameraOptions(TimeSpan.FromSeconds(8), silence: TimeSpan.FromSeconds(4)));

        JsonElement first = await ClickAsync(rig);

        Assert.Equal("fov", first.GetProperty("method").GetString());
        Assert.True(first.GetProperty("seenTurning").GetBoolean());
        Assert.Equal(PtzStepVerdict.Works, Steps(rig)?.Steps);
        Assert.Equal(0, rig.Count("ContinuousMove"));
    }

    [Fact]
    public async Task An_impatient_click_on_a_slow_camera_that_turns_is_told_to_wait_and_its_steps_are_never_ignored()
    {
        // The step lands three seconds late; the picture has seen nothing yet when the second click comes.
        await using StepRig rig = await StepRigAsync(
            new SimulatedPtz { FrozenPosition = true, MoveReplyDelay = TimeSpan.FromSeconds(3), MovesLandLate = true, MoveTime = TimeSpan.FromMilliseconds(400) },
            picture: true,
            tested: PictureOnly,
            options: SlowCameraOptions(TimeSpan.FromSeconds(8)));
        Task<JsonElement> first = ClickAsync(rig);
        for (int i = 0; i < 300 && rig.Count("RelativeMove") == 0; i++)
        {
            await Task.Delay(10);
        }

        await Task.Delay(1500);
        await ClickAsync(rig, expected: System.Net.HttpStatusCode.Conflict);
        await first;

        Assert.Equal(PtzStepVerdict.Works, Steps(rig)?.Steps);
        Assert.Equal(1, rig.Count("RelativeMove"));
        Assert.Equal(0, rig.Count("ContinuousMove"));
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

        // A silent step is given up on after a late answer had its chance, and early enough for a short turn in the same click.
        Assert.True(options.SendTimeout < options.StepSilence && options.StepSilence < options.CallLimit);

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
