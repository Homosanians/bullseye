using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Host;
using Bullseye.Ai.Host.Tier2;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>
/// One pace for every background class of tier-2 work (no hourly cap and no overnight budget; background work runs whenever
/// the live cameras leave room, slows within one window of a live spike and speeds up again after it). The second look and a module's
/// catch-up, re-index or scene work share it: one rate, one window, one halving per skip, however many jobs run at once.
/// </summary>
public class BackgroundPacingTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 21, 47, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _time = new(T0);

    private void Windows(int count, params BackgroundPacing.Session[] sessions)
    {
        for (int i = 0; i < count; i++)
        {
            _time.Advance(BackgroundPace.Window);
            foreach (BackgroundPacing.Session session in sessions)
            {
                session.Tick();
            }
        }
    }

    [Fact]
    public void Two_jobs_at_once_share_one_pace_and_one_skip_halves_it_once()
    {
        long skips = 0;
        var pacing = new BackgroundPacing(() => (0, TimeSpan.Zero), () => skips, _time, startAtFloor: true);
        using BackgroundPacing.Session recheck = pacing.Begin();
        using BackgroundPacing.Session module = pacing.Begin(BackgroundWork.Module);

        // Both tick every window: the pace hears one window's figures once, so it rises as fast as with one job, not twice as fast.
        Windows(10, recheck, module);
        Assert.Equal(BackgroundPace.FloorFps + (10 * BackgroundPace.Gain), recheck.Rate, 6);
        Assert.Equal(recheck.Rate, module.Rate);

        Windows(20, recheck, module);
        Assert.Equal(BackgroundPace.MaxFps, module.Rate);

        // One live busy skip: halved once, for both.
        skips = 1;
        Windows(1, recheck, module);
        Assert.Equal(BackgroundPace.MaxFps / 2, recheck.Rate, 6);
        Assert.Equal(BackgroundPace.MaxFps / 2, module.Rate, 6);
    }

    [Fact]
    public void A_job_that_starts_beside_a_running_one_takes_the_same_pace()
    {
        long skips = 0;
        var pacing = new BackgroundPacing(() => (0, TimeSpan.Zero), () => skips, _time);
        using BackgroundPacing.Session first = pacing.Begin(BackgroundWork.Module);
        Windows(30, first);
        Assert.Equal(BackgroundPace.MaxFps, first.Rate);

        // Long after FreshAfter, but the first job still runs: the pace it learnt is the one the second job takes.
        Windows(20, first);
        using BackgroundPacing.Session second = pacing.Begin(BackgroundWork.Module);
        Assert.Equal(BackgroundPace.MaxFps, second.Rate);

        // A spike pauses both, and a third job takes the paused pace.
        for (int i = 0; i < 40; i++)
        {
            skips++;
            Windows(1, first, second);
        }

        using BackgroundPacing.Session third = pacing.Begin(BackgroundWork.Module);
        Assert.Equal(0, third.Rate);
    }

    [Fact]
    public void A_live_spike_slows_background_within_one_window_holds_it_off_while_it_lasts_and_it_speeds_up_after()
    {
        long skips = 0;
        long frames = 0;
        TimeSpan waited = TimeSpan.Zero;
        var pacing = new BackgroundPacing(() => (frames, waited), () => skips, _time);
        using BackgroundPacing.Session recheck = pacing.Begin();
        using BackgroundPacing.Session module = pacing.Begin(BackgroundWork.Module);
        Windows(31, recheck, module);
        Assert.True(module.Unpaced);

        // The spike's first window: live frames waited behind background work and one was skipped. Within that one window the pace is
        // closed and halved.
        frames += 10;
        waited += TimeSpan.FromMilliseconds(10 * 200);
        skips += 1;
        Windows(1, recheck, module);
        Assert.False(module.Unpaced);
        Assert.True(module.Rate <= BackgroundPace.MaxFps / 2);

        // While the spike lasts (a skip every window) the gate opens ever more rarely, then not at all: a background job waits at it.
        for (int window = 0; window < 20; window++)
        {
            skips += 1;
            frames += 10;
            waited += TimeSpan.FromMilliseconds(10 * 200);
            Windows(1, recheck, module);
            Assert.True(module.Rate < BackgroundPace.MaxFps / 2);
        }

        Assert.True(module.Paused);

        // The spike is over: it climbs again, and in time is unpaced once more.
        Windows(40, recheck, module);
        Assert.True(module.Unpaced);
    }

    [Fact]
    public void With_no_live_load_the_gate_is_open_for_two_hours_with_no_gap()
    {
        // No quota and no hour boundary. Background jobs one after another for two hours: after the first job's climb from the
        // floor the gate is open (unpaced) in every window, so each job starts at once and none waits.
        var pacing = new BackgroundPacing(() => (0, TimeSpan.Zero), () => 0, _time);
        DateTimeOffset end = T0.AddHours(2);
        int jobs = 0;
        while (_time.GetUtcNow() < end)
        {
            using BackgroundPacing.Session job = pacing.Begin(BackgroundWork.Module);
            jobs++;
            for (int window = 0; window < 600; window++)
            {
                Assert.False(job.Paused);
                if (jobs > 1)
                {
                    Assert.True(job.Unpaced);
                }

                Windows(1, job);
            }
        }

        Assert.Equal(12, jobs);
    }

    [Fact]
    public void When_live_module_work_takes_longer_than_its_target_background_slows_within_one_window()
    {
        // Lower classes yield by pace, measured from the live frames and from the higher class's own latency.
        var pacing = new BackgroundPacing(() => (0, TimeSpan.Zero), () => 0, _time);
        using BackgroundPacing.Session recheck = pacing.Begin();
        using BackgroundPacing.Session module = pacing.Begin(BackgroundWork.Module);
        Windows(31, recheck, module);
        Assert.True(module.Unpaced);

        // Live jobs on time slow nothing.
        pacing.LiveJobTook(BackgroundPacing.LiveJobTarget / 2);
        Windows(1, recheck, module);
        Assert.True(module.Unpaced);

        // An alert job over its target: within that one window the pace closes and halves.
        pacing.LiveJobTook(BackgroundPacing.LiveJobTarget + TimeSpan.FromSeconds(1));
        Windows(1, recheck, module);
        Assert.False(module.Unpaced);
        Assert.Equal(BackgroundPace.MaxFps / 2, module.Rate, 6);
    }

    [Fact]
    public async Task Only_second_looks_count_in_the_second_looks_totals()
    {
        var pacing = new BackgroundPacing(() => (0, TimeSpan.Zero), () => 0, _time);
        using (BackgroundPacing.Session module = pacing.Begin(BackgroundWork.Module))
        {
            await module.TurnAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
            Windows(5, module);
        }

        Assert.Equal((0.0, 0L), (pacing.ToWire().RunningSeconds, pacing.ToWire().Frames));

        using (BackgroundPacing.Session recheck = pacing.Begin())
        {
            await recheck.TurnAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
            Windows(1, recheck);
        }

        Assert.Equal((1.0, 1L), (pacing.ToWire().RunningSeconds, pacing.ToWire().Frames));
    }

    [Fact]
    public void A_live_skip_is_module_works_only_when_it_computed_for_half_the_frames_wait_or_more()
    {
        // PR 551 review: as for the second look, only the skips background work caused slow the pace; the box's own do not.
        var work = new ModuleWorkLedger();

        // No work at all: a routine skip.
        ModuleWorkStamp none = work.Stamp();
        Assert.False(work.Caused(100, none, 900));

        // A piece computing for the whole wait.
        long began = 0;
        work.Began(began);
        ModuleWorkStamp during = work.Stamp();
        Assert.True(work.Caused(100, during, 900));
        work.Ended(began, 1000);

        // A short piece inside the wait: under half of it.
        ModuleWorkStamp before = work.Stamp();
        work.Began(1100);
        work.Ended(1100, 1200);
        Assert.False(work.Caused(1050, before, 1850));

        // Two pieces at once, each a third of the wait: two thirds together.
        ModuleWorkStamp both = work.Stamp();
        work.Began(2000);
        work.Began(2000);
        work.Ended(2000, 2300);
        work.Ended(2000, 2300);
        Assert.True(work.Caused(2000, both, 2900));
    }

    [Fact]
    public void Routine_live_skips_with_no_background_running_do_not_slow_the_pace()
    {
        var work = new ModuleWorkLedger();
        var slot = new LatestFrameSlot("live", moduleWork: work);
        var pacing = new BackgroundPacing(() => (0, TimeSpan.Zero), () => slot.ShedByModuleWork, _time);
        using BackgroundPacing.Session session = pacing.Begin(BackgroundWork.Module);
        Windows(31, session);

        // The box's own skips, every window (nothing takes the frames, so each one replaces the last): none is background work's.
        for (int i = 0; i < 10; i++)
        {
            slot.Offer(Frame(i), DetectionPriority.TierZero, (2 * i) + 1);
            Assert.True(slot.Offer(Frame(i + 0.5), DetectionPriority.TierZero, (2 * i) + 2));
            Windows(1, session);
        }

        Assert.Equal((19L, 0L), (slot.Shed, slot.ShedByModuleWork));
        Assert.True(session.Unpaced);
        Assert.False(slot.LastShedByRecheck);
    }

    [Fact]
    public void After_a_long_gap_a_pace_that_was_healthy_resumes_at_its_rate_and_one_that_was_paused_at_the_floor()
    {
        // PR 551 review: every gap over FreshAfter made each job climb again from the floor, about 30 s each time.
        long skips = 0;
        var pacing = new BackgroundPacing(() => (0, TimeSpan.Zero), () => skips, _time);
        using (BackgroundPacing.Session first = pacing.Begin(BackgroundWork.Module))
        {
            Windows(31, first);
            Assert.True(first.Unpaced);
        }

        _time.Advance(TimeSpan.FromHours(1));
        using (BackgroundPacing.Session later = pacing.Begin(BackgroundWork.Module))
        {
            // Its last rate, but it earns the open gate again with one clean window.
            Assert.Equal(BackgroundPace.MaxFps, later.Rate);
            Assert.False(later.Unpaced);
            Windows(1, later);
            Assert.True(later.Unpaced);

            for (int i = 0; i < 5; i++)
            {
                skips++;
                Windows(1, later);
            }

            Assert.Equal(0, later.Rate);
        }

        _time.Advance(TimeSpan.FromHours(1));
        using BackgroundPacing.Session afterPause = pacing.Begin(BackgroundWork.Module);
        Assert.Equal(BackgroundPace.FloorFps, afterPause.Rate);
    }

    private static Bullseye.Ai.Domain.Decode.DecodedFrame Frame(double seconds) =>
        new(T0.AddSeconds(seconds), 64, 36, new byte[64 * 36 * 3], new Bullseye.Ai.Domain.Frames.GreyPlane(160, 90, new byte[160 * 90]));
}
