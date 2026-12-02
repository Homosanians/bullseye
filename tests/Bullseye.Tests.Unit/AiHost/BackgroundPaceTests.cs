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
public class BackgroundPaceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _time = new(T0);

    // One window: its time passes, then its figures come.
    private void Window(BackgroundPace pace, double waitMs = 0, long skips = 0)
    {
        _time.Advance(BackgroundPace.Window);
        pace.Observe(TimeSpan.FromMilliseconds(waitMs), skips);
    }

    private BackgroundPace AtMost()
    {
        var pace = new BackgroundPace(_time, open: false);
        for (int i = 0; i < 30; i++)
        {
            Window(pace);
        }

        Assert.Equal(BackgroundPace.MaxFps, pace.Rate);
        return pace;
    }

    [Fact]
    public void It_starts_at_the_floor_and_rises_to_the_most_in_about_30_clean_windows()
    {
        var pace = new BackgroundPace(_time, open: false);
        Assert.Equal(BackgroundPace.FloorFps, pace.Rate);

        for (int i = 0; i < 10; i++)
        {
            Window(pace);
        }

        Assert.Equal(BackgroundPace.FloorFps + (10 * BackgroundPace.Gain), pace.Rate, 6);

        for (int i = 0; i < 20; i++)
        {
            Window(pace);
        }

        Assert.Equal(BackgroundPace.MaxFps, pace.Rate);
    }

    [Fact]
    public void A_live_busy_skip_halves_it_and_it_does_not_rise_through_the_cooldown()
    {
        BackgroundPace pace = AtMost();

        Window(pace, skips: 2);
        Assert.Equal(BackgroundPace.MaxFps / 2, pace.Rate, 6);

        for (int i = 1; i < 5; i++)
        {
            Window(pace);
            Assert.Equal(BackgroundPace.MaxFps / 2, pace.Rate, 6);
        }

        Window(pace);
        Assert.Equal((BackgroundPace.MaxFps / 2) + BackgroundPace.Gain, pace.Rate, 6);
    }

    [Fact]
    public void A_wait_over_the_target_lowers_it_smoothly_and_one_at_the_target_holds_it()
    {
        BackgroundPace pace = AtMost();

        Window(pace, waitMs: BackgroundPace.TargetWait.TotalMilliseconds);
        Assert.Equal(BackgroundPace.MaxFps, pace.Rate, 6);

        // Twice the target: down by one gain.
        Window(pace, waitMs: 2 * BackgroundPace.TargetWait.TotalMilliseconds);
        Assert.Equal(BackgroundPace.MaxFps - BackgroundPace.Gain, pace.Rate, 6);

        // Far over: down by at most twice the gain, never all at once.
        Window(pace, waitMs: 20 * BackgroundPace.TargetWait.TotalMilliseconds);
        Assert.Equal(BackgroundPace.MaxFps - (3 * BackgroundPace.Gain), pace.Rate, 6);

        // Halfway under: up by half a gain.
        Window(pace, waitMs: BackgroundPace.TargetWait.TotalMilliseconds / 2);
        Assert.Equal(BackgroundPace.MaxFps - (2.5 * BackgroundPace.Gain), pace.Rate, 6);
    }

    [Fact]
    public void A_wait_over_the_target_lowers_it_even_in_the_cooldown()
    {
        BackgroundPace pace = AtMost();
        Window(pace, skips: 1);

        Window(pace, waitMs: 2 * BackgroundPace.TargetWait.TotalMilliseconds);

        Assert.Equal((BackgroundPace.MaxFps / 2) - BackgroundPace.Gain, pace.Rate, 6);
    }

    [Fact]
    public void Below_the_floor_it_pauses_and_after_the_cooldown_tries_again_at_the_floor()
    {
        var pace = new BackgroundPace(_time, open: false);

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
        Assert.Equal(BackgroundPace.FloorFps, pace.Rate);

        // The try went well: it rises again.
        Window(pace);
        Assert.Equal(BackgroundPace.FloorFps + BackgroundPace.Gain, pace.Rate, 6);
    }

    [Fact]
    public void A_skip_while_paused_starts_the_cooldown_again()
    {
        var pace = new BackgroundPace(_time, open: false);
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
        Assert.Equal(BackgroundPace.FloorFps, pace.Rate);
    }

    [Fact]
    public void A_session_feeds_the_pace_each_window_from_the_live_figures_and_keeps_the_totals()
    {
        long frames = 0, skips = 0;
        TimeSpan waited = TimeSpan.Zero;
        var pacing = new BackgroundPacing(() => (frames, waited), () => skips, _time, startAtFloor: true);
        using BackgroundPacing.Session session = pacing.Begin();
        Assert.Equal(BackgroundPace.FloorFps, session.Rate);

        // Not a whole window yet: nothing heard.
        _time.Advance(TimeSpan.FromMilliseconds(500));
        skips = 3;
        session.Tick();
        Assert.Equal(BackgroundPace.FloorFps, session.Rate);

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
            _time.Advance(BackgroundPace.Window);
            session.Tick();
        }

        Assert.Equal(BackgroundPace.FloorFps, session.Rate);
        Assert.Equal(3L, pacing.ToWire().LiveSkips);
    }

    [Fact]
    public void At_the_most_with_no_live_frame_held_up_it_is_unpaced_and_the_first_one_held_up_closes_it()
    {
        BackgroundPace pace = AtMost();
        Assert.True(pace.Unpaced);

        // A live frame waited a little behind it: paced again, at the most.
        Window(pace, waitMs: 5);
        Assert.False(pace.Unpaced);
        Assert.Equal(BackgroundPace.MaxFps, pace.Rate);

        Window(pace);
        Assert.True(pace.Unpaced);

        Window(pace, skips: 1);
        Assert.False(pace.Unpaced);
    }

    [Fact]
    public async Task Unpaced_frames_go_in_back_to_back_far_faster_than_the_most_and_are_counted()
    {
        var pacing = new BackgroundPacing(() => (0, TimeSpan.Zero), () => 0, _time, startAtFloor: true);
        using BackgroundPacing.Session session = pacing.Begin();
        for (int i = 0; i < 30; i++)
        {
            _time.Advance(BackgroundPace.Window);
            session.Tick();
        }

        // A quiet box at night: 100 frames with no time passing at all, where 3 a second would take 33 s.
        for (int i = 0; i < 100; i++)
        {
            await session.TurnAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
        }

        _time.Advance(BackgroundPace.Window);
        session.Tick();
        Assert.Equal(100L, pacing.ToWire().Frames);
        Assert.Equal(TimeSpan.Zero, session.Paced);
    }

    [Fact]
    public void The_pace_carries_over_to_the_next_job_unless_the_detector_went_without_one_for_a_while()
    {
        var pacing = new BackgroundPacing(() => (0, TimeSpan.Zero), () => 0, _time, startAtFloor: true);
        using (BackgroundPacing.Session first = pacing.Begin())
        {
            for (int i = 0; i < 10; i++)
            {
                _time.Advance(BackgroundPace.Window);
                first.Tick();
            }

            Assert.True(first.Rate > BackgroundPace.FloorFps);
        }

        _time.Advance(TimeSpan.FromSeconds(2));
        using (BackgroundPacing.Session next = pacing.Begin())
        {
            Assert.True(next.Rate > BackgroundPace.FloorFps);
        }

        // Past FreshAfter a healthy pace keeps its rate, closed until a clean window (PR 551 review: no climb from the floor after every gap).
        _time.Advance(BackgroundPacing.FreshAfter);
        using BackgroundPacing.Session later = pacing.Begin();
        Assert.True(later.Rate > BackgroundPace.FloorFps);
        Assert.False(later.Unpaced);
    }

    [Fact]
    public async Task A_frame_goes_in_at_once_then_waits_its_turn_and_none_goes_while_paused()
    {
        long skips = 0;
        var pacing = new BackgroundPacing(() => (0, TimeSpan.Zero), () => skips, _time, startAtFloor: true);
        using BackgroundPacing.Session session = pacing.Begin();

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
        _time.Advance(BackgroundPace.Window);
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
                    PassTime();
                }
            },
        };
        using var worker = new InferenceWorker(factory, null, TimeProvider.System, NullLogger.Instance);
        var live = new LatestFrameSlot("live", worker.Rechecks);
        var recheck = new LatestFrameSlot("recheck");
        liveSlot = live;
        (long OfferedAt, RecheckStamp? Stamp) came = default;
        worker.Add(live, (frame, _, _, _) =>
        {
            came = (frame.OfferedAt, frame.Recheck);
            live.Return(frame);
        });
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

        // Credited with the second look's inference from when it came to its end, as the frame's own stamp says.
        (long frames, TimeSpan waited) = worker.LiveWait;
        long ended = came.Stamp!.Value.RunningSince + worker.Rechecks.Stamp().Total;
        Assert.Equal(2, frames);
        Assert.True(ended > came.OfferedAt);
        Assert.Equal(Credit(ended - came.OfferedAt), waited);
    }

    [Fact]
    public void A_long_live_backlog_behind_one_early_second_look_inference_is_credited_with_that_inference_only()
    {
        LatestFrameSlot? a = null, b = null, c = null;
        int calls = 0;
        var factory = new FakeDetectorFactory
        {
            OnDetect = () =>
            {
                switch (++calls)
                {
                    case 1:
                        // The second look's frame: two live frames come meanwhile.
                        a!.Offer(RecheckRunnerTestsFrame(1), DetectionPriority.TierZero, 2);
                        PassTime();
                        b!.Offer(RecheckRunnerTestsFrame(1), DetectionPriority.TierZero, 3);
                        PassTime();
                        break;
                    case 2:
                        // The first live frame: a third comes behind the backlog, after the second look's inference ended.
                        c!.Offer(RecheckRunnerTestsFrame(1), DetectionPriority.TierZero, 4);
                        PassTime();
                        break;
                }
            },
        };
        using var worker = new InferenceWorker(factory, null, TimeProvider.System, NullLogger.Instance);
        var recheck = new LatestFrameSlot("recheck");
        a = new LatestFrameSlot("a", worker.Rechecks);
        b = new LatestFrameSlot("b", worker.Rechecks);
        c = new LatestFrameSlot("c", worker.Rechecks);
        var came = new Dictionary<LatestFrameSlot, (long OfferedAt, RecheckStamp? Stamp)>();
        worker.Add(recheck, (frame, _, _, _) => recheck.Return(frame), dropped: null, measured: false);
        foreach (LatestFrameSlot slot in (LatestFrameSlot[])[a, b, c])
        {
            worker.Add(slot, (frame, _, _, _) =>
            {
                came[slot] = (frame.OfferedAt, frame.Recheck);
                slot.Return(frame);
            });
        }

        _ = worker.UseModelAsync("blob-a");
        recheck.Offer(RecheckRunnerTestsFrame(0), DetectionPriority.Recheck, 1);
        while (worker.Step())
        {
        }

        // The first two came while the second look's inference ran: each is credited with its part of it after it came, the second no more though it
        // waited longer. The third came after it ended: nothing, though it waited behind the backlog. Read off the frames' own stamps, not a clock.
        long inference = worker.Rechecks.Stamp().Total;
        long began = came[a].Stamp!.Value.RunningSince;
        long ended = began + inference;
        Assert.Equal(began, came[b].Stamp!.Value.RunningSince);
        Assert.Equal(new RecheckStamp(inference, 0), came[c].Stamp);
        Assert.True(came[a].OfferedAt < came[b].OfferedAt && came[b].OfferedAt < ended);

        (long frames, TimeSpan waited) = worker.LiveWait;
        Assert.Equal(3, frames);
        Assert.Equal(Credit(ended - came[a].OfferedAt) + Credit(ended - came[b].OfferedAt), waited);
    }

    // A wait in Stopwatch ticks as the worker adds it up.
    private static TimeSpan Credit(long ticks) => System.Diagnostics.Stopwatch.GetElapsedTime(0, ticks);

    // Some time passes on the Stopwatch, however little: what comes next is stamped later than what came before.
    private static void PassTime()
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        SpinWait.SpinUntil(() => System.Diagnostics.Stopwatch.GetTimestamp() > now);
    }

    [Fact]
    public void A_skip_is_the_second_looks_only_when_its_inference_took_up_half_the_wait_or_more()
    {
        var worker = new InferenceWorker(new FakeDetectorFactory(), null, TimeProvider.System, NullLogger.Instance);
        try
        {
            long ms = System.Diagnostics.Stopwatch.Frequency / 1000;
            const long T = 1_000_000_000;
            RecheckLedger ledger = worker.Rechecks;

            // A frame put in at T waits 150 ms; a second-look inference holds the detector 80 ms of it: half or more, so its doing.
            var frame = new SlotFrame { OfferedAt = T, Recheck = ledger.Stamp() };
            ledger.Began(T + (10 * ms));
            ledger.Ended(T + (90 * ms));
            Assert.True(worker.CausedByRecheck(frame, T + (150 * ms)));

            // Another waits 150 ms with 60 ms of a second look in it: under half, it would most likely have been replaced without it too.
            long t = T + (1000 * ms);
            var other = new SlotFrame { OfferedAt = t, Recheck = ledger.Stamp() };
            ledger.Began(t + (10 * ms));
            ledger.Ended(t + (70 * ms));
            Assert.False(worker.CausedByRecheck(other, t + (150 * ms)));

            // One put in while an inference ran, which still runs: all its wait is the second look's.
            long u = T + (2000 * ms);
            ledger.Began(u - (20 * ms));
            var during = new SlotFrame { OfferedAt = u, Recheck = ledger.Stamp() };
            Assert.True(worker.CausedByRecheck(during, u + (150 * ms)));
            Assert.Equal(150 * ms, ledger.Overlap(u, during.Recheck!.Value, u + (150 * ms)));

            // It ended 30 ms after the frame went in: its 20 ms before do not count.
            ledger.Ended(u + (30 * ms));
            Assert.Equal(30 * ms, ledger.Overlap(u, during.Recheck!.Value, u + (150 * ms)));
        }
        finally
        {
            worker.Dispose();
        }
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
        live = new LatestFrameSlot("live", worker.Rechecks, worker.CausedByRecheck);
        var recheck = new LatestFrameSlot("recheck");
        worker.Add(live, (frame, _, _, _) => live.Return(frame));
        worker.Add(recheck, (frame, _, _, _) => recheck.Return(frame), dropped: null, measured: false);
        _ = worker.UseModelAsync("blob-a");
        var pacing = new BackgroundPacing(() => worker.LiveWait, () => live.ShedByRecheck, _time, startAtFloor: true);
        using BackgroundPacing.Session session = pacing.Begin();

        // The box's own skip: two live frames, no second look in the detector. Not the second look's; the pace rises.
        live.Offer(RecheckRunnerTestsFrame(0), DetectionPriority.TierZero, 1);
        Assert.True(live.Offer(RecheckRunnerTestsFrame(0.5), DetectionPriority.TierZero, 2));
        Assert.False(live.LastShedByRecheck);
        while (worker.Step())
        {
        }

        _time.Advance(BackgroundPace.Window);
        session.Tick();
        Assert.Equal((1L, 0L), (live.Shed, live.ShedByRecheck));
        Assert.Equal(BackgroundPace.FloorFps + BackgroundPace.Gain, session.Rate, 6);

        // One it caused: the pace halves, below its floor here, so it pauses.
        inRecheck = true;
        recheck.Offer(RecheckRunnerTestsFrame(1), DetectionPriority.Recheck, 3);
        worker.Step();
        inRecheck = false;
        Assert.True(live.LastShedByRecheck);
        while (worker.Step())
        {
        }

        _time.Advance(BackgroundPace.Window);
        session.Tick();
        Assert.Equal((2L, 1L), (live.Shed, live.ShedByRecheck));
        Assert.Equal(0, session.Rate);
        Assert.Equal(1L, pacing.ToWire().LiveSkips);
    }

    [Fact]
    public async Task A_jobs_first_frame_keeps_its_distance_from_the_last_jobs_last()
    {
        var pacing = new BackgroundPacing(() => (0, TimeSpan.Zero), () => 0, _time, startAtFloor: true);
        using (BackgroundPacing.Session first = pacing.Begin())
        {
            await first.TurnAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
        }

        _time.Advance(TimeSpan.FromSeconds(1));
        using BackgroundPacing.Session next = pacing.Begin();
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
        var pacing = new BackgroundPacing(() => (0, TimeSpan.Zero), () => 0, _time, startAtFloor: true);
        using (BackgroundPacing.Session session = pacing.Begin())
        {
            await session.TurnAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
            _time.Advance(TimeSpan.FromMilliseconds(500));
        }

        Assert.Equal((0.5, 1L), (pacing.ToWire().RunningSeconds, pacing.ToWire().Frames));
    }

    [Fact]
    public void A_skip_it_caused_in_a_jobs_last_part_window_still_slows_the_next_job()
    {
        long skips = 0;
        var pacing = new BackgroundPacing(() => (0, TimeSpan.Zero), () => skips, _time, startAtFloor: true);
        using (pacing.Begin())
        {
            _time.Advance(TimeSpan.FromMilliseconds(500));
            skips = 1;
        }

        using BackgroundPacing.Session next = pacing.Begin();
        Assert.Equal(0, next.Rate);
        Assert.Equal(1L, pacing.ToWire().LiveSkips);
    }

    private static Bullseye.Ai.Domain.Decode.DecodedFrame RecheckRunnerTestsFrame(double seconds) =>
        new(T0.AddSeconds(seconds), 64, 36, new byte[64 * 36 * 3], new Bullseye.Ai.Domain.Frames.GreyPlane(160, 90, new byte[160 * 90]));
}
