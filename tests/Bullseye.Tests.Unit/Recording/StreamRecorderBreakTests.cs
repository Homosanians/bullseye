using System.Text;
using Bullseye.Media.Domain;
using Bullseye.Media.Recording;
using Bullseye.Tests.Unit.Mp4;
using Microsoft.Extensions.Logging;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Recording;

/// <summary>
/// Where the timeline or the stream breaks, the recorder ends the segment and starts another at the
/// next keyframe. It never stretches a frame over the break, so the gap checker sees every one.
/// </summary>
public class StreamRecorderBreakTests
{
    /// <summary>
    /// The tolerance the pace and break rules were first written against: two seconds, and no allowance for the group of
    /// pictures. The default is wider (see <see cref="StreamRecorderPauseTests"/>), so these tests, which are about how a
    /// step is judged against the pace and not about where the line lies, say where they put it.
    /// </summary>
    private static readonly StreamRecorderOptions Classic = new() { JumpTolerance = TimeSpan.FromSeconds(2), JumpGopFactor = 1 };

    private static bool Holds(byte[] bytes, string text) => bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes(text)) >= 0;

    [Fact]
    public void A_new_session_starts_a_new_segment_and_the_old_one_ends_with_its_last_frame()
    {
        var h = new RecorderHarness();
        h.Feed(Key(0), Delta(F), Delta(2 * F), Key(3 * F), Delta(4 * F));

        h.Recorder.BeginSession(VideoCodec.H264);
        h.Feed(Key(100 * F), Delta(101 * F));
        h.Recorder.Complete();

        IReadOnlyList<RecordedSegment> segments = h.Segments;
        Assert.Equal([0, 4], h.Starts);

        // The last frame before the break repeats the length of the one before it; it does not reach across.
        Assert.Equal([Fragment(0, 3 * F, 3), Fragment(3 * F, 2 * F, 2)], segments[0].Fragments);
        Assert.Equal([Fragment(0, 2 * F, 2)], segments[1].Fragments);
        Assert.All(segments, segment => Assert.True(segment.Completed));
        Assert.Equal(0, h.Counters.FramesDropped);
    }

    [Fact]
    public void A_new_session_starts_a_new_segment_even_when_its_first_frame_follows_at_once()
    {
        var h = new RecorderHarness();
        h.Feed(Key(0), Delta(F));

        h.Recorder.BeginSession(VideoCodec.H264);
        h.Feed(Key(2 * F), Delta(3 * F));
        h.Recorder.Complete();

        Assert.Equal([0, 0.08], h.Starts);
        Assert.Equal([Fragment(0, 2 * F, 2)], h.Segments[0].Fragments);
    }

    [Fact]
    public void A_session_that_ended_is_completed_at_once_and_a_later_session_starts_a_new_segment()
    {
        var h = new RecorderHarness();
        h.Feed(Key(0), Delta(F), Delta(2 * F));

        // The camera went away. Nothing is held back for a session that may never come.
        h.Recorder.Complete();

        RecordedSegment first = Assert.Single(h.Segments);
        Assert.Equal([Fragment(0, 3 * F, 3)], first.Fragments);
        Assert.True(first.Completed);

        h.Recorder.BeginSession(VideoCodec.H264);
        h.Feed(Delta(500 * F), Key(501 * F), Delta(502 * F));
        h.Recorder.Complete();

        Assert.Equal([0, 20.04], h.Starts);
        Assert.Equal(["begin", "append", "complete", "begin", "append", "complete"], h.Store.Operations);
        Assert.Equal(1, h.Counters.FramesDropped);
        Assert.Equal(2, h.Counters.SegmentsCompleted);
    }

    [Fact]
    public void A_session_with_another_codec_gets_a_segment_with_that_codec()
    {
        var h = new RecorderHarness();
        h.Feed(Key(0), Delta(F));

        h.Recorder.BeginSession(VideoCodec.H265);
        h.Feed(Key(10 * S, VideoCodec.H265), Delta((10 * S) + F, VideoCodec.H265));
        h.Recorder.Complete();

        IReadOnlyList<RecordedSegment> segments = h.Segments;
        Assert.Equal([0, 10], h.Starts);
        Assert.True(Holds(segments[0].Bytes, "avc1") && !Holds(segments[0].Bytes, "hvc1"));
        Assert.True(Holds(segments[1].Bytes, "hvc1") && !Holds(segments[1].Bytes, "avc1"));
    }

    [Fact]
    public void Frames_of_a_new_session_before_its_keyframe_are_dropped()
    {
        var h = new RecorderHarness();
        h.Feed(Key(0), Delta(F));

        h.Recorder.BeginSession(VideoCodec.H264);
        h.Feed(Delta(50 * F), Key(51 * F), Delta(52 * F));
        h.Recorder.Complete();

        Assert.Equal([0, 2.04], h.Starts);
        Assert.Equal(1, h.Counters.FramesDropped);
    }

    [Fact]
    public void Changed_parameter_sets_start_a_new_segment_at_the_keyframe_that_carries_them()
    {
        var h = new RecorderHarness();

        h.Feed(Key(0), Delta(F), OtherKey(2 * F), Delta(3 * F), Key(4 * F), Delta(5 * F));
        h.Recorder.Complete();

        IReadOnlyList<RecordedSegment> segments = h.Segments;
        Assert.Equal([0, 0.08, 0.16], h.Starts);

        // The stream itself did not break, so each segment runs exactly up to the next.
        Assert.All(segments, segment => Assert.Equal([Fragment(0, 2 * F, 2)], segment.Fragments));
        Assert.True(segments[0].Bytes.AsSpan().IndexOf(TestStreams.Sps264) > 0);
        Assert.True(segments[1].Bytes.AsSpan().IndexOf(TestStreams.OtherSps264) > 0);
        Assert.True(segments[1].Bytes.AsSpan().IndexOf(TestStreams.Sps264) < 0);
        Assert.True(segments[2].Bytes.AsSpan().IndexOf(TestStreams.Sps264) > 0);
        Assert.Equal(0, h.Counters.FramesDropped);
        Assert.Equal(3, h.Counters.SegmentsCompleted);
    }

    [Fact]
    public void A_jump_forward_ends_the_segment_and_frames_are_dropped_until_the_next_keyframe()
    {
        var h = new RecorderHarness(Classic);
        long after = (2 * F) + (3 * S);

        h.Feed(Key(0), Delta(F), Delta(2 * F), Delta(after), Delta(after + F), Key(after + (2 * F)), Delta(after + (3 * F)));
        h.Recorder.Complete();

        Assert.Equal([0, 3.16], h.Starts);
        Assert.Equal([Fragment(0, 3 * F, 3)], h.Segments[0].Fragments);
        Assert.Equal([Fragment(0, 2 * F, 2)], h.Segments[1].Fragments);
        Assert.Equal(2, h.Counters.FramesDropped);
        Assert.Equal(2, h.Counters.SegmentsCompleted);
        LoggedLine warning = Assert.Single(h.Log.At(LogLevel.Warning));
        Assert.Equal("gate", warning.Properties["Camera"]);
        Assert.Equal("main", warning.Properties["Stream"]);
        Assert.Contains("3000 ms", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_jump_forward_at_a_keyframe_starts_the_new_segment_with_that_keyframe()
    {
        var h = new RecorderHarness(Classic);

        h.Feed(Key(0), Delta(F), Key(F + (3 * S)), Delta((2 * F) + (3 * S)));
        h.Recorder.Complete();

        Assert.Equal([0, 3.04], h.Starts);
        Assert.Equal([Fragment(0, 2 * F, 2)], h.Segments[0].Fragments);
        Assert.Equal([Fragment(0, 2 * F, 2)], h.Segments[1].Fragments);
        Assert.Equal(0, h.Counters.FramesDropped);
    }

    [Fact]
    public void A_step_within_the_tolerance_is_one_long_frame_in_the_same_segment()
    {
        var h = new RecorderHarness();
        long late = F + (2 * S);

        h.Feed(Key(0), Delta(F), Delta(late), Key(late + F));

        RecordedSegment segment = Assert.Single(h.Segments);
        Assert.Equal([Fragment(0, late + F, 3)], segment.Fragments);
        Assert.Empty(h.Log.At(LogLevel.Warning));
    }

    [Fact]
    public void One_tick_past_the_tolerance_is_a_jump()
    {
        var h = new RecorderHarness(Classic);

        h.Feed(Key(0), Delta(F), Key(F + (2 * S) + 1), Delta((2 * F) + (2 * S) + 1));
        h.Recorder.Complete();

        Assert.Equal(2, h.Segments.Count);
    }

    [Fact]
    public void A_slow_steady_stream_is_not_cut_at_every_frame()
    {
        var h = new RecorderHarness();

        h.Feed(Key(0), Key(16 * S), Key(32 * S), Key(48 * S));
        h.Recorder.Complete();

        RecordedSegment segment = Assert.Single(h.Segments);
        Assert.Equal(
            [Fragment(0, 16 * S, 1), Fragment(16 * S, 16 * S, 1), Fragment(32 * S, 16 * S, 1), Fragment(48 * S, 16 * S, 1)],
            segment.Fragments);
        Assert.Empty(h.Log.At(LogLevel.Warning));
    }

    [Fact]
    public void A_step_is_a_jump_only_when_it_is_also_several_times_the_step_before_it()
    {
        var h = new RecorderHarness();

        // One frame a second; then three seconds (under four times one second: kept); then twenty (over four times three: cut).
        h.Feed(Key(0), Key(S), Key(2 * S), Key(5 * S), Key(25 * S), Key(26 * S));
        h.Recorder.Complete();

        Assert.Equal([0, 25], h.Starts);
        Assert.Equal(
            [Fragment(0, S, 1), Fragment(S, S, 1), Fragment(2 * S, 3 * S, 1), Fragment(5 * S, 3 * S, 1)],
            h.Segments[0].Fragments);
    }

    [Fact]
    public void A_stream_that_slows_down_for_good_is_cut_until_the_slower_step_has_repeated_and_never_after()
    {
        var h = new RecorderHarness(Classic);
        long slow = 2 * F;

        h.Feed(Key(0), Key(F), Key(slow), Key(slow + (3 * S)), Key(slow + (6 * S)), Key(slow + (9 * S)), Key(slow + (12 * S)), Key(slow + (15 * S)));
        h.Recorder.Complete();

        // The first slow step may be a stall, and so may the second; having repeated, it is the stream's pace.
        Assert.Equal([0, 3.08, 6.08], h.Starts);
        Assert.Equal([Fragment(0, F, 1), Fragment(F, F, 1), Fragment(2 * F, F, 1)], h.Segments[0].Fragments);
        Assert.Equal([Fragment(0, F, 1)], h.Segments[1].Fragments);
        Assert.Equal(
            [Fragment(0, 3 * S, 1), Fragment(3 * S, 3 * S, 1), Fragment(6 * S, 3 * S, 1), Fragment(9 * S, 3 * S, 1)],
            h.Segments[2].Fragments);
        Assert.Equal(2, h.Log.At(LogLevel.Warning).Count);
        Assert.Equal(0, h.Counters.FramesDropped);
    }

    [Fact]
    public void A_lone_long_step_is_cut_even_when_the_step_after_it_is_as_long()
    {
        var h = new RecorderHarness(Classic);

        h.Feed(Key(0), Delta(F), Key(F + (3 * S)), Key(F + (6 * S)), Delta((2 * F) + (6 * S)));
        h.Recorder.Complete();

        // No frame is stretched over three seconds: the keyframe in the middle lasts one ordinary frame.
        Assert.Equal([0, 3.04, 6.04], h.Starts);
        Assert.Equal([Fragment(0, 2 * F, 2)], h.Segments[0].Fragments);
        Assert.Equal([Fragment(0, F, 1)], h.Segments[1].Fragments);
        Assert.Equal([Fragment(0, 2 * F, 2)], h.Segments[2].Fragments);
        Assert.Equal(0, h.Counters.FramesDropped);
    }

    [Fact]
    public void A_steady_stream_at_six_frames_a_second_is_never_cut_and_a_stall_of_many_frames_is()
    {
        const long Sixth = S / 6;
        var h = new RecorderHarness(Classic);

        h.FeedStream(0, 100 * S, Sixth, 2 * S);

        Assert.Equal([0, 60], h.Starts);
        Assert.Empty(h.Log.At(LogLevel.Warning));

        // Eighteen frame intervals without a frame, then the stream goes on.
        h.FeedStream(103 * S, 110 * S, Sixth, 2 * S);
        h.Recorder.Complete();

        Assert.Equal([0, 60, 103], h.Starts);
        Assert.Equal((40 * S) + Sixth, h.Segments[1].Ticks);
        Assert.Single(h.Log.At(LogLevel.Warning));
        Assert.Equal(0, h.Counters.FramesDropped);
    }

    [Fact]
    public void A_steady_stream_of_one_frame_every_sixteen_seconds_is_never_cut_and_a_stall_of_three_frames_is()
    {
        var h = new RecorderHarness();

        h.FeedStream(0, 320 * S, 16 * S, 16 * S);

        Assert.Equal([0, 64, 128, 192, 256], h.Starts);
        Assert.Empty(h.Log.At(LogLevel.Warning));

        h.FeedStream(368 * S, 400 * S, 16 * S, 16 * S);
        h.Recorder.Complete();

        Assert.Equal([0, 64, 128, 192, 256, 320, 368], h.Starts);
        Assert.Equal([Fragment(0, 16 * S, 1)], h.Segments[5].Fragments);
        Assert.Single(h.Log.At(LogLevel.Warning));
        Assert.Equal(0, h.Counters.FramesDropped);
    }

    [Fact]
    public void The_first_step_of_a_later_session_is_judged_by_the_pace_the_stream_had_before()
    {
        var h = new RecorderHarness(Classic);
        h.Feed(Key(0), Delta(F), Delta(2 * F));

        h.Recorder.BeginSession(VideoCodec.H264);
        h.Feed(Key(100 * S), Delta(103 * S), Key(104 * S), Delta((104 * S) + F));
        h.Recorder.Complete();

        // Three seconds after the session's keyframe is a stall, not this stream's frame interval.
        Assert.Equal([0, 100, 104], h.Starts);
        Assert.Equal([Fragment(0, F, 1)], h.Segments[1].Fragments);
        Assert.Equal(1, h.Counters.FramesDropped);
    }

    [Fact]
    public void Before_any_pace_is_known_a_long_first_step_is_taken_as_the_pace_of_a_slow_camera()
    {
        var h = new RecorderHarness();

        h.Feed(Key(0), Delta(30 * S), Delta(60 * S), Key(90 * S));

        RecordedSegment segment = Assert.Single(h.Segments);
        Assert.Equal([Fragment(0, 90 * S, 3)], segment.Fragments);
        Assert.Empty(h.Log.At(LogLevel.Warning));
    }

    [Fact]
    public void After_frames_were_lost_a_new_segment_starts_with_the_parameter_sets_and_the_pace_already_known()
    {
        var h = new RecorderHarness(Classic);
        h.Feed(Key(0), Delta(F), Delta(2 * F));

        h.Recorder.FramesLost();
        h.Feed(Delta(9 * F), BareKey(10 * F), Delta((10 * F) + (3 * S)), BareKey((11 * F) + (3 * S)));
        h.Recorder.Complete();

        // Unlike a new session, the keyframe needs no parameter sets of its own; like any break, it waits for a keyframe.
        Assert.Equal([0, 0.4, 3.44], h.Starts);
        Assert.Equal([Fragment(0, 3 * F, 3)], h.Segments[0].Fragments);
        Assert.Equal([Fragment(0, F, 1)], h.Segments[1].Fragments);
        Assert.True(h.Segments[1].Bytes.AsSpan().IndexOf(TestStreams.Sps264) > 0);
        Assert.Equal(2, h.Counters.FramesDropped);
    }

    [Fact]
    public void A_new_session_forgets_the_parameter_sets_of_the_one_before()
    {
        var h = new RecorderHarness();
        h.Feed(Key(0), Delta(F), Delta(2 * F));

        h.Recorder.BeginSession(VideoCodec.H264);
        h.Feed(BareKey(10 * F), Delta(11 * F), Key(12 * F), Delta(13 * F));
        h.Recorder.Complete();

        Assert.Equal([0, 0.48], h.Starts);
        Assert.Equal(2, h.Counters.FramesDropped);
    }

    [Fact]
    public void Frames_lost_before_any_session_change_nothing()
    {
        var h = new RecorderHarness(session: null);

        h.Recorder.FramesLost();

        Assert.Empty(h.Store.Operations);
        Assert.Equal(default, h.Counters);
    }

    [Fact]
    public void A_frame_longer_than_the_writer_allows_ends_the_segment_whatever_the_tolerance()
    {
        var h = new RecorderHarness(new StreamRecorderOptions { JumpTolerance = TimeSpan.FromHours(1) });

        h.Feed(Key(0), Delta(F), Key(F + (31 * S)), Delta((2 * F) + (31 * S)));
        h.Recorder.Complete();

        Assert.Equal([0, 31.04], h.Starts);
        Assert.Equal([Fragment(0, 2 * F, 2)], h.Segments[0].Fragments);
        Assert.Single(h.Log.At(LogLevel.Warning));
    }

    [Fact]
    public void A_frame_exactly_as_long_as_the_writer_allows_stays_in_the_segment()
    {
        var h = new RecorderHarness(new StreamRecorderOptions { JumpTolerance = TimeSpan.FromHours(1) });

        h.Feed(Key(0), Delta(F), Key(F + (30 * S)), Delta((2 * F) + (30 * S)));
        h.Recorder.Complete();

        RecordedSegment segment = Assert.Single(h.Segments);
        Assert.Equal([Fragment(0, F + (30 * S), 2), Fragment(F + (30 * S), 2 * F, 2)], segment.Fragments);
    }

    [Fact]
    public void The_recorder_and_the_writer_share_one_limit_for_the_length_of_a_frame()
    {
        var h = new RecorderHarness(new StreamRecorderOptions { MaxSampleDuration = TimeSpan.FromSeconds(1), JumpTolerance = TimeSpan.FromHours(1) });

        h.Feed(Key(0), Delta(F), Key(F + S), Key((2 * F) + (2 * S) + 1), Delta((3 * F) + (2 * S) + 1));
        h.Recorder.Complete();

        Assert.Equal(2, h.Segments.Count);
        Assert.Equal([Fragment(0, F + S, 2), Fragment(F + S, S, 1)], h.Segments[0].Fragments);
        Assert.Equal(0, h.Counters.FramesDropped);
    }

    [Fact]
    public void A_frame_one_tick_after_the_one_before_it_is_in_order_and_nothing_is_cut()
    {
        var h = new RecorderHarness();

        h.Feed(Key(0), Delta(F), Delta(2 * F), Delta((2 * F) + 1), Key(3 * F), Delta(4 * F));
        h.Recorder.Complete();

        RecordedSegment segment = Assert.Single(h.Segments);
        Assert.Equal([Fragment(0, 3 * F, 4), Fragment(3 * F, 2 * F, 2)], segment.Fragments);
        Assert.Equal(0, h.Counters.FramesDropped);
        Assert.Empty(h.Log.At(LogLevel.Warning));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-5 * S)]
    public void A_step_backward_or_no_step_at_all_ends_the_segment(long step)
    {
        var h = new RecorderHarness();
        long odd = (2 * F) + step;

        h.Feed(Key(0), Delta(F), Delta(2 * F), Delta(odd), Key(3 * F), Delta(4 * F));
        h.Recorder.Complete();

        Assert.Equal([0, 0.12], h.Starts);
        Assert.Equal([Fragment(0, 3 * F, 3)], h.Segments[0].Fragments);
        Assert.Equal([Fragment(0, 2 * F, 2)], h.Segments[1].Fragments);
        Assert.Equal(1, h.Counters.FramesDropped);
        Assert.Single(h.Log.At(LogLevel.Warning));
    }

    [Fact]
    public void A_keyframe_that_steps_backward_starts_a_segment_at_its_own_earlier_time()
    {
        var h = new RecorderHarness();

        h.Feed(Key(10 * S), Delta((10 * S) + F), Delta((10 * S) + (2 * F)), Key(4 * S), Delta((4 * S) + F));
        h.Recorder.Complete();

        // The second segment lies before the first: the gap checker reports it as an overlap or a step back, not the recorder.
        Assert.Equal([10, 4], h.Starts);
        Assert.Equal([Fragment(0, 3 * F, 3)], h.Segments[0].Fragments);
        Assert.Equal([Fragment(0, 2 * F, 2)], h.Segments[1].Fragments);
    }

    [Fact]
    public void A_break_right_after_a_lone_keyframe_gives_that_keyframe_the_length_of_the_last_ordinary_frame()
    {
        var h = new RecorderHarness();

        h.FeedStream(0, 60 * S);
        h.Feed(Key(70 * S), Delta((70 * S) + F), Key(80 * S));
        h.Recorder.Complete();

        Assert.Equal([0, 60, 70, 80], h.Starts);
        Assert.Equal([Fragment(0, F, 1)], h.Segments[1].Fragments);
        Assert.Equal([Fragment(0, 2 * F, 2)], h.Segments[2].Fragments);

        // Not ten seconds: the jump before it is not the length of a frame.
        Assert.Equal([Fragment(0, F, 1)], h.Segments[3].Fragments);
        Assert.Equal(0, h.Counters.FramesDropped);
    }
}
