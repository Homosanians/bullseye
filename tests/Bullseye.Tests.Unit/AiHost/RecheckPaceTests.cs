using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Host;
using Bullseye.Ai.Host.Tier2;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>
/// The second look's pace beside the live cameras: a scavenger after LEDBAT that rises on clean windows, halves on a live busy skip, holds through a
/// cooldown, pauses below its floor and tries again, and gives way when it stays paused.
/// </summary>
public class RecheckPaceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _time = new(T0);

    // One window: its time passes, then its figures come.
    private void Window(RecheckPace pace, double waitMs = 0, long skips = 0)
    {
        _time.Advance(RecheckPace.Window);
        pace.Observe(TimeSpan.FromMilliseconds(waitMs), skips);
    }

    private RecheckPace AtMost()
    {
        var pace = new RecheckPace(_time);
        for (int i = 0; i < 30; i++)
        {
            Window(pace);
        }

        Assert.Equal(RecheckPace.MaxFps, pace.Rate);
        return pace;
    }

    [Fact]
    public void It_starts_at_the_floor_and_rises_to_the_most_in_about_30_clean_windows()
    {
        var pace = new RecheckPace(_time);
        Assert.Equal(RecheckPace.FloorFps, pace.Rate);

        for (int i = 0; i < 10; i++)
        {
            Window(pace);
        }

        Assert.Equal(RecheckPace.FloorFps + (10 * RecheckPace.Gain), pace.Rate, 6);

        for (int i = 0; i < 20; i++)
        {
            Window(pace);
        }

        Assert.Equal(RecheckPace.MaxFps, pace.Rate);
    }

    [Fact]
    public void A_live_busy_skip_halves_it_and_it_does_not_rise_through_the_cooldown()
    {
        RecheckPace pace = AtMost();

        Window(pace, skips: 2);
        Assert.Equal(RecheckPace.MaxFps / 2, pace.Rate, 6);

        for (int i = 1; i < 5; i++)
        {
            Window(pace);
            Assert.Equal(RecheckPace.MaxFps / 2, pace.Rate, 6);
        }

        Window(pace);
        Assert.Equal((RecheckPace.MaxFps / 2) + RecheckPace.Gain, pace.Rate, 6);
    }

    [Fact]
    public void A_wait_over_the_target_lowers_it_smoothly_and_one_at_the_target_holds_it()
    {
        RecheckPace pace = AtMost();

        Window(pace, waitMs: RecheckPace.TargetWait.TotalMilliseconds);
        Assert.Equal(RecheckPace.MaxFps, pace.Rate, 6);

        // Twice the target: down by one gain.
        Window(pace, waitMs: 2 * RecheckPace.TargetWait.TotalMilliseconds);
        Assert.Equal(RecheckPace.MaxFps - RecheckPace.Gain, pace.Rate, 6);

        // Far over: down by at most twice the gain, never all at once.
        Window(pace, waitMs: 20 * RecheckPace.TargetWait.TotalMilliseconds);
        Assert.Equal(RecheckPace.MaxFps - (3 * RecheckPace.Gain), pace.Rate, 6);

        // Halfway under: up by half a gain.
        Window(pace, waitMs: RecheckPace.TargetWait.TotalMilliseconds / 2);
        Assert.Equal(RecheckPace.MaxFps - (2.5 * RecheckPace.Gain), pace.Rate, 6);
    }

    [Fact]
    public void A_wait_over_the_target_lowers_it_even_in_the_cooldown()
    {
        RecheckPace pace = AtMost();
        Window(pace, skips: 1);

        Window(pace, waitMs: 2 * RecheckPace.TargetWait.TotalMilliseconds);

        Assert.Equal((RecheckPace.MaxFps / 2) - RecheckPace.Gain, pace.Rate, 6);
    }

    [Fact]
    public void Below_the_floor_it_pauses_and_after_the_cooldown_tries_again_at_the_floor()
    {
        var pace = new RecheckPace(_time);

        Window(pace, skips: 1);
        Assert.True(pace.Paused);
        Assert.Equal(0, pace.Rate);

        for (int i = 1; i < 5; i++)
        {
            Window(pace);
            Assert.Equal(0, pace.Rate);
        }

        Window(pace);
        Assert.False(pace.Paused);
        Assert.Equal(RecheckPace.FloorFps, pace.Rate);

        // The try went well: it rises again.
        Window(pace);
        Assert.Equal(RecheckPace.FloorFps + RecheckPace.Gain, pace.Rate, 6);
    }

    [Fact]
    public void A_skip_while_paused_starts_the_cooldown_again()
    {
        var pace = new RecheckPace(_time);
        Window(pace, skips: 1);
        for (int i = 1; i < 4; i++)
        {
            Window(pace);
        }

        Window(pace, skips: 1);
        for (int i = 1; i < 5; i++)
        {
            Window(pace);
            Assert.Equal(0, pace.Rate);
        }

        Window(pace);
        Assert.Equal(RecheckPace.FloorFps, pace.Rate);
    }

    [Fact]
    public void A_pace_that_stays_paused_for_30_seconds_is_starved_and_one_that_rises_is_not()
    {
        var pace = new RecheckPace(_time);
        for (int i = 0; i < 29; i++)
        {
            Window(pace, skips: 1);
            Assert.False(pace.Starved);
        }

        // Tries at the floor came and failed: still paused all along.
        Window(pace, skips: 1);
        Assert.True(pace.Starved);

        for (int i = 0; i < 6; i++)
        {
            Window(pace);
        }

        Assert.True(pace.Rate > RecheckPace.FloorFps);
        Assert.False(pace.Starved);
    }

    [Fact]
    public void A_session_feeds_the_pace_each_window_from_the_live_figures_and_keeps_the_totals()
    {
        long frames = 0, skips = 0;
        TimeSpan waited = TimeSpan.Zero;
        var pacing = new RecheckPacing(() => (frames, waited), () => skips, _time);
        using RecheckPacing.Session session = pacing.Begin();
        Assert.Equal(RecheckPace.FloorFps, session.Rate);

        // Not a whole window yet: nothing heard.
        _time.Advance(TimeSpan.FromMilliseconds(500));
        skips = 3;
        session.Tick();
        Assert.Equal(RecheckPace.FloorFps, session.Rate);

        _time.Advance(TimeSpan.FromMilliseconds(500));
        session.Tick();
        Assert.Equal(0, session.Rate);
        Assert.Equal((1.0, 0L, 3L), (pacing.ToWire().RunningSeconds, pacing.ToWire().Frames, pacing.ToWire().LiveSkips));

        // A camera that went takes its skips out of the total: not a skip. Live frames that waited 10 ms each behind it: under the target.
        skips = 1;
        frames = 4;
        waited = TimeSpan.FromMilliseconds(40);
        for (int i = 0; i < 5; i++)
        {
            _time.Advance(RecheckPace.Window);
            session.Tick();
        }

        Assert.Equal(RecheckPace.FloorFps, session.Rate);
        Assert.Equal(3L, pacing.ToWire().LiveSkips);
    }

    [Fact]
    public void At_the_most_with_no_live_frame_held_up_it_is_unpaced_and_the_first_one_held_up_closes_it()
    {
        RecheckPace pace = AtMost();
        Assert.True(pace.Unpaced);

        // A live frame waited a little behind it: paced again, at the most.
        Window(pace, waitMs: 5);
        Assert.False(pace.Unpaced);
        Assert.Equal(RecheckPace.MaxFps, pace.Rate);

        Window(pace);
        Assert.True(pace.Unpaced);

        Window(pace, skips: 1);
        Assert.False(pace.Unpaced);
    }

    [Fact]
    public async Task Unpaced_frames_go_in_back_to_back_far_faster_than_the_most_and_are_counted()
    {
        var pacing = new RecheckPacing(() => (0, TimeSpan.Zero), () => 0, _time);
        using RecheckPacing.Session session = pacing.Begin();
        for (int i = 0; i < 30; i++)
        {
            _time.Advance(RecheckPace.Window);
            session.Tick();
        }

        // A quiet box at night: 100 frames with no time passing at all, where 3 a second would take 33 s.
        for (int i = 0; i < 100; i++)
        {
            await session.TurnAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
        }

        _time.Advance(RecheckPace.Window);
        session.Tick();
        Assert.Equal(100L, pacing.ToWire().Frames);
        Assert.Equal(TimeSpan.Zero, session.Paced);
    }

    [Fact]
    public void The_pace_carries_over_to_the_next_job_unless_the_detector_went_without_one_for_a_while()
    {
        var pacing = new RecheckPacing(() => (0, TimeSpan.Zero), () => 0, _time);
        using (RecheckPacing.Session first = pacing.Begin())
        {
            for (int i = 0; i < 10; i++)
            {
                _time.Advance(RecheckPace.Window);
                first.Tick();
            }

            Assert.True(first.Rate > RecheckPace.FloorFps);
        }

        _time.Advance(TimeSpan.FromSeconds(2));
        using (RecheckPacing.Session next = pacing.Begin())
        {
            Assert.True(next.Rate > RecheckPace.FloorFps);
        }

        _time.Advance(RecheckPacing.FreshAfter);
        using RecheckPacing.Session later = pacing.Begin();
        Assert.Equal(RecheckPace.FloorFps, later.Rate);
    }

    [Fact]
    public async Task A_frame_goes_in_at_once_then_waits_its_turn_and_none_goes_while_paused()
    {
        long skips = 0;
        var pacing = new RecheckPacing(() => (0, TimeSpan.Zero), () => skips, _time);
        using RecheckPacing.Session session = pacing.Begin();

        await session.TurnAsync(default).WaitAsync(TimeSpan.FromSeconds(5));

        // At the floor, the next one is 4 s later.
        Task next = session.TurnAsync(default);
        await _time.UntilAsync(t => t.ActiveTimers > 0);
        _time.Advance(TimeSpan.FromSeconds(3.9));

        // It looked again, found its turn not yet come, and waits on.
        await _time.UntilAsync(t => t.ActiveTimers > 0);
        Assert.False(next.IsCompleted);
        _time.Advance(TimeSpan.FromMilliseconds(100));
        await next.WaitAsync(TimeSpan.FromSeconds(5));

        // Paused: none goes, however long it waits, and a stop ends the wait.
        skips = 1;
        _time.Advance(RecheckPace.Window);
        session.Tick();
        using var stop = new CancellationTokenSource();
        Task paused = session.TurnAsync(stop.Token);
        await _time.UntilAsync(t => t.ActiveTimers > 0);
        _time.Advance(TimeSpan.FromSeconds(2));
        await _time.UntilAsync(t => t.ActiveTimers > 0);
        Assert.False(paused.IsCompleted);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => paused.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(session.Paced >= TimeSpan.FromSeconds(4));
    }

    [Fact]
    public void A_live_frames_wait_behind_a_second_look_frame_is_counted_and_its_wait_behind_another_live_frame_is_not()
    {
        bool armed = false, offered = false;
        LatestFrameSlot? liveSlot = null;
        var factory = new FakeDetectorFactory
        {
            // A live frame that comes while a second look's frame is in the detector waits for it to end.
            OnDetect = () =>
            {
                if (armed && !offered)
                {
                    offered = true;
                    liveSlot!.Offer(RecheckRunnerTestsFrame(1), DetectionPriority.TierZero, 3);
                    Thread.Sleep(30);
                }
            },
        };
        using var worker = new InferenceWorker(factory, null, TimeProvider.System, NullLogger.Instance);
        var live = new LatestFrameSlot("live");
        var recheck = new LatestFrameSlot("recheck");
        liveSlot = live;
        worker.Add(live, (frame, _, _, _) => live.Return(frame));
        worker.Add(recheck, (frame, _, _, _) => recheck.Return(frame), dropped: null, measured: false);
        _ = worker.UseModelAsync("blob-a");

        // Alone: counted, with no wait behind a second look.
        live.Offer(RecheckRunnerTestsFrame(0), DetectionPriority.TierZero, 1);
        while (worker.Step())
        {
        }

        Assert.Equal((1L, TimeSpan.Zero), worker.LiveWait);

        armed = true;
        recheck.Offer(RecheckRunnerTestsFrame(1), DetectionPriority.Recheck, 2);
        while (worker.Step())
        {
        }

        (long frames, TimeSpan waited) = worker.LiveWait;
        Assert.Equal(2, frames);
        Assert.InRange(waited, TimeSpan.FromMilliseconds(25), TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void A_live_frame_queued_behind_one_a_second_look_pushed_back_waited_behind_it_too()
    {
        LatestFrameSlot? first = null, second = null;
        int calls = 0;
        var factory = new FakeDetectorFactory
        {
            OnDetect = () =>
            {
                // The second look's frame: a live frame comes meanwhile. That frame: another comes behind it, after the second look's ended.
                switch (++calls)
                {
                    case 1:
                        first!.Offer(RecheckRunnerTestsFrame(1), DetectionPriority.TierZero, 2);
                        Thread.Sleep(30);
                        break;
                    case 2:
                        second!.Offer(RecheckRunnerTestsFrame(1), DetectionPriority.TierZero, 3);
                        Thread.Sleep(20);
                        break;
                }
            },
        };
        using var worker = new InferenceWorker(factory, null, TimeProvider.System, NullLogger.Instance);
        var recheck = new LatestFrameSlot("recheck");
        first = new LatestFrameSlot("first");
        second = new LatestFrameSlot("second");
        worker.Add(recheck, (frame, _, _, _) => recheck.Return(frame), dropped: null, measured: false);
        worker.Add(first, (frame, _, _, _) => first.Return(frame));
        worker.Add(second, (frame, _, _, _) => second.Return(frame));
        _ = worker.UseModelAsync("blob-a");

        recheck.Offer(RecheckRunnerTestsFrame(0), DetectionPriority.Recheck, 1);
        while (worker.Step())
        {
        }

        // About 30 ms for the first and about 20 for the second, whose wait the second look's 30 ms caps; not 0 for it.
        (long frames, TimeSpan waited) = worker.LiveWait;
        Assert.Equal(2, frames);
        Assert.InRange(waited, TimeSpan.FromMilliseconds(45), TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Only_the_skips_the_second_look_caused_slow_it_and_the_boxs_own_do_not()
    {
        bool inRecheck = false;
        LatestFrameSlot? live = null;
        var factory = new FakeDetectorFactory
        {
            OnDetect = () =>
            {
                if (inRecheck)
                {
                    // Two live frames come while the second look's frame is in the detector: the first is replaced.
                    live!.Offer(RecheckRunnerTestsFrame(1), DetectionPriority.TierZero, 10);
                    live.Offer(RecheckRunnerTestsFrame(2), DetectionPriority.TierZero, 11);
                }
            },
        };
        using var worker = new InferenceWorker(factory, null, TimeProvider.System, NullLogger.Instance);
        live = new LatestFrameSlot("live", worker.HeldUpByRecheck);
        var recheck = new LatestFrameSlot("recheck");
        worker.Add(live, (frame, _, _, _) => live.Return(frame));
        worker.Add(recheck, (frame, _, _, _) => recheck.Return(frame), dropped: null, measured: false);
        _ = worker.UseModelAsync("blob-a");
        var pacing = new RecheckPacing(() => worker.LiveWait, () => live.ShedByRecheck, _time);
        using RecheckPacing.Session session = pacing.Begin();

        // The box's own skip: two live frames, no second look in the detector. Not the second look's; the pace rises.
        live.Offer(RecheckRunnerTestsFrame(0), DetectionPriority.TierZero, 1);
        Assert.True(live.Offer(RecheckRunnerTestsFrame(0.5), DetectionPriority.TierZero, 2));
        Assert.False(live.LastShedByRecheck);
        while (worker.Step())
        {
        }

        _time.Advance(RecheckPace.Window);
        session.Tick();
        Assert.Equal((1L, 0L), (live.Shed, live.ShedByRecheck));
        Assert.Equal(RecheckPace.FloorFps + RecheckPace.Gain, session.Rate, 6);

        // One it caused: the pace halves, below its floor here, so it pauses.
        inRecheck = true;
        recheck.Offer(RecheckRunnerTestsFrame(1), DetectionPriority.Recheck, 3);
        worker.Step();
        inRecheck = false;
        Assert.True(live.LastShedByRecheck);
        while (worker.Step())
        {
        }

        _time.Advance(RecheckPace.Window);
        session.Tick();
        Assert.Equal((2L, 1L), (live.Shed, live.ShedByRecheck));
        Assert.Equal(0, session.Rate);
        Assert.Equal(1L, pacing.ToWire().LiveSkips);
    }

    [Fact]
    public void A_pace_taken_over_by_the_next_job_does_not_start_starved()
    {
        long skips = 0;
        var pacing = new RecheckPacing(() => (0, TimeSpan.Zero), () => skips, _time);
        using (RecheckPacing.Session first = pacing.Begin())
        {
            for (int i = 0; i < 25; i++)
            {
                skips++;
                _time.Advance(RecheckPace.Window);
                first.Tick();
            }

            Assert.False(first.Starved);
        }

        _time.Advance(TimeSpan.FromSeconds(8));
        using RecheckPacing.Session next = pacing.Begin();
        Assert.False(next.Starved);
    }

    [Fact]
    public async Task A_jobs_first_frame_keeps_its_distance_from_the_last_jobs_last()
    {
        var pacing = new RecheckPacing(() => (0, TimeSpan.Zero), () => 0, _time);
        using (RecheckPacing.Session first = pacing.Begin())
        {
            await first.TurnAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
        }

        _time.Advance(TimeSpan.FromSeconds(1));
        using RecheckPacing.Session next = pacing.Begin();
        Task turn = next.TurnAsync(default);
        await _time.UntilAsync(t => t.ActiveTimers > 0);
        Assert.False(turn.IsCompleted);
        _time.Advance(TimeSpan.FromSeconds(2.9));
        await _time.UntilAsync(t => t.ActiveTimers > 0);
        Assert.False(turn.IsCompleted);
        _time.Advance(TimeSpan.FromMilliseconds(100));

        await turn.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TimeSpan.FromSeconds(3), next.Paced);
    }

    [Fact]
    public async Task A_short_jobs_last_part_window_counts_in_the_totals()
    {
        var pacing = new RecheckPacing(() => (0, TimeSpan.Zero), () => 0, _time);
        using (RecheckPacing.Session session = pacing.Begin())
        {
            await session.TurnAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
            _time.Advance(TimeSpan.FromMilliseconds(500));
        }

        Assert.Equal((0.5, 1L), (pacing.ToWire().RunningSeconds, pacing.ToWire().Frames));
    }

    private static Bullseye.Ai.Domain.Decode.DecodedFrame RecheckRunnerTestsFrame(double seconds) =>
        new(T0.AddSeconds(seconds), 64, 36, new byte[64 * 36 * 3], new Bullseye.Ai.Domain.Frames.GreyPlane(160, 90, new byte[160 * 90]));
}
