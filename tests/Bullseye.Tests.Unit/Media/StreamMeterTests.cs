using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Media;

public class StreamMeterTests
{
    private const long Second = MediaTime.ClockRate;

    private static AccessUnit Unit(long ticks, bool key, int bytes) => new(new MediaTime(ticks), key, new byte[bytes]);

    /// <summary>Adds <paramref name="seconds"/> of video: <paramref name="fps"/> frames a second, a keyframe every <paramref name="gopFrames"/>.</summary>
    private static StreamMeter Fed(double seconds, int fps, int gopFrames, int keyBytes, int deltaBytes, TimeSpan? window = null)
    {
        var meter = new StreamMeter(window);
        int frames = (int)(seconds * fps);
        for (int i = 0; i <= frames; i++)
        {
            bool key = i % gopFrames == 0;
            meter.Add(Unit(i * Second / fps, key, key ? keyBytes : deltaBytes));
        }

        return meter;
    }

    [Fact]
    public void Before_any_frame_nothing_is_known()
    {
        Assert.Equal(new StreamMeasurement(null, null, null, 0, 0, null), new StreamMeter().Read());
    }

    [Fact]
    public void One_frame_gives_counts_and_no_rates()
    {
        var meter = new StreamMeter();
        meter.Add(Unit(0, true, 100));

        Assert.Equal(new StreamMeasurement(null, null, null, 1, 1, new MediaTime(0)), meter.Read());
    }

    [Fact]
    public void Frame_rate_gop_and_bitrate_come_from_the_frames()
    {
        // 25 fps, a keyframe every 50 frames (2 s), 10,000-byte keyframes and 1,000-byte deltas.
        StreamMeasurement measured = Fed(seconds: 8, fps: 25, gopFrames: 50, keyBytes: 10_000, deltaBytes: 1_000).Read();

        Assert.Equal(25, measured.FramesPerSecond!.Value, precision: 3);
        Assert.Equal(2, measured.GopSeconds!.Value, precision: 3);
        // Per 2 s: one keyframe and 49 deltas = 59,000 bytes = 236,000 bits a second.
        Assert.InRange(measured.BitsPerSecond!.Value, 225_000, 247_000);
        Assert.Equal(201, measured.Frames);
        Assert.Equal(5, measured.Keyframes);
    }

    /// <summary>
    /// A camera that has just been woken hands over its first group of pictures at once (a second of it within 47 ms) or late. The rate is
    /// read from the times its frames carry, so the first second already measures what the camera sends.
    /// </summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 47)]
    [InlineData(0, 1000)]
    [InlineData(1500, 47)]
    public void The_first_second_measures_the_cameras_rate_however_it_arrives(int afterTheFirst, int spreadOver)
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var timeline = new StreamTimeline(new UnifiedClock(time));
        var meter = new StreamMeter();
        for (uint i = 0; i <= 25; i++)
        {
            meter.Add(new AccessUnit(timeline.Map(unchecked(4_294_960_000u + (i * 3600)), i % 25 == 0).Time, i % 25 == 0, new byte[100]));
            time.Advance(TimeSpan.FromMilliseconds((i == 0 ? afterTheFirst : 0) + (spreadOver / 25.0)));
        }

        Assert.InRange(meter.Read().FramesPerSecond!.Value, 24.95, 25.05);
    }

    [Fact]
    public void A_slow_camera_is_measured_too()
    {
        // 6 fps and a keyframe every 8 s, as one of the surveyed cameras sends.
        StreamMeasurement measured = Fed(seconds: 40, fps: 6, gopFrames: 48, keyBytes: 50_000, deltaBytes: 2_000, TimeSpan.FromSeconds(60)).Read();

        Assert.Equal(6, measured.FramesPerSecond!.Value, precision: 3);
        Assert.Equal(8, measured.GopSeconds!.Value, precision: 3);
    }

    [Fact]
    public void A_gop_longer_than_the_window_is_still_measured()
    {
        // 8 s between keyframes in a 4 s window: the two newest keyframes are kept anyway.
        StreamMeasurement measured = Fed(seconds: 40, fps: 6, gopFrames: 48, keyBytes: 50_000, deltaBytes: 2_000, TimeSpan.FromSeconds(4)).Read();

        Assert.Equal(8, measured.GopSeconds!.Value, precision: 3);
        Assert.Equal(6, measured.FramesPerSecond!.Value, precision: 3);
    }

    [Fact]
    public void Until_two_keyframes_were_seen_the_gop_is_unknown()
    {
        StreamMeasurement measured = Fed(seconds: 1, fps: 25, gopFrames: 50, keyBytes: 10_000, deltaBytes: 1_000).Read();

        Assert.Null(measured.GopSeconds);
        Assert.NotNull(measured.FramesPerSecond);
    }

    [Fact]
    public void Only_the_window_counts_so_a_change_shows()
    {
        var meter = new StreamMeter(TimeSpan.FromSeconds(4));
        for (int i = 0; i < 250; i++)
        {
            meter.Add(Unit(i * Second / 25, i % 25 == 0, 1_000));
        }

        // The camera is set to 10 fps: after more than a window, that is what is measured.
        long from = 250 * Second / 25;
        for (int i = 0; i <= 60; i++)
        {
            meter.Add(Unit(from + (i * Second / 10), i % 10 == 0, 1_000));
        }

        Assert.Equal(10, meter.Read().FramesPerSecond!.Value, precision: 3);
        Assert.Equal(311, meter.Read().Frames);
    }

    [Fact]
    public void A_step_backward_starts_the_window_over_and_never_gives_a_negative_rate()
    {
        var meter = new StreamMeter();
        meter.Add(Unit(10 * Second, true, 1_000));
        meter.Add(Unit(11 * Second, false, 1_000));
        meter.Add(Unit(2 * Second, true, 1_000));

        StreamMeasurement measured = meter.Read();

        Assert.Null(measured.FramesPerSecond);
        Assert.Null(measured.BitsPerSecond);
        Assert.Null(measured.GopSeconds);
        Assert.Equal(3, measured.Frames);
    }

    [Fact]
    public void Resetting_forgets_the_rates_and_keeps_counting_from_zero()
    {
        StreamMeter meter = Fed(seconds: 4, fps: 25, gopFrames: 25, keyBytes: 1_000, deltaBytes: 100);

        meter.Reset();

        Assert.Equal(new StreamMeasurement(null, null, null, 0, 0, null), meter.Read());
    }

    [Fact]
    public void Frames_at_one_time_do_not_restart_the_window()
    {
        var meter = new StreamMeter();
        meter.Add(Unit(0, true, 100));
        meter.Add(Unit(Second, false, 100));
        meter.Add(Unit(Second, false, 100));
        meter.Add(Unit(Second, false, 100));

        StreamMeasurement measured = meter.Read();

        Assert.Equal(4, measured.Frames);
        // Four frames over one second: three intervals.
        Assert.Equal(3, measured.FramesPerSecond!.Value, precision: 3);
        // 300 bytes after the first, over one second.
        Assert.Equal(2_400, measured.BitsPerSecond!.Value, precision: 3);
    }

    [Fact]
    public void A_burst_at_one_time_gives_no_rate_and_no_division_by_zero()
    {
        var meter = new StreamMeter();
        for (int i = 0; i < 100_000; i++)
        {
            meter.Add(Unit(5 * Second, i % 30 == 0, 10));
        }

        StreamMeasurement measured = meter.Read();

        Assert.Null(measured.FramesPerSecond);
        Assert.Null(measured.BitsPerSecond);
        Assert.Null(measured.GopSeconds);
        Assert.Equal(100_000, measured.Frames);
        Assert.Equal(3_334, measured.Keyframes);
    }

    [Fact]
    public void A_burst_is_measured_by_its_stream_time_not_by_when_it_arrived()
    {
        // Two seconds of 25 fps video handed over in one go.
        StreamMeasurement measured = Fed(seconds: 2, fps: 25, gopFrames: 25, keyBytes: 1_000, deltaBytes: 100).Read();

        Assert.Equal(25, measured.FramesPerSecond!.Value, precision: 3);
        Assert.Equal(1, measured.GopSeconds!.Value, precision: 3);
    }

    [Fact]
    public void After_a_pause_longer_than_the_window_the_old_frames_are_not_averaged_in()
    {
        StreamMeter meter = Fed(seconds: 5, fps: 25, gopFrames: 25, keyBytes: 1_000, deltaBytes: 100);

        // The camera goes quiet for an hour and comes back.
        long back = 3_600 * Second;
        meter.Add(Unit(back, true, 1_000));

        StreamMeasurement measured = meter.Read();
        Assert.Null(measured.FramesPerSecond);
        Assert.Null(measured.BitsPerSecond);
        Assert.Null(measured.GopSeconds);
        Assert.Equal(127, measured.Frames);

        meter.Add(Unit(back + (Second / 25), false, 100));
        meter.Add(Unit(back + (2 * Second / 25), false, 100));
        Assert.Equal(25, meter.Read().FramesPerSecond!.Value, precision: 3);
    }

    [Fact]
    public void A_day_of_video_keeps_counting_and_keeps_the_rates()
    {
        var meter = new StreamMeter();
        byte[] delta = new byte[2_000];
        byte[] key = new byte[20_000];
        const long frames = 25L * 86_400;
        for (long i = 0; i <= frames; i++)
        {
            bool isKey = i % 50 == 0;
            meter.Add(new AccessUnit(new MediaTime(i * Second / 25), isKey, isKey ? key : delta));
        }

        StreamMeasurement measured = meter.Read();
        Assert.Equal(frames + 1, measured.Frames);
        Assert.Equal((frames / 50) + 1, measured.Keyframes);
        Assert.Equal(25, measured.FramesPerSecond!.Value, precision: 3);
        Assert.Equal(2, measured.GopSeconds!.Value, precision: 3);
        // 20,000 + 49 * 2,000 = 118,000 bytes per 2 s = 472,000 bits a second.
        Assert.InRange(measured.BitsPerSecond!.Value, 440_000, 500_000);
    }

    [Fact]
    public void Keyframes_on_every_frame_are_measured_too()
    {
        StreamMeasurement measured = Fed(seconds: 60, fps: 25, gopFrames: 1, keyBytes: 100, deltaBytes: 100, TimeSpan.FromMinutes(1)).Read();

        Assert.Equal(25, measured.FramesPerSecond!.Value, precision: 3);
        Assert.Equal(0.04, measured.GopSeconds!.Value, precision: 3);
        Assert.Equal(1_501, measured.Frames);
    }

    [Fact]
    public void A_window_that_is_not_usable_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StreamMeter(TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => new StreamMeter(TimeSpan.FromSeconds(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new StreamMeter(TimeSpan.MaxValue));
    }

    [Fact]
    public void The_time_of_the_newest_frame_is_reported_so_the_reader_can_tell_a_stale_measurement()
    {
        StreamMeter meter = Fed(seconds: 2, fps: 25, gopFrames: 25, keyBytes: 1_000, deltaBytes: 100);

        Assert.Equal(new MediaTime(2 * Second), meter.Read().LastFrame);
        meter.Reset();
        Assert.Null(meter.Read().LastFrame);
    }

    [Fact]
    public void No_pair_or_triple_of_times_makes_add_or_read_throw()
    {
        long[] times = [long.MinValue, long.MinValue + 5, -Second, 0, 1, Second, long.MaxValue - 5, long.MaxValue];
        foreach (long a in times)
        {
            foreach (long b in times)
            {
                foreach (long c in times)
                {
                    var meter = new StreamMeter(TimeSpan.FromHours(1));
                    foreach (long t in new[] { a, b, c })
                    {
                        meter.Add(Unit(t, t % 2 == 0, 10));
                        StreamMeasurement m = meter.Read();
                        Assert.True(m.FramesPerSecond is null or >= 0);
                        Assert.True(m.BitsPerSecond is null or >= 0);
                        Assert.True(m.GopSeconds is null or >= 0);
                    }
                }
            }
        }
    }

    [Fact]
    public void Times_that_alternate_between_the_extremes_never_throw()
    {
        var meter = new StreamMeter();
        for (int i = 0; i < 10_000; i++)
        {
            meter.Add(Unit(i % 2 == 0 ? long.MinValue + i : long.MaxValue - i, i % 3 == 0, 10));
            _ = meter.Read();
        }

        Assert.Equal(10_000, meter.Read().Frames);
    }

    [Fact]
    public void More_frames_than_the_cap_keep_the_recent_rate_not_the_whole_hour()
    {
        // A one-hour window, but only the newest StreamMeter.MaxFrames frames are held.
        var meter = new StreamMeter(TimeSpan.FromHours(1));
        long ticks = 0;
        for (int i = 0; i < 3_000; i++)
        {
            meter.Add(Unit(ticks, i % 30 == 0, 100));
            ticks += Second / 30;
        }

        for (int i = 0; i < 5_000; i++)
        {
            meter.Add(Unit(ticks, i % 60 == 0, 100));
            ticks += Second / 60;
        }

        StreamMeasurement measured = meter.Read();
        Assert.Equal(60, measured.FramesPerSecond!.Value, precision: 2);
        Assert.Equal(8_000, measured.Frames);
    }

    [Fact]
    public async Task Reading_while_a_thread_adds_always_gives_a_whole_measurement()
    {
        var meter = new StreamMeter(TimeSpan.FromSeconds(2));
        using var stop = new CancellationTokenSource();
        var failures = new System.Collections.Concurrent.ConcurrentQueue<string>();

        Task reader = Task.Run(() =>
        {
            long lastFrames = 0;
            while (!stop.IsCancellationRequested)
            {
                StreamMeasurement m = meter.Read();
                if (m.Frames < lastFrames)
                {
                    failures.Enqueue("frames went backward");
                }

                lastFrames = m.Frames;
                if (m.Keyframes > m.Frames)
                {
                    failures.Enqueue("more keyframes than frames");
                }

                if (m.FramesPerSecond is { } fps && Math.Abs(fps - 25) > 0.001)
                {
                    failures.Enqueue($"frame rate {fps}");
                }

                if (m.BitsPerSecond is { } bps && Math.Abs(bps - (8 * 25 * 100)) > 1)
                {
                    failures.Enqueue($"bitrate {bps}");
                }

                if (m.GopSeconds is { } gop && Math.Abs(gop - 1) > 0.001)
                {
                    failures.Enqueue($"gop {gop}");
                }
            }
        });

        for (int i = 0; i < 200_000; i++)
        {
            meter.Add(Unit(i * Second / 25, i % 25 == 0, 100));
        }

        await stop.CancelAsync();
        await reader;

        Assert.Empty(failures);
        Assert.Equal(200_000, meter.Read().Frames);
    }
}
