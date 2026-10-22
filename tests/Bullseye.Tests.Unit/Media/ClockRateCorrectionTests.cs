using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Media;

/// <summary>A camera whose media clock runs at the wrong rate (Task 69): measured, corrected, and left alone when it is right.</summary>
public class ClockRateCorrectionTests
{
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    private static TimeSpan Elapsed(MediaTime later, MediaTime earlier) => later.Since(earlier);

    [Fact]
    public void A_camera_with_the_right_clock_is_never_corrected_under_jitter_and_a_lag_of_a_second()
    {
        var camera = new RateCamera(1, jitter: TimeSpan.FromMilliseconds(900).Ticks);

        camera.Run(TimeSpan.FromMinutes(20));

        Assert.Equal(ClockCorrection.None, camera.Timeline.Correction);
        Assert.Empty(camera.Retimings);
        Assert.Equal(0, camera.Jumps);
    }

    [Theory]
    [InlineData(0.985)]
    [InlineData(1.015)]
    public void A_clock_within_two_percent_of_right_is_left_alone(double mediaPerSecond)
    {
        var camera = new RateCamera(mediaPerSecond, jitter: TimeSpan.FromMilliseconds(200).Ticks);

        camera.Run(TimeSpan.FromMinutes(10));

        Assert.False(camera.Timeline.Correction.IsActive);
        Assert.Empty(camera.Retimings);
    }

    // The pauses of the Task VFR stream: bursts of ten frames, steps of 2.04 to 3.64 s between them.
    private static readonly double[] SmartPauses = [2.04, 3.04, 3.64, 2.24, 2.44, 2.44, 0.6];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_smart_codec_that_pauses_for_seconds_is_not_taken_for_a_wrong_clock(bool burstsArriveTogether)
    {
        var camera = new RateCamera(1, jitter: TimeSpan.FromMilliseconds(30).Ticks, keyframeEvery: 50);

        // 20 minutes. A pause is a long step in both the wall time and the camera's own, and the clocks agree.
        int burst = 0;
        TimeSpan elapsed = TimeSpan.Zero;
        while (elapsed < TimeSpan.FromMinutes(20))
        {
            double pause = SmartPauses[burst++ % SmartPauses.Length];
            for (int frame = 0; frame < 10; frame++)
            {
                long wall = frame == 0 ? TimeSpan.FromSeconds(pause).Ticks : (burstsArriveTogether ? 0 : RateCamera.FrameWall);
                uint media = (uint)(frame == 0 ? pause * 90_000 : 3_600);
                if (burstsArriveTogether && frame == 9)
                {
                    // The camera sent the burst at the pace of its frames, and the network held it until its end.
                    wall = RateCamera.FrameWall * 9;
                }

                camera.Next(wall, media);
                elapsed += TimeSpan.FromTicks(wall);
            }
        }

        Assert.Equal(ClockCorrection.None, camera.Timeline.Correction);
        Assert.Empty(camera.Retimings);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4.5)]
    public void A_step_in_the_arrival_times_is_not_taken_for_a_wrong_clock(double seconds)
    {
        var camera = new RateCamera(1, jitter: TimeSpan.FromMilliseconds(100).Ticks);

        // The box is suspended, or a buffer upstream is emptied at once: the arrivals jump, the camera's clock does not.
        for (int step = 0; step < 3; step++)
        {
            camera.Run(TimeSpan.FromMinutes(5));
            camera.Time.Advance(TimeSpan.FromSeconds(seconds));
        }

        Assert.False(camera.Timeline.Correction.IsActive);
        Assert.Empty(camera.Retimings);
    }

    [Fact]
    public void A_clock_at_half_speed_is_found_in_the_first_window_and_corrected_at_a_keyframe()
    {
        var camera = new RateCamera(0.5, jitter: TimeSpan.FromMilliseconds(100).Ticks);

        camera.Run(TimeSpan.FromSeconds(60));
        Assert.False(camera.Timeline.Correction.IsActive);
        camera.Run(TimeSpan.FromSeconds(30));

        Assert.Equal(ClockCorrectionMode.RateCorrected, camera.Timeline.Correction.Mode);
        Assert.InRange(camera.Timeline.Correction.MediaRate, 0.49, 0.51);
        (long frame, bool keyframe, TimelineSample sample, TimeSpan step) = Assert.Single(camera.Retimings);
        Assert.True(keyframe, $"frame {frame} is not a keyframe");
        Assert.False(sample.Jumped);

        // Before it, 70 seconds of the camera's frames were stamped at half speed: about 35 s of time for 70 s of real time.
        Assert.InRange(step.TotalSeconds, 30, 40);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(0.52)]
    [InlineData(0.25)]
    [InlineData(0.8)]
    public void After_the_first_window_a_slow_clock_keeps_pace_with_real_time(double mediaPerSecond)
    {
        var camera = new RateCamera(mediaPerSecond, jitter: TimeSpan.FromMilliseconds(150).Ticks);
        camera.Run(TimeSpan.FromSeconds(100));
        Assert.Equal(ClockCorrectionMode.RateCorrected, camera.Timeline.Correction.Mode);
        MediaTime from = camera.Last.Time;
        camera.ForgetWorstDrift();

        camera.Run(TimeSpan.FromMinutes(5));

        // One minute of real time is a minute of time, within 2 %.
        double minutes = Elapsed(camera.Last.Time, from).TotalMinutes;
        Assert.InRange(minutes, 5 * 0.98, 5 * 1.02);
        Assert.True(camera.WorstDrift < TimeSpan.FromSeconds(1), $"The timeline was {camera.WorstDrift.TotalSeconds} s from the clock.");
        Assert.Single(camera.Retimings);
    }

    [Fact]
    public void A_clock_at_double_speed_steps_back_to_the_clock_once_and_then_keeps_pace()
    {
        var camera = new RateCamera(2, jitter: TimeSpan.FromMilliseconds(100).Ticks);

        camera.Run(TimeSpan.FromSeconds(100));

        (long _, bool keyframe, TimelineSample sample, TimeSpan step) = Assert.Single(camera.Retimings);
        Assert.True(keyframe);
        Assert.InRange(camera.Timeline.Correction.MediaRate, 1.96, 2.04);

        // 70 seconds of real time were stamped as 140: the timeline stood about 70 s ahead and is set back to the clock.
        Assert.True(step < -TimeSpan.FromSeconds(30), $"The step was {step.TotalSeconds} s.");
        Assert.InRange(sample.Drift.TotalMilliseconds, -100, 100);

        MediaTime from = camera.Last.Time;
        camera.ForgetWorstDrift();
        camera.Run(TimeSpan.FromMinutes(3));
        Assert.InRange(Elapsed(camera.Last.Time, from).TotalMinutes, 3 * 0.98, 3 * 1.02);
        Assert.True(camera.WorstDrift < TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void A_corrected_stream_keeps_the_frame_spacing_of_the_camera()
    {
        var camera = new RateCamera(0.5);
        camera.Run(TimeSpan.FromSeconds(100));

        var times = new List<long>();
        for (int i = 0; i < 100; i++)
        {
            times.Add(camera.Next().Time.Ticks);
        }

        // 40 ms of real time between frames, 3,600 ticks, whatever the camera's own 1,800 said.
        long[] steps = [.. times.Zip(times.Skip(1), (a, b) => b - a)];
        Assert.All(steps, step => Assert.InRange(step, 3_550, 3_650));
    }

    [Fact]
    public void A_change_of_rate_moves_the_time_without_a_step_and_never_back()
    {
        var camera = new RateCamera(0.5);
        camera.Run(TimeSpan.FromSeconds(100));

        // The camera's clock slows down for good, from half speed to 0.45.
        camera.MediaPerSecond = 0.45;
        MediaTime previous = camera.Last.Time;
        long worstStep = 0;
        long smallestStep = long.MaxValue;
        for (int i = 0; i < 25 * 300; i++)
        {
            MediaTime time = camera.Next().Time;
            worstStep = Math.Max(worstStep, time.Ticks - previous.Ticks);
            smallestStep = Math.Min(smallestStep, time.Ticks - previous.Ticks);
            previous = time;
        }

        // Frames 3,600 ticks apart on the clock; the rate is followed slowly, so no step is far from that.
        Assert.InRange(smallestStep, 3_000, 3_600);
        Assert.InRange(worstStep, 3_600, 4_300);
        Assert.InRange(camera.Timeline.Correction.MediaRate, 0.44, 0.46);
        Assert.Single(camera.Retimings);
    }

    [Fact]
    public void A_real_jump_of_a_corrected_stream_is_judged_on_the_corrected_step()
    {
        var camera = new RateCamera(0.5);
        camera.Run(TimeSpan.FromSeconds(100));
        Assert.True(camera.Timeline.Correction.IsActive);

        // 4 s of the camera's media is 8 s of time: over the 5 s limit, a jump. 2.4 s of media is 4.8 s of time: not.
        camera.Next(RateCamera.FrameWall, (uint)(2.4 * 90_000));
        Assert.Equal(0, camera.Jumps);
        camera.Next(RateCamera.FrameWall, (uint)(4 * 90_000));
        Assert.Equal(1, camera.Jumps);
        Assert.True(camera.Timeline.Correction.IsActive);
    }

    [Fact]
    public void A_reconnect_keeps_what_is_known_of_the_clock_and_does_not_retime_again()
    {
        var camera = new RateCamera(0.5);
        camera.Run(TimeSpan.FromSeconds(100));
        Assert.Single(camera.Retimings);

        camera.Timeline.Restart();
        camera.Time.Advance(TimeSpan.FromSeconds(20));
        camera.Run(TimeSpan.FromMinutes(2));

        Assert.Equal(ClockCorrectionMode.RateCorrected, camera.Timeline.Correction.Mode);
        Assert.Single(camera.Retimings);
        Assert.Equal(1, camera.Jumps);

        // The first frame after the reconnect is at the clock, and the stream goes on at real time from there.
        camera.ForgetWorstDrift();
        camera.Run(TimeSpan.FromMinutes(1));
        Assert.True(camera.WorstDrift < TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void A_clock_that_comes_right_is_let_go_after_a_couple_of_minutes()
    {
        var camera = new RateCamera(0.5);
        camera.Run(TimeSpan.FromSeconds(100));
        Assert.True(camera.Timeline.Correction.IsActive);

        camera.MediaPerSecond = 1;
        camera.Run(TimeSpan.FromMinutes(6));

        Assert.False(camera.Timeline.Correction.IsActive);
        Assert.True(camera.WorstDrift < TimeSpan.FromMinutes(1));
        MediaTime from = camera.Last.Time;
        camera.Run(TimeSpan.FromMinutes(1));
        Assert.InRange(Elapsed(camera.Last.Time, from).TotalSeconds, 59, 61);
    }

    [Fact]
    public void A_rate_that_keeps_changing_is_stamped_by_arrival_within_a_second_of_the_clock_and_always_forward()
    {
        var camera = new RateCamera(1, jitter: TimeSpan.FromMilliseconds(100).Ticks);
        var random = new Random(7);

        // The camera's clock runs at a new rate, from a quarter to three times real time, every 25 seconds.
        for (int segment = 0; segment < 40; segment++)
        {
            camera.MediaPerSecond = 0.25 + (random.NextDouble() * 2.75);
            camera.Run(TimeSpan.FromSeconds(25));
        }

        Assert.Equal(ClockCorrectionMode.ArrivalStamped, camera.Timeline.Correction.Mode);
        camera.ForgetWorstDrift();
        MediaTime from = camera.Last.Time;
        camera.Run(TimeSpan.FromSeconds(30));
        Assert.True(camera.WorstDrift <= TimeSpan.FromSeconds(1.01), $"{camera.WorstDrift.TotalSeconds} s from the clock");
        Assert.InRange(Elapsed(camera.Last.Time, from).TotalSeconds, 29, 31);
    }

    [Fact]
    public void A_camera_that_settles_after_being_stamped_by_arrival_is_corrected_or_trusted_again()
    {
        var camera = new RateCamera(1, jitter: TimeSpan.FromMilliseconds(100).Ticks);
        var random = new Random(7);
        for (int segment = 0; segment < 40; segment++)
        {
            camera.MediaPerSecond = 0.25 + (random.NextDouble() * 2.75);
            camera.Run(TimeSpan.FromSeconds(25));
        }

        Assert.Equal(ClockCorrectionMode.ArrivalStamped, camera.Timeline.Correction.Mode);

        camera.MediaPerSecond = 0.5;
        camera.Run(TimeSpan.FromMinutes(5));

        Assert.Equal(ClockCorrectionMode.RateCorrected, camera.Timeline.Correction.Mode);
        Assert.InRange(camera.Timeline.Correction.MediaRate, 0.49, 0.51);
    }

    [Fact]
    public void The_camera_setting_trusts_a_slow_clock_as_it_is()
    {
        var camera = new RateCamera(0.5, policy: TimestampPolicy.Camera);

        camera.Run(TimeSpan.FromMinutes(5));

        Assert.False(camera.Timeline.Correction.IsActive);
        Assert.Empty(camera.Retimings);
        Assert.Equal(0, camera.Jumps);
    }

    [Fact]
    public void The_arrival_setting_stamps_by_arrival_from_the_first_frame()
    {
        var camera = new RateCamera(0.5, jitter: TimeSpan.FromMilliseconds(100).Ticks, policy: TimestampPolicy.Arrival);

        camera.Run(TimeSpan.FromMinutes(2));

        Assert.Equal(ClockCorrectionMode.ArrivalStamped, camera.Timeline.Correction.Mode);
        MediaTime from = camera.Last.Time;
        camera.ForgetWorstDrift();
        camera.Run(TimeSpan.FromMinutes(1));
        Assert.InRange(Elapsed(camera.Last.Time, from).TotalSeconds, 59, 61);
        Assert.True(camera.WorstDrift <= TimeSpan.FromSeconds(1.01));
    }

    [Fact]
    public void The_setting_changed_while_the_stream_plays_takes_effect_at_the_next_keyframe()
    {
        var camera = new RateCamera(0.5);
        camera.Run(TimeSpan.FromSeconds(100));
        Assert.True(camera.Timeline.Correction.IsActive);

        camera.Timeline.Policy = TimestampPolicy.Camera;
        camera.Run(TimeSpan.FromSeconds(5));

        Assert.False(camera.Timeline.Correction.IsActive);
        Assert.Equal(2, camera.Retimings.Count);
        Assert.True(camera.Retimings[1].Keyframe);

        // The camera's clock as it is again: half speed.
        MediaTime from = camera.Last.Time;
        camera.Run(TimeSpan.FromMinutes(1));
        Assert.InRange(Elapsed(camera.Last.Time, from).TotalSeconds, 29, 31);
    }

    [Fact]
    public void The_change_waits_for_a_keyframe_however_long_the_group_of_pictures()
    {
        var camera = new RateCamera(0.5, keyframeEvery: 25 * 12);

        camera.Run(TimeSpan.FromSeconds(100));

        (long frame, bool keyframe, _, _) = Assert.Single(camera.Retimings);
        Assert.True(keyframe, $"frame {frame}");
    }

    [Fact]
    public void An_audio_timeline_is_measured_on_its_own_clock_rate()
    {
        var time = new SteppedTime(DriftingCamera.Start);
        var timeline = new StreamTimeline(new UnifiedClock(time), clockRate: 16_000);
        uint rtp = 12_345;
        MediaTime from = default;

        // AAC at 16 kHz: a frame of 1,024 samples every 64 ms of the camera's media time, which runs at half speed,
        // so one every 128 ms of real time.
        for (int i = 0; i < 1_200; i++)
        {
            time.Advance(TimeSpan.FromMilliseconds(128));
            rtp = unchecked(rtp + 1_024);
            TimelineSample sample = timeline.Map(rtp);
            if (i == 900)
            {
                from = sample.Time;
            }
        }

        Assert.Equal(ClockCorrectionMode.RateCorrected, timeline.Correction.Mode);
        Assert.InRange(timeline.Correction.MediaRate, 0.49, 0.51);
        TimelineSample last = timeline.Map(unchecked(rtp + 1_024));
        Assert.InRange(last.Drift.TotalMilliseconds, -1_000, 1_000);
        Assert.True(last.Time > from);
    }

    [Fact]
    public void Audio_and_video_of_one_slow_camera_are_set_to_the_same_instant_when_correction_starts()
    {
        var time = new SteppedTime(DriftingCamera.Start);
        var clock = new UnifiedClock(time);
        var video = new StreamTimeline(clock);
        var audio = new StreamTimeline(clock, clockRate: 16_000);
        uint videoRtp = 1_000;
        uint audioRtp = 5_000;
        TimelineSample lastVideo = default;
        TimelineSample lastAudio = default;
        var switches = new List<TimeSpan>();

        // Half speed for both tracks: 25 video frames a second, and 12.5 audio frames of 1,024 samples at 16 kHz.
        for (int i = 0; i < 25 * 110; i++)
        {
            time.Advance(TimeSpan.FromMilliseconds(40));
            videoRtp += 1_800;
            lastVideo = video.Map(videoRtp, i % 25 == 0);
            if (lastVideo.Retimed)
            {
                switches.Add(lastVideo.Drift);
            }

            if (i % 2 == 0)
            {
                audioRtp += 1_024;
                lastAudio = audio.Map(audioRtp);
                if (lastAudio.Retimed)
                {
                    switches.Add(lastAudio.Drift);
                }
            }
        }

        // Each track is set on the fitted line, which is at the clock here: within 100 ms of it, both, and so of each other.
        Assert.Equal(2, switches.Count);
        Assert.All(switches, drift => Assert.InRange(drift.TotalMilliseconds, -100, 1));
        Assert.InRange(Math.Abs(lastVideo.Drift.TotalSeconds - lastAudio.Drift.TotalSeconds), 0, 0.3);
    }

    [Fact]
    public void A_track_made_again_for_another_clock_rate_keeps_what_was_learnt_of_the_camera_clock()
    {
        var time = new SteppedTime(DriftingCamera.Start);
        var clock = new UnifiedClock(time);
        var first = new StreamTimeline(clock, clockRate: 8_000);
        uint rtp = 100;
        for (int i = 0; i < 25 * 100; i++)
        {
            time.Advance(TimeSpan.FromMilliseconds(40));
            rtp += 160;
            first.Map(rtp);
        }

        Assert.Equal(ClockCorrectionMode.RateCorrected, first.Correction.Mode);

        // The camera's audio changes to 16 kHz; the camera's clock is the same one.
        var second = new StreamTimeline(clock, clockRate: 16_000);
        second.InheritCorrection(first.Correction);
        uint next = 9_000;
        for (int i = 0; i < 50; i++)
        {
            time.Advance(TimeSpan.FromMilliseconds(40));
            next += 320;
            second.Map(next);
        }

        Assert.Equal(ClockCorrectionMode.RateCorrected, second.Correction.Mode);
        Assert.InRange(second.Correction.MediaRate, 0.49, 0.51);
        Assert.InRange(Math.Abs(second.Map(next + 320).Drift.TotalSeconds), 0, 1);
    }

    [Fact]
    public void The_time_of_a_sender_report_follows_the_corrected_mapping()
    {
        var camera = new RateCamera(0.5);
        camera.Run(TimeSpan.FromSeconds(100));
        uint rtp = unchecked(3_000_000_000 + (uint)(camera.Frames * 1_800));

        MediaTime? at = camera.Timeline.TimeOf(rtp);

        Assert.NotNull(at);
        Assert.InRange(Math.Abs(camera.Last.Time.Ticks - at.Value.Ticks), 0, 4_000);
    }
}
