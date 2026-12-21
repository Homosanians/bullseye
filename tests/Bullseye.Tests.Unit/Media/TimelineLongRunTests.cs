using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Media;

/// <summary>
/// The timeline over weeks, and through what a camera and a server do to it in that time.
/// <see cref="DriftingCamera"/> checks every frame of every run: time only moves forward, and no
/// step and no stretch of steps is changed by more than the slew rate.
/// </summary>
public class TimelineLongRunTests
{
    private const long FramesPerSecond = 25;
    private const long FramesPerDay = 24 * 60 * 60 * FramesPerSecond;
    private const long ThirtyDays = 30 * FramesPerDay;
    private const long Millisecond = TimeSpan.TicksPerMillisecond;

    /// <summary>Frames arrive up to this late, as they do over a network: 30 ms.</summary>
    private const long Jitter = 30 * Millisecond;

    /// <summary>The deadband, the jitter of one frame against the jitter of the first, and what smoothing leaves of the rest.</summary>
    private static readonly TimeSpan NearTheClock = StreamTimeline.DriftDeadband + TimeSpan.FromMilliseconds(35);

    private static long Ticks(TimeSpan span) => span.Ticks * 9 / 1000;

    /// <summary>
    /// Thirty days of 25 fps video from each camera, 64.8 million frames, side by side: the runs do not
    /// share anything, and one after the other they would take most of the unit tests' time.
    /// </summary>
    private static Task<(int PpmFast, DriftingCamera Camera)[]> ThirtyDaysOfEach(params int[] ppmFast) =>
        Task.WhenAll(ppmFast.Select(ppm => Task.Run(() =>
        {
            var camera = new DriftingCamera(Jitter);
            camera.Run(ThirtyDays, DriftingCamera.FrameOfCameraFastBy(ppm));
            return (ppm, camera);
        })));

    [Fact]
    public void The_numbers_of_the_slew_are_the_ones_decided()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(200), StreamTimeline.DriftDeadband);
        Assert.Equal(0.0005, StreamTimeline.MaxSlew);
        Assert.Equal(TimeSpan.FromSeconds(1), StreamTimeline.FollowFrom);
        Assert.Equal(20_000, StreamTimeline.FollowPartsPerMillionPerSecond);
        Assert.Equal(100_000, StreamTimeline.CatchUpPartsPerMillion);
    }

    [Fact]
    public async Task A_camera_clock_that_is_off_stays_near_the_server_clock_for_thirty_days()
    {
        foreach ((int ppmFast, DriftingCamera camera) in await ThirtyDaysOfEach(20, -20, 100, -100))
        {
            Assert.True(camera.Jumps == 0, $"{ppmFast} ppm: {camera.Jumps} jumps.");
            Assert.True(camera.WorstDrift <= NearTheClock, $"{ppmFast} ppm: {camera.WorstDrift} from the clock at worst.");

            // Left alone it would be this far off by now: 52 s at 20 ppm, 259 s at 100 ppm. The slew took all of it but the deadband.
            long uncorrected = ThirtyDays * DriftingCamera.FrameTicks * ppmFast / 1_000_000;
            Assert.True(
                Math.Abs(-camera.TotalSlew - uncorrected) <= Ticks(NearTheClock),
                $"{ppmFast} ppm: slewed by {camera.TotalSlew} ticks, against {uncorrected} of drift.");
        }
    }

    [Theory]
    [InlineData(500)]
    [InlineData(-500)]
    public void A_camera_clock_that_is_off_by_exactly_the_slew_rate_is_still_held(int ppmFast)
    {
        var camera = new DriftingCamera(Jitter);

        camera.Run(FramesPerDay, DriftingCamera.FrameOfCameraFastBy(ppmFast));

        Assert.Equal(0, camera.Jumps);
        Assert.InRange(camera.WorstDrift, TimeSpan.Zero, NearTheClock);
    }

    [Fact]
    public async Task A_camera_clock_further_off_than_the_slew_rate_is_followed_a_second_from_the_clock()
    {
        foreach ((int ppmFast, DriftingCamera camera) in await ThirtyDaysOfEach(1000, -1000))
        {
            // 1000 ppm for thirty days is 2592 s. Past a second of drift the slew grows by 2 % a second, so it matches the
            // 1000 ppm 25 ms past that second: everything else is taken back, never in a step.
            Assert.True(camera.Jumps == 0, $"{ppmFast} ppm: {camera.Jumps} jumps.");
            Assert.True(camera.Following, $"{ppmFast} ppm: the drift never reached a second.");
            Assert.True(
                camera.Last.Drift.Duration() >= TimeSpan.FromSeconds(1) && camera.Last.Drift.Duration() <= TimeSpan.FromSeconds(1.1),
                $"{ppmFast} ppm: {camera.Last.Drift} from the clock, expected a second and 25 ms.");
            Assert.Equal(Math.Sign(ppmFast), Math.Sign(camera.Last.Drift.Ticks));

            long uncorrected = ThirtyDays * DriftingCamera.FrameTicks * ppmFast / 1_000_000;
            Assert.True(
                Math.Abs(-camera.TotalSlew - uncorrected) <= Ticks(TimeSpan.FromSeconds(1.1)),
                $"{ppmFast} ppm: slewed by {camera.TotalSlew} ticks, against {uncorrected} of drift.");
        }
    }

    [Fact]
    public void A_camera_on_time_is_not_slewed_by_jitter_alone()
    {
        var camera = new DriftingCamera(Jitter);

        camera.Run(FramesPerDay);

        Assert.Equal(0, camera.FramesSlewed);
        Assert.Equal(DriftingCamera.Start.AddTicks(FramesPerDay * DriftingCamera.FrameTime), camera.Last.Time.ToUtc());
    }

    [Fact]
    public void A_camera_that_pauses_and_goes_on_with_the_next_timestamp_is_brought_back_without_a_jump()
    {
        var camera = new DriftingCamera(Jitter);
        camera.Run(1_000);

        // Three seconds without a frame, and the next frame is stamped as if nothing happened.
        TimelineSample after = camera.Next(DriftingCamera.FrameTime + (3 * TimeSpan.TicksPerSecond));

        Assert.False(after.Jumped);
        Assert.InRange(after.Drift.TotalMilliseconds, -3_035, -2_965);

        // 2.8 s at 500 ppm is 5,600 s. The timeline is pushed on for that long and then left alone.
        camera.Run(5_500 * FramesPerSecond);
        Assert.InRange(camera.Last.Drift.TotalMilliseconds, -330, -200);
        camera.Run(300 * FramesPerSecond);
        camera.ForgetWorstDrift();
        long slewed = camera.FramesSlewed;
        camera.Run(FramesPerDay / 24);

        Assert.Equal(0, camera.Jumps);
        Assert.InRange(camera.WorstDrift, TimeSpan.Zero, NearTheClock);
        Assert.InRange(camera.TotalSlew, Ticks(TimeSpan.FromMilliseconds(2_750)), Ticks(TimeSpan.FromMilliseconds(2_850)));
        Assert.InRange(camera.FramesSlewed - slewed, 0, 100);
    }

    [Fact]
    public void A_camera_that_pauses_and_counts_the_pause_in_its_timestamps_stays_on_the_clock()
    {
        var camera = new DriftingCamera();
        camera.Run(1_000);

        // Under the five seconds that make a jump on the timeline: the step is the camera's own, unchanged.
        TimelineSample after = camera.Next(3 * TimeSpan.TicksPerSecond, rtpStep: 3 * 90_000);
        camera.Run(10_000);

        Assert.False(after.Jumped);
        Assert.Equal(TimeSpan.Zero, after.Drift);
        Assert.Equal(0, camera.Jumps);
        Assert.Equal(0, camera.FramesSlewed);
    }

    [Fact]
    public void A_server_clock_that_leaps_ahead_is_caught_up_with_slowly()
    {
        // The box was suspended for two seconds, or a virtual machine was moved: the clock is suddenly ahead of every stream.
        var camera = new DriftingCamera(Jitter);
        camera.Run(1_000);
        camera.Time.Advance(TimeSpan.FromSeconds(2));

        camera.Run(3_700 * FramesPerSecond);
        camera.ForgetWorstDrift();
        camera.Run(1_000 * FramesPerSecond);

        Assert.Equal(0, camera.Jumps);
        Assert.InRange(camera.WorstDrift, TimeSpan.Zero, NearTheClock);
        Assert.InRange(camera.TotalSlew, Ticks(TimeSpan.FromMilliseconds(1_750)), Ticks(TimeSpan.FromMilliseconds(1_850)));
    }

    [Fact]
    public void Two_seconds_of_frames_that_arrive_at_once_are_given_back_slowly()
    {
        // A camera that empties a buffer: fifty frames in fifty milliseconds. The timeline is two seconds ahead of the clock.
        var camera = new DriftingCamera();
        camera.Run(1_000);
        camera.Run(50, serverTicks: Millisecond);
        Assert.InRange(camera.Last.Drift.TotalMilliseconds, 1_940, 1_960);

        camera.Run(3_600 * FramesPerSecond);
        camera.ForgetWorstDrift();
        camera.Run(1_000 * FramesPerSecond);

        Assert.Equal(0, camera.Jumps);
        Assert.InRange(camera.WorstDrift, TimeSpan.Zero, NearTheClock);
        Assert.InRange(camera.TotalSlew, -Ticks(TimeSpan.FromMilliseconds(1_760)), -Ticks(TimeSpan.FromMilliseconds(1_740)));
    }

    [Fact]
    public void A_network_stall_that_is_made_up_for_moves_the_timeline_by_a_few_milliseconds_at_most()
    {
        // Nothing arrives for three seconds, then everything that was held up arrives at once. No time was
        // lost, so there is nothing to correct; smoothing sees the late frames for a few seconds all the same.
        var camera = new DriftingCamera();
        camera.Run(1_000);
        camera.Next(3 * TimeSpan.TicksPerSecond);
        camera.Run(74, serverTicks: 0);
        Assert.InRange(camera.Last.Drift, TimeSpan.Zero, TimeSpan.FromMilliseconds(2));

        camera.Run(FramesPerDay / 24);

        Assert.Equal(0, camera.Jumps);
        Assert.InRange(camera.TotalSlew, 0, Ticks(TimeSpan.FromMilliseconds(5)));
        Assert.InRange(camera.Last.Drift, TimeSpan.Zero, TimeSpan.FromMilliseconds(5));
    }

    [Fact]
    public void A_reconnect_in_the_middle_of_a_slew_anchors_to_the_clock_and_forgets_the_slew()
    {
        var camera = new DriftingCamera();
        long frame = DriftingCamera.FrameOfCameraFastBy(1000);
        camera.Run(10 * 60 * FramesPerSecond, frame);
        long slewed = camera.FramesSlewed;
        Assert.True(slewed > 0, "The slew never started.");
        Assert.True(camera.Last.Drift > StreamTimeline.DriftDeadband);

        TimelineSample first = camera.Reconnect(TimeSpan.FromSeconds(3), firstRtp: 77);

        Assert.True(first.Jumped);
        Assert.Equal(camera.Now, first.Time);
        Assert.Equal(TimeSpan.Zero, first.Drift);

        // The new session starts with no drift, smoothed or owed: the camera's own steps until 200 ms have built up again.
        camera.Run(4_000, frame);
        Assert.Equal(1, camera.Jumps);
        Assert.Equal(slewed, camera.FramesSlewed);
        camera.Run(4_000, frame);
        Assert.True(camera.FramesSlewed > slewed, "The slew did not start again.");
    }

    [Fact]
    public void A_reconnect_while_the_timeline_is_ahead_of_the_clock_still_moves_time_forward()
    {
        var camera = new DriftingCamera();
        camera.Run(10 * 60 * FramesPerSecond, DriftingCamera.FrameOfCameraFastBy(1000));
        MediaTime latest = camera.Last.Time;
        Assert.True(camera.Last.Drift > StreamTimeline.DriftDeadband);

        // The new session's first frame comes 50 ms later, while the timeline is more than 200 ms ahead.
        TimelineSample first = camera.Reconnect(TimeSpan.FromMilliseconds(50), firstRtp: 77);

        Assert.True(first.Jumped);
        Assert.Equal(latest.Ticks + 1, first.Time.Ticks);
        camera.Run(1_000);
        Assert.Equal(1, camera.Jumps);
    }

    [Theory]
    [InlineData(60 * 90_000)] // the camera's timestamps leap a minute ahead
    [InlineData(-100 * 90_000)] // the encoder restarts and its timestamps fall back
    public void A_real_jump_is_still_a_jump_while_the_timeline_is_slewing(int rtpStep)
    {
        var camera = new DriftingCamera();
        long frame = DriftingCamera.FrameOfCameraFastBy(1000);
        camera.Run(10 * 60 * FramesPerSecond, frame);
        Assert.True(camera.FramesSlewed > 0, "The slew never started.");
        Assert.Equal(0, camera.Jumps);

        TimelineSample jump = camera.Next(frame, unchecked((uint)rtpStep));

        Assert.True(jump.Jumped);
        camera.Run(1_000, frame);
        Assert.Equal(1, camera.Jumps);
    }

    [Fact]
    public void A_step_of_the_wall_clock_changes_nothing()
    {
        // NTP sets the box's clock back an hour, then forward five seconds. The unified clock runs on the
        // monotonic timer and does not see either, so the timeline has nothing to follow.
        var stepped = new DriftingCamera(Jitter);
        var steady = new DriftingCamera(Jitter);
        long frame = DriftingCamera.FrameOfCameraFastBy(100);
        for (int i = 0; i < 4 * 60 * 60 * FramesPerSecond; i++)
        {
            if (i == 100_000)
            {
                stepped.Time.StepWallClock(TimeSpan.FromHours(-1));
            }
            else if (i == 200_000)
            {
                stepped.Time.StepWallClock(TimeSpan.FromSeconds(5));
            }

            if (stepped.Next(frame) != steady.Next(frame))
            {
                Assert.Fail($"Frame {i} is at {stepped.Last} with the wall clock stepped and at {steady.Last} without.");
            }
        }

        Assert.Equal(0, stepped.Jumps);
        Assert.True(stepped.FramesSlewed > 0, "The slew never started.");
    }

    [Fact]
    public void Ten_years_on_one_anchor_do_not_overflow()
    {
        // One frame an hour, which is as far apart as the 32-bit timestamp lets two frames be told in order
        // with room to spare. The camera is 100 ppm fast: 0.36 s an hour, so the slew is at work throughout.
        var time = new SteppedTime(DriftingCamera.Start);
        var timeline = new StreamTimeline(new UnifiedClock(time), maxForwardGap: TimeSpan.FromHours(2));
        const uint Hour = 3_600 * 90_000;
        const int Hours = 10 * 365 * 24;
        uint rtp = 4_000_000_000;
        TimelineSample sample = timeline.Map(rtp);
        MediaTime previous = sample.Time;
        for (int i = 0; i < Hours; i++)
        {
            time.Advance(TimeSpan.FromHours(1) - TimeSpan.FromMilliseconds(360));
            rtp = unchecked(rtp + Hour);
            sample = timeline.Map(rtp);
            Assert.False(sample.Jumped);
            Assert.True(sample.Time > previous);
            Assert.InRange((sample.Time.Ticks - previous.Ticks) - Hour, -(Hour / 2_000) - 1, 0);
            previous = sample.Time;
        }

        // Uncorrected it would be 8.76 hours ahead. With one frame an hour the smoothing is sixty-four hours
        // behind, and what the camera gains in that time, 23 s, is how far the timeline settles from the clock.
        Assert.InRange(sample.Drift, TimeSpan.Zero, TimeSpan.FromSeconds(24));
    }

    [Fact]
    public void After_a_reordered_frame_the_next_frame_is_still_later_than_every_frame_before()
    {
        // The timeline is ahead of the clock and being held back when a frame arrives late, out of order.
        // The step that may be shortened is the one from the latest time handed out, not from that late frame.
        var time = new ManualTimeProvider(DriftingCamera.Start);
        var timeline = new StreamTimeline(new UnifiedClock(time));
        uint rtp = 1_000;
        timeline.Map(rtp);
        TimelineSample latest = default;
        for (int i = 0; i < 100; i++)
        {
            rtp += DriftingCamera.FrameTicks;
            latest = timeline.Map(rtp);
        }

        Assert.True(latest.Drift > StreamTimeline.DriftDeadband);

        TimelineSample reordered = timeline.Map(rtp - 80_000);
        TimelineSample next = timeline.Map(rtp + 1);

        Assert.False(reordered.Jumped);
        Assert.True(reordered.Time < latest.Time);
        Assert.False(next.Jumped);
        Assert.Equal(latest.Time.Ticks + 1, next.Time.Ticks);
    }

    [Fact]
    public void A_step_of_one_tick_is_never_taken_away()
    {
        // Ahead of the clock and held back, and then timestamps that move one tick at a time: the slew
        // that such steps pay for comes to a whole tick every two thousand of them, and may not be taken from one.
        var time = new ManualTimeProvider(DriftingCamera.Start);
        var timeline = new StreamTimeline(new UnifiedClock(time));
        uint rtp = 1_000;
        MediaTime previous = timeline.Map(rtp).Time;
        for (int i = 0; i < 100; i++)
        {
            rtp += DriftingCamera.FrameTicks;
            previous = timeline.Map(rtp).Time;
        }

        for (int i = 0; i < 10_000; i++)
        {
            TimelineSample sample = timeline.Map(++rtp);
            Assert.Equal(previous.Ticks + 1, sample.Time.Ticks);
            previous = sample.Time;
        }
    }

    [Fact]
    public void A_stream_on_another_clock_rate_is_slewed_in_timeline_ticks()
    {
        // G.711 audio: 8,000 Hz, a packet every 20 ms. The camera is 1000 ppm fast.
        var time = new SteppedTime(DriftingCamera.Start);
        var timeline = new StreamTimeline(new UnifiedClock(time), clockRate: 8_000);
        uint rtp = 0;
        MediaTime previous = timeline.Map(rtp).Time;
        long slewed = 0;
        TimelineSample sample = default;
        for (int i = 0; i < 60 * 60 * 50; i++)
        {
            time.Advance(199_800);
            rtp += 160;
            sample = timeline.Map(rtp);
            long change = sample.Time.Ticks - previous.Ticks - 1_800;

            // 500 ppm of a packet is under a tick; past a second of drift the slew may grow to 10 % of it, 180 ticks.
            Assert.InRange(change, sample.Drift > StreamTimeline.FollowFrom - TimeSpan.FromMilliseconds(5) ? -181 : -1, 0);
            slewed -= change;
            previous = sample.Time;
        }

        // An hour at 1000 ppm gains 3.6 s. All of it is taken back but the second and 25 ms where the grown slew matches it.
        Assert.InRange(sample.Drift.TotalMilliseconds, 1_000, 1_100);
        Assert.InRange(slewed, Ticks(TimeSpan.FromMilliseconds(2_500)), Ticks(TimeSpan.FromMilliseconds(2_600)));
    }
}
