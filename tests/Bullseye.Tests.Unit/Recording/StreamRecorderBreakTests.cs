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
        var h = new RecorderHarness();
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
        var h = new RecorderHarness();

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
        var h = new RecorderHarness();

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
    public void A_stream_that_slows_down_for_good_is_cut_once_and_not_at_every_frame_after()
    {
        var h = new RecorderHarness();

        h.Feed(Key(0), Key(F), Key(2 * F), Key((2 * F) + (3 * S)), Key((2 * F) + (6 * S)), Key((2 * F) + (9 * S)));
        h.Recorder.Complete();

        Assert.Equal([0, 3.08], h.Starts);
        Assert.Single(h.Log.At(LogLevel.Warning));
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

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-5 * S)]
    public void A_step_backward_or_no_step_at_all_ends_the_segment(long step)
    {
        var h = new RecorderHarness();
        long odd = (2 * F) + step;

        h.Feed(Key(0), Delta(F), Delta(2 * F), Delta(odd), Key(3 * F), Delta(4 * F));
        h.Recorder.Complete();

        if (step == 1)
        {
            // A frame one tick later is in order: nothing to cut.
            Assert.Single(h.Segments);
            return;
        }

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
