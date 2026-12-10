using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Media;

/// <summary>A camera whose media clock runs at the wrong rate: measured, corrected, and left alone when it is right.</summary>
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

        camera.Run(TimeSpan.FromSeconds(100));
        Assert.False(camera.Timeline.Correction.IsActive);
        camera.Run(TimeSpan.FromSeconds(60));

        Assert.Equal(ClockCorrectionMode.RateCorrected, camera.Timeline.Correction.Mode);
        Assert.InRange(camera.Timeline.Correction.MediaRate, 0.49, 0.51);
        (long frame, bool keyframe, TimelineSample sample, TimeSpan step) = Assert.Single(camera.Retimings);
        Assert.True(keyframe, $"frame {frame} is not a keyframe");
        Assert.False(sample.Jumped);

        // Before it, about 150 seconds of the camera's frames were stamped at half speed: half the real time, so the step is the other half.
        Assert.InRange(step.TotalSeconds, 55, 90);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(0.52)]
    [InlineData(0.25)]
    [InlineData(0.8)]
    public void After_the_first_window_a_slow_clock_keeps_pace_with_real_time(double mediaPerSecond)
    {
        var camera = new RateCamera(mediaPerSecond, jitter: TimeSpan.FromMilliseconds(150).Ticks);
        camera.Run(TimeSpan.FromSeconds(170));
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

    [Theory]
    [InlineData(0.5)]
    [InlineData(2.0)]
    public void A_broken_clock_is_found_on_a_busy_receiver_that_delivers_frames_up_to_two_seconds_late(double mediaPerSecond)
    {
        var camera = new RateCamera(mediaPerSecond, jitter: TimeSpan.FromSeconds(2).Ticks);

        camera.Run(TimeSpan.FromSeconds(400));

        Assert.Equal(ClockCorrectionMode.RateCorrected, camera.Timeline.Correction.Mode);
        Assert.InRange(camera.Timeline.Correction.MediaRate, mediaPerSecond * 0.9, mediaPerSecond * 1.1);
    }

    [Fact]
    public void A_clock_at_double_speed_never_steps_back_and_is_brought_to_the_clock_by_the_catch_up()
    {
        var camera = new RateCamera(2, jitter: TimeSpan.FromMilliseconds(100).Ticks);

        camera.Run(TimeSpan.FromSeconds(170));

        // The first stretch was stamped at double speed, so the timeline stands well ahead of the clock. The correction goes
        // on from where the time is (the rate camera checks that no frame is ever earlier than the one before it) and
        // follows the corrected rate from there.
        (long _, bool keyframe, TimelineSample sample, TimeSpan step) = Assert.Single(camera.Retimings);
        Assert.True(keyframe);
        Assert.InRange(camera.Timeline.Correction.MediaRate, 1.96, 2.04);
        Assert.True(step > TimeSpan.Zero && step < TimeSpan.FromMilliseconds(100), $"The step was {step.TotalSeconds} s.");
        // Ahead of the clock by more than a second the slew grew to 10 %: it gains 0.8 s a second, not 1, until the retime.
        Assert.InRange(sample.Drift.TotalSeconds, 90, 140);

        // Meanwhile the footage runs at the corrected rate, a little slower than real time (the catch-up is 10 %).
        MediaTime from = camera.Last.Time;
        TimeSpan behind = camera.Last.Drift;
        camera.Run(TimeSpan.FromMinutes(3));
        Assert.InRange(Elapsed(camera.Last.Time, from).TotalMinutes, 3 * 0.89, 3 * 0.91);
        Assert.InRange((behind - camera.Last.Drift).TotalSeconds, 15, 21);

        // Until it has caught up with the clock, after which it keeps pace with it.
        camera.Run(TimeSpan.FromMinutes(30));
        Assert.InRange(camera.Last.Drift.TotalSeconds, -1, 1);
        from = camera.Last.Time;
        camera.ForgetWorstDrift();
        camera.Run(TimeSpan.FromMinutes(2));
        Assert.InRange(Elapsed(camera.Last.Time, from).TotalMinutes, 2 * 0.99, 2 * 1.01);
        Assert.True(camera.WorstDrift < TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void A_corrected_stream_keeps_the_frame_spacing_of_the_camera()
    {
        var camera = new RateCamera(0.5);
        camera.Run(TimeSpan.FromSeconds(170));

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
        camera.Run(TimeSpan.FromSeconds(170));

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
        camera.Run(TimeSpan.FromSeconds(170));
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
        camera.Run(TimeSpan.FromSeconds(170));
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
        camera.Run(TimeSpan.FromSeconds(170));
        Assert.True(camera.Timeline.Correction.IsActive);

        camera.MediaPerSecond = 1;
        camera.Run(TimeSpan.FromMinutes(6));

        Assert.False(camera.Timeline.Correction.IsActive, camera.Timeline.Correction.ToString());
        Assert.True(camera.WorstDrift < TimeSpan.FromMinutes(3), camera.WorstDrift.ToString());

        // The time that ran ahead while the old rate was still applied is caught up (10 %), and then the stream keeps pace.
        camera.Run(TimeSpan.FromMinutes(40));
        MediaTime from = camera.Last.Time;
        camera.Run(TimeSpan.FromMinutes(1));
        Assert.InRange(Elapsed(camera.Last.Time, from).TotalSeconds, 59, 61);
    }

    [Fact]
    public void A_rate_that_keeps_changing_is_stamped_by_arrival_within_a_second_of_the_clock_and_always_forward()
    {
        var camera = new RateCamera(1, jitter: TimeSpan.FromMilliseconds(100).Ticks);
        var random = new Random(7);

        // The camera's clock runs at a new rate, from a quarter to three times real time, every 70 seconds (faster changes average out within the window and look like one rate).
        for (int segment = 0; segment < 16; segment++)
        {
            camera.MediaPerSecond = 0.25 + (random.NextDouble() * 2.75);
            camera.Run(TimeSpan.FromSeconds(70));
        }

        Assert.Equal(ClockCorrectionMode.ArrivalStamped, camera.Timeline.Correction.Mode);
        camera.ForgetWorstDrift();
        TimeSpan startDrift = camera.Last.Drift.Duration();
        MediaTime from = camera.Last.Time;
        camera.Run(TimeSpan.FromSeconds(30));

        // Within a second of the clock, or, when the time was far ahead of it from a fast stretch (it never steps back), going
        // on at half the pace until the clock has caught up: never further away than it was.
        TimeSpan limit = startDrift > TimeSpan.FromSeconds(1) ? startDrift + TimeSpan.FromSeconds(0.25) : TimeSpan.FromSeconds(1.01);
        Assert.True(camera.WorstDrift <= limit, $"{camera.WorstDrift.TotalSeconds} s from the clock, started at {startDrift.TotalSeconds} s, mode {camera.Timeline.Correction}");
        Assert.InRange(Elapsed(camera.Last.Time, from).TotalSeconds, startDrift > TimeSpan.FromSeconds(1) ? 14 : 29, 31);
    }

    [Fact]
    public void A_camera_that_settles_after_being_stamped_by_arrival_is_corrected_or_trusted_again()
    {
        var camera = new RateCamera(1, jitter: TimeSpan.FromMilliseconds(100).Ticks);
        var random = new Random(7);
        for (int segment = 0; segment < 16; segment++)
        {
            camera.MediaPerSecond = 0.25 + (random.NextDouble() * 2.75);
            camera.Run(TimeSpan.FromSeconds(70));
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
        camera.Run(TimeSpan.FromSeconds(170));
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

        camera.Run(TimeSpan.FromSeconds(170));

        (long frame, bool keyframe, _, _) = Assert.Single(camera.Retimings);
        Assert.True(keyframe, $"frame {frame}");
    }

    [Fact]
    public void The_audio_of_a_stream_follows_the_decision_of_its_video_and_never_measures_on_its_own()
    {
        var time = new SteppedTime(DriftingCamera.Start);
        var clock = new UnifiedClock(time);
        var video = new StreamTimeline(clock);
        var audio = new StreamTimeline(clock, clockRate: 16_000, leader: video);
        uint videoRtp = 1_000;
        uint audioRtp = 5_000;
        TimelineSample lastVideo = default;
        TimelineSample lastAudio = default;
        long videoSwitchAt = 0;
        long audioSwitchAt = 0;

        // Half speed for both tracks: 25 video frames a second, and 12.5 audio frames of 640 samples at 16 kHz (a frame every 80 ms of real time, 40 ms of media).
        for (int i = 0; i < 25 * 170; i++)
        {
            time.Advance(TimeSpan.FromMilliseconds(40));
            videoRtp += 1_800;
            lastVideo = video.Map(videoRtp, i % 25 == 0);
            if (lastVideo.Retimed)
            {
                videoSwitchAt = i;
            }

            if (i % 2 == 0)
            {
                audioRtp += 640;
                lastAudio = audio.Map(audioRtp);
                if (lastAudio.Retimed)
                {
                    audioSwitchAt = i;
                }
            }
        }

        // The audio changed after the video, at its next frame, to the same rate; it measured nothing.
        Assert.True(videoSwitchAt > 0 && audioSwitchAt >= videoSwitchAt && audioSwitchAt - videoSwitchAt <= 2);
        Assert.Equal(ClockCorrectionMode.RateCorrected, audio.Correction.Mode);
        Assert.Equal(video.Correction, audio.Correction);
        Assert.InRange(Math.Abs(lastVideo.Drift.TotalSeconds - lastAudio.Drift.TotalSeconds), 0, 0.3);
    }

    [Fact]
    public void A_new_audio_track_for_another_clock_rate_follows_the_same_video_at_once()
    {
        var time = new SteppedTime(DriftingCamera.Start);
        var clock = new UnifiedClock(time);
        var video = new StreamTimeline(clock);
        uint videoRtp = 1_000;
        for (int i = 0; i < 25 * 170; i++)
        {
            time.Advance(TimeSpan.FromMilliseconds(40));
            videoRtp += 1_800;
            video.Map(videoRtp, i % 25 == 0);
        }

        Assert.Equal(ClockCorrectionMode.RateCorrected, video.Correction.Mode);

        // The camera's audio starts, or changes its clock rate: a track made now takes the video's decision on its second frame.
        var audio = new StreamTimeline(clock, clockRate: 8_000, leader: video);
        uint audioRtp = 9_000;
        for (int i = 0; i < 20; i++)
        {
            time.Advance(TimeSpan.FromMilliseconds(40));
            audioRtp += 160;
            audio.Map(audioRtp);
        }

        Assert.Equal(video.Correction, audio.Correction);
        Assert.InRange(Math.Abs(audio.Map(audioRtp + 160).Drift.TotalSeconds), 0, 1);
    }

    [Theory]
    [InlineData(0.95)]
    [InlineData(0.92)]
    public void A_load_that_ramps_the_arrival_times_by_several_percent_is_never_corrected(double mediaPerSecond)
    {
        // A receiver that falls behind by 5 or 8 % more every second: a rate, to the fit, but not a broken camera.
        var camera = new RateCamera(mediaPerSecond, jitter: TimeSpan.FromMilliseconds(250).Ticks);

        camera.Run(TimeSpan.FromMinutes(20));

        Assert.False(camera.Timeline.Correction.IsActive);
        Assert.Empty(camera.Retimings);
    }

    [Fact]
    public void The_time_of_a_sender_report_follows_the_corrected_mapping()
    {
        var camera = new RateCamera(0.5);
        camera.Run(TimeSpan.FromSeconds(170));
        uint rtp = unchecked(3_000_000_000 + (uint)(camera.Frames * 1_800));

        MediaTime? at = camera.Timeline.TimeOf(rtp);

        Assert.NotNull(at);
        Assert.InRange(Math.Abs(camera.Last.Time.Ticks - at.Value.Ticks), 0, 4_000);
    }
}
