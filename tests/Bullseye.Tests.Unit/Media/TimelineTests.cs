using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Media;

public class RtpTimestampUnwrapperTests
{
    [Fact]
    public void The_first_value_is_returned_as_is()
    {
        Assert.Equal(123_456, new RtpTimestampUnwrapper().Unwrap(123_456));
    }

    [Fact]
    public void Crossing_the_32_bit_wrap_keeps_counting_up()
    {
        var unwrapper = new RtpTimestampUnwrapper();
        uint beforeWrap = uint.MaxValue - 1_799;

        long first = unwrapper.Unwrap(beforeWrap);
        long second = unwrapper.Unwrap(unchecked(beforeWrap + 3_600));

        Assert.Equal(first + 3_600, second);
        Assert.True(second > uint.MaxValue);
    }

    [Fact]
    public void A_reordered_frame_steps_back()
    {
        var unwrapper = new RtpTimestampUnwrapper();
        unwrapper.Unwrap(10_000);
        unwrapper.Unwrap(17_200);

        Assert.Equal(13_600, unwrapper.Unwrap(13_600));
    }

    [Fact]
    public void A_day_of_25_fps_video_crosses_the_wrap_and_stays_exact()
    {
        var unwrapper = new RtpTimestampUnwrapper();
        const int Frames = 24 * 60 * 60 * 25;
        uint rtp = 4_000_000_000;
        long first = unwrapper.Unwrap(rtp);
        long last = first;

        for (int i = 1; i < Frames; i++)
        {
            rtp = unchecked(rtp + 3_600);
            last = unwrapper.Unwrap(rtp);
        }

        Assert.Equal(first + (3_600L * (Frames - 1)), last);
    }
}

public class UnifiedClockTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Starts_at_the_wall_clock_and_follows_elapsed_time()
    {
        var time = new ManualTimeProvider(Start);
        var clock = new UnifiedClock(time);

        time.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal(Start.AddSeconds(10), clock.Now.ToUtc());
    }

    [Fact]
    public void A_wall_clock_step_back_does_not_move_the_timeline()
    {
        var time = new ManualTimeProvider(Start);
        var clock = new UnifiedClock(time);
        time.Advance(TimeSpan.FromSeconds(10));

        time.StepWallClock(TimeSpan.FromHours(-1));

        Assert.Equal(Start.AddSeconds(10), clock.Now.ToUtc());
    }
}

public class StreamTimelineTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(40);

    private readonly ManualTimeProvider _time = new(Start);

    private StreamTimeline NewTimeline(int clockRate = MediaTime.ClockRate) => new(new UnifiedClock(_time), clockRate);

    [Fact]
    public void The_first_packet_is_anchored_to_the_clock()
    {
        TimelineSample sample = NewTimeline().Map(123_456);

        Assert.Equal(Start, sample.Time.ToUtc());
        Assert.False(sample.Jumped);
        Assert.Equal(TimeSpan.Zero, sample.Drift);
    }

    [Fact]
    public void The_time_of_a_timestamp_is_what_a_frame_with_it_would_get_and_moves_nothing()
    {
        StreamTimeline timeline = NewTimeline();
        Assert.Null(timeline.TimeOf(1_000));
        timeline.Map(1_000);
        _time.Advance(TimeSpan.FromMilliseconds(55));

        // A sender report for a timestamp two frames on, and one for a frame already past.
        MediaTime? ahead = timeline.TimeOf(1_000 + 7_200);
        MediaTime? behind = timeline.TimeOf(unchecked((uint)(1_000 - 3_600)));

        Assert.Equal(Start + (2 * Frame), ahead?.ToUtc());
        Assert.Equal(Start - Frame, behind?.ToUtc());
        // The frame that really comes next is mapped as if nobody had asked.
        Assert.Equal(Start + Frame, timeline.Map(1_000 + 3_600).Time.ToUtc());
        Assert.Equal(Start + (2 * Frame), timeline.TimeOf(1_000 + 7_200)?.ToUtc());
    }

    [Fact]
    public void The_time_of_a_timestamp_crosses_the_32_bit_wrap()
    {
        StreamTimeline timeline = NewTimeline();
        uint beforeWrap = uint.MaxValue - 1_799;
        timeline.Map(beforeWrap);

        Assert.Equal(Start + Frame, timeline.TimeOf(unchecked(beforeWrap + 3_600))?.ToUtc());
    }

    [Fact]
    public void After_a_restart_no_timestamp_has_a_time_until_the_new_session_is_anchored()
    {
        StreamTimeline timeline = NewTimeline();
        timeline.Map(1_000);
        timeline.Restart();

        Assert.Null(timeline.TimeOf(500_000));
        _time.Advance(TimeSpan.FromSeconds(3));
        timeline.Map(500_000);
        Assert.Equal(Start + TimeSpan.FromSeconds(3), timeline.TimeOf(500_000)?.ToUtc());
    }

    [Fact]
    public void Time_advances_by_the_rtp_delta_not_by_arrival_time()
    {
        StreamTimeline timeline = NewTimeline();
        timeline.Map(1_000);
        _time.Advance(TimeSpan.FromMilliseconds(55));

        TimelineSample sample = timeline.Map(1_000 + 3_600);

        Assert.Equal(Start + Frame, sample.Time.ToUtc());
        Assert.Equal(TimeSpan.FromMilliseconds(-15), sample.Drift);
        Assert.False(sample.Jumped);
    }

    [Fact]
    public void Crossing_the_32_bit_wrap_is_not_a_jump()
    {
        StreamTimeline timeline = NewTimeline();
        uint beforeWrap = uint.MaxValue - 1_799;
        timeline.Map(beforeWrap);
        _time.Advance(Frame);

        TimelineSample sample = timeline.Map(unchecked(beforeWrap + 3_600));

        Assert.False(sample.Jumped);
        Assert.Equal(Start + Frame, sample.Time.ToUtc());
    }

    [Fact]
    public void A_day_of_frames_never_jumps()
    {
        StreamTimeline timeline = NewTimeline();
        const int Frames = 24 * 60 * 60 * 25;
        uint rtp = 4_000_000_000;
        TimelineSample sample = timeline.Map(rtp);

        for (int i = 1; i < Frames; i++)
        {
            _time.Advance(Frame);
            rtp = unchecked(rtp + 3_600);
            sample = timeline.Map(rtp);
            Assert.False(sample.Jumped);
        }

        Assert.Equal(Start + (Frame * (Frames - 1)), sample.Time.ToUtc());
    }

    [Fact]
    public void A_forward_leap_is_a_jump_and_reanchors_to_the_clock()
    {
        StreamTimeline timeline = NewTimeline();
        timeline.Map(0);
        _time.Advance(TimeSpan.FromSeconds(2));

        // The RTP timestamp leaps a minute ahead while two seconds passed.
        TimelineSample sample = timeline.Map(60 * 90_000);

        Assert.True(sample.Jumped);
        Assert.Equal(Start.AddSeconds(2), sample.Time.ToUtc());
    }

    [Fact]
    public void A_timestamp_reset_never_moves_time_backward()
    {
        StreamTimeline timeline = NewTimeline();
        timeline.Map(100 * 90_000);
        _time.Advance(Frame);
        TimelineSample before = timeline.Map((100 * 90_000) + 3_600);

        // The encoder restarts and its timestamps start over, with no time passing on the clock.
        TimelineSample after = timeline.Map(5);

        Assert.True(after.Jumped);
        Assert.True(after.Time > before.Time);
    }

    [Fact]
    public void A_reordered_frame_maps_earlier_without_a_jump()
    {
        StreamTimeline timeline = NewTimeline();
        timeline.Map(10_000);
        timeline.Map(10_000 + 7_200);

        TimelineSample sample = timeline.Map(10_000 + 3_600);

        Assert.False(sample.Jumped);
        Assert.Equal(Start + Frame, sample.Time.ToUtc());
    }

    [Fact]
    public void Other_clock_rates_are_scaled_to_the_timeline()
    {
        StreamTimeline audio = NewTimeline(clockRate: 8_000);
        audio.Map(0);

        TimelineSample sample = audio.Map(8_000);

        Assert.Equal(Start.AddSeconds(1), sample.Time.ToUtc());
    }

    [Fact]
    public void After_a_restart_a_timestamp_just_below_the_last_one_does_not_go_back_in_time()
    {
        StreamTimeline timeline = NewTimeline();
        timeline.Map(900_000);
        _time.Advance(TimeSpan.FromSeconds(3));

        // A new connection whose random first timestamp lands half a second under the old one.
        // Without the restart this would pass for a reordered frame and map half a second back.
        timeline.Restart();
        TimelineSample sample = timeline.Map(900_000 - 45_000);

        Assert.True(sample.Jumped);
        Assert.Equal(Start.AddSeconds(3), sample.Time.ToUtc());
    }

    [Fact]
    public void After_a_restart_a_timestamp_a_little_above_the_last_one_is_anchored_to_the_clock_not_to_the_old_stream()
    {
        StreamTimeline timeline = NewTimeline();
        timeline.Map(900_000);
        _time.Advance(TimeSpan.FromSeconds(30));

        timeline.Restart();
        TimelineSample sample = timeline.Map(900_000 + 180_000);

        Assert.True(sample.Jumped);
        Assert.Equal(Start.AddSeconds(30), sample.Time.ToUtc());
        Assert.Equal(TimeSpan.Zero, sample.Drift);
    }

    [Fact]
    public void After_a_restart_time_still_never_reaches_back_to_a_time_already_handed_out()
    {
        StreamTimeline timeline = NewTimeline();
        timeline.Map(0);
        timeline.Map(4 * 90_000);
        MediaTime latest = timeline.Map(8 * 90_000).Time; // the stream ran eight seconds ahead of the clock
        Assert.Equal(Start.AddSeconds(8), latest.ToUtc());

        timeline.Restart();
        TimelineSample sample = timeline.Map(4_000_000_000);

        Assert.True(sample.Jumped);
        Assert.Equal(latest.Ticks + 1, sample.Time.Ticks);
    }

    [Fact]
    public void A_restart_affects_only_the_next_timestamp()
    {
        StreamTimeline timeline = NewTimeline();
        timeline.Map(900_000);
        _time.Advance(TimeSpan.FromSeconds(3));
        timeline.Restart();
        TimelineSample first = timeline.Map(5_000);
        _time.Advance(TimeSpan.FromMilliseconds(55));

        TimelineSample second = timeline.Map(5_000 + 3_600);

        Assert.False(second.Jumped);
        Assert.Equal(Frame, second.Time.Since(first.Time));
    }

    [Fact]
    public void A_restart_before_the_first_timestamp_changes_nothing()
    {
        StreamTimeline timeline = NewTimeline();

        timeline.Restart();
        TimelineSample sample = timeline.Map(123_456);

        Assert.False(sample.Jumped);
        Assert.Equal(Start, sample.Time.ToUtc());
    }
}
