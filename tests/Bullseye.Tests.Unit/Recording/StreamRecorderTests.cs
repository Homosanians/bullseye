using System.Text;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using Bullseye.Media.Recording;
using Bullseye.Tests.Unit.Mp4;
using Microsoft.Extensions.Logging;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Recording;

/// <summary>How a stream is grouped into fragments and segments while nothing goes wrong with it.</summary>
public class StreamRecorderTests
{
    private static bool Holds(byte[] bytes, string text) => bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes(text)) >= 0;

    [Fact]
    public void Writes_one_fragment_per_group_of_pictures_and_one_segment_per_minute()
    {
        var h = new RecorderHarness();

        h.FeedStream(0, 150 * S);
        h.Recorder.Complete();

        IReadOnlyList<RecordedSegment> segments = h.Segments;
        Assert.Equal([0, 60, 120], h.Starts);
        Assert.Equal([.. Enumerable.Range(0, 60).Select(i => Fragment(i * S, S, 25))], segments[0].Fragments);
        Assert.Equal([.. Enumerable.Range(0, 60).Select(i => Fragment(i * S, S, 25))], segments[1].Fragments);

        // The last frame fed is a keyframe on its own; nothing follows it, so it lasts as long as the frame before it.
        Assert.Equal([.. Enumerable.Range(0, 30).Select(i => Fragment(i * S, S, 25)), Fragment(30 * S, F, 1)], segments[2].Fragments);
        Assert.All(segments, segment => Assert.True(segment.Completed && segment.Closed));
        Assert.Equal(
            new RecorderCounters(
                SegmentsCompleted: 3,
                FragmentsWritten: 151,
                FramesWritten: 3_751,
                FramesDropped: 0,
                StorageFailures: 0,
                BytesWritten: segments.Sum(segment => (long)segment.Bytes.Length)),
            h.Counters);
        Assert.Empty(h.Log.At(LogLevel.Warning));
        Assert.Empty(h.Log.At(LogLevel.Error));
    }

    [Fact]
    public void A_segment_length_changed_while_recording_applies_at_the_next_keyframe()
    {
        var h = new RecorderHarness();

        // Longer than what is open: the open segment goes on to the new length.
        h.FeedStream(0, 30 * S);
        h.Recorder.SegmentLength = TimeSpan.FromSeconds(80);
        Assert.Equal(TimeSpan.FromSeconds(80), h.Recorder.SegmentLength);
        h.FeedStream(30 * S + F, 100 * S, continuing: true);

        // Shorter than what is open (20 s by now): the open segment ends at its next keyframe, early and cleanly.
        h.Recorder.SegmentLength = TimeSpan.FromSeconds(10);
        h.FeedStream(100 * S + F, 125 * S, continuing: true);
        h.Recorder.Complete();

        Assert.Equal([0, 80, 101, 111, 121], h.Starts);
        Assert.All(h.Segments, segment => Assert.True(segment.Completed && segment.Closed));
        Assert.Equal(0, h.Counters.FramesDropped);
        Assert.Throws<ArgumentOutOfRangeException>(() => h.Recorder.SegmentLength = TimeSpan.Zero);
    }

    [Fact]
    public void A_segment_is_named_by_the_timeline_time_of_its_first_frame_and_starts_with_the_init_segment()
    {
        var h = new RecorderHarness();

        h.Feed(Key(7 * F), Delta(8 * F), Key(9 * F));

        // Nothing is stored for a group of pictures until its end is known.
        Assert.Equal(["begin", "append"], h.Store.Operations);
        Assert.Equal(new SegmentId("gate", StreamRole.Main, StartUtc.AddMilliseconds(280)), h.Store.Inner.Segments[0].Id);
        byte[] init = new FragmentedMp4Writer(CodecConfiguration.FromAnnexB(VideoCodec.H264, TestStreams.Keyframe264())).CreateInitSegment().ToArray();
        Assert.Equal(init, h.Segments[0].Bytes[..init.Length]);
        Assert.Equal([Fragment(0, 2 * F, 2)], h.Segments[0].Fragments);
    }

    [Fact]
    public void The_last_frame_of_a_fragment_lasts_until_the_first_frame_of_the_next()
    {
        var h = new RecorderHarness();

        h.Feed(Key(0), Delta(F), Delta(2 * F), Key((2 * F) + 5_004), Delta((3 * F) + 5_004), Key((5 * F) + 5_004));

        Assert.Equal([Fragment(0, (2 * F) + 5_004, 3), Fragment((2 * F) + 5_004, 3 * F, 2)], h.Segments[0].Fragments);
    }

    public static TheoryData<long, long, int, int, double[]> SegmentLengths => new()
    {
        // frame step, keyframe interval, segment length (s), seconds fed, expected segment starts (s)
        { F, S / 2, 60, 200, [0, 60, 120, 180] },
        { F, 4 * S, 60, 200, [0, 60, 120, 180] },
        { F, 8 * S, 60, 200, [0, 64, 128, 192] },
        { 16 * S, 16 * S, 60, 200, [0, 64, 128, 192] },
        { 16 * S, 32 * S, 60, 200, [0, 64, 128, 192] },
        { F, S, 10, 35, [0, 10, 20, 30] },
        { F, 4 * S, 10, 50, [0, 12, 24, 36, 48] },
        { F, 8 * S, 1, 30, [0, 8, 16, 24] },
    };

    [Theory]
    [MemberData(nameof(SegmentLengths))]
    public void A_new_segment_starts_at_the_first_keyframe_at_or_after_the_segment_length(
        long step, long gop, int segmentSeconds, int fedSeconds, double[] expectedStarts)
    {
        var h = new RecorderHarness(new StreamRecorderOptions { SegmentLength = TimeSpan.FromSeconds(segmentSeconds) });

        h.FeedStream(0, fedSeconds * S, step, gop);
        h.Recorder.Complete();

        IReadOnlyList<RecordedSegment> segments = h.Segments;
        Assert.Equal(expectedStarts, h.Starts);
        Assert.Equal(0, h.Counters.FramesDropped);
        Assert.Empty(h.Log.At(LogLevel.Warning));
        for (int i = 0; i + 1 < segments.Count; i++)
        {
            // Each segment runs exactly up to the start of the next, and no longer than the length plus one group of pictures.
            Assert.Equal(MediaTime.FromUtc(StartUtc + segments[i + 1].Start).Ticks - MediaTime.FromUtc(StartUtc + segments[i].Start).Ticks, segments[i].Ticks);
            Assert.InRange(segments[i].Ticks, segmentSeconds * S, (segmentSeconds * S) + gop + step);
            Assert.All(segments[i].Fragments, fragment => Assert.InRange(fragment.Duration, 1, gop + step));
        }
    }

    [Fact]
    public void A_group_of_pictures_at_half_a_second_and_25_frames_a_second_alternates_between_13_and_12_frames()
    {
        var h = new RecorderHarness();

        h.FeedStream(0, 2 * S, F, S / 2);

        Assert.Equal(
            [Fragment(0, 13 * F, 13), Fragment(13 * F, 12 * F, 12), Fragment(25 * F, 13 * F, 13), Fragment(38 * F, 12 * F, 12)],
            h.Segments[0].Fragments);
    }

    [Fact]
    public void Frames_before_the_first_keyframe_are_dropped_and_counted()
    {
        var h = new RecorderHarness();

        h.Feed(Delta(0), Delta(F), Key(2 * F), Delta(3 * F));
        h.Recorder.Complete();

        Assert.Equal([0.08], h.Starts);
        Assert.Equal([Fragment(0, 2 * F, 2)], h.Segments[0].Fragments);
        Assert.Equal(2, h.Counters.FramesDropped);
        Assert.Equal(2, h.Counters.FramesWritten);
    }

    [Fact]
    public void Records_h265_with_its_own_sample_entry()
    {
        var h = new RecorderHarness(session: VideoCodec.H265);

        h.Feed(Key(0, VideoCodec.H265), Delta(F, VideoCodec.H265), Key(2 * F, VideoCodec.H265));
        h.Recorder.Complete();

        RecordedSegment segment = Assert.Single(h.Segments);
        Assert.Equal([Fragment(0, 2 * F, 2), Fragment(2 * F, F, 1)], segment.Fragments);
        Assert.True(Holds(segment.Bytes, "hvc1"));
    }

    [Fact]
    public void A_frame_before_any_session_is_a_bug_of_the_caller()
    {
        var h = new RecorderHarness(session: null);

        Assert.Throws<InvalidOperationException>(() => h.Recorder.Append(Key(0)));
    }

    [Fact]
    public void Completing_writes_the_group_of_pictures_in_progress_and_completes_the_segment()
    {
        var h = new RecorderHarness();
        h.Feed(Key(0), Delta(F), Delta(2 * F));

        h.Recorder.Complete();
        h.Recorder.Complete();

        RecordedSegment segment = Assert.Single(h.Segments);
        Assert.Equal([Fragment(0, 3 * F, 3)], segment.Fragments);
        Assert.True(segment.Completed);
        Assert.Equal(["begin", "append", "complete"], h.Store.Operations);
        Assert.Equal(1, h.Counters.SegmentsCompleted);
    }

    [Fact]
    public void Completing_with_nothing_received_stores_nothing()
    {
        var h = new RecorderHarness();

        h.Recorder.Complete();

        Assert.Empty(h.Store.Operations);
        Assert.Equal(default, h.Counters);
    }

    [Fact]
    public void A_lone_first_keyframe_whose_length_nothing_tells_is_dropped_instead_of_given_an_invented_one()
    {
        var h = new RecorderHarness();
        h.Feed(Key(0));

        h.Recorder.Complete();

        Assert.Empty(h.Store.Operations);
        Assert.Equal(1, h.Counters.FramesDropped);
    }

    [Fact]
    public void A_lone_keyframe_at_the_start_of_a_segment_lasts_as_long_as_the_frame_before_it()
    {
        var h = new RecorderHarness();
        h.FeedStream(0, 60 * S);

        h.Recorder.Complete();

        Assert.Equal([0, 60], h.Starts);
        Assert.Equal([Fragment(0, F, 1)], h.Segments[1].Fragments);
        Assert.Equal(0, h.Counters.FramesDropped);
    }

    [Fact]
    public void A_keyframe_without_parameter_sets_starts_a_segment_with_the_ones_the_session_already_has()
    {
        var h = new RecorderHarness(new StreamRecorderOptions { SegmentLength = TimeSpan.FromMilliseconds(1) });

        h.Feed(Key(0), Delta(F), BareKey(2 * F), Delta(3 * F));
        h.Recorder.Complete();

        Assert.Equal([0, 0.08], h.Starts);
        Assert.Equal([Fragment(0, 2 * F, 2)], h.Segments[1].Fragments);
        Assert.True(h.Segments[1].Bytes.AsSpan().IndexOf(TestStreams.Sps264) > 0);
        Assert.Equal(0, h.Counters.FramesDropped);
    }

    [Fact]
    public void A_first_keyframe_without_parameter_sets_cannot_start_a_recording_and_its_frames_are_dropped()
    {
        var h = new RecorderHarness();

        h.Feed(BareKey(0), Delta(F), Key(2 * F), Delta(3 * F));
        h.Recorder.Complete();

        Assert.Equal([0.08], h.Starts);
        Assert.Equal(2, h.Counters.FramesDropped);
        Assert.Single(h.Log.At(LogLevel.Warning));
    }

    [Fact]
    public void Frames_the_writer_cannot_take_are_dropped_and_the_segment_ends_before_them()
    {
        var h = new RecorderHarness();
        var notReallyAKeyframe = new AccessUnit(At(2 * F), true, TestStreams.Delta264());

        h.Feed(Key(0), Delta(F), notReallyAKeyframe, Delta(3 * F), Key(4 * F), Delta(5 * F));
        h.Recorder.Complete();

        Assert.Equal([0, 0.16], h.Starts);
        Assert.Equal([Fragment(0, 2 * F, 2)], h.Segments[0].Fragments);
        Assert.Equal([Fragment(0, 2 * F, 2)], h.Segments[1].Fragments);
        Assert.Equal(2, h.Counters.FramesDropped);
        Assert.Equal(2, h.Counters.SegmentsCompleted);
        Assert.Single(h.Log.At(LogLevel.Warning));
    }

    [Fact]
    public void A_group_of_pictures_that_never_ends_is_dropped_when_it_passes_the_byte_limit()
    {
        var h = new RecorderHarness(new StreamRecorderOptions { MaxGopBytes = 200 });
        int keyBytes = TestStreams.Keyframe264().Length;
        int deltaBytes = TestStreams.Delta264().Length;
        Assert.InRange(keyBytes + (2 * deltaBytes), 1, 200);
        Assert.InRange(keyBytes + (3 * deltaBytes), 201, 1_000);

        h.Feed(Key(0), Delta(F), Delta(2 * F), Delta(3 * F), Delta(4 * F), Delta(5 * F), Key(6 * F), Delta(7 * F));
        h.Recorder.Complete();

        Assert.Equal([0.24], h.Starts);
        Assert.Equal(6, h.Counters.FramesDropped);
        Assert.Single(h.Log.At(LogLevel.Warning));
    }

    [Fact]
    public void While_groups_of_pictures_keep_being_refused_the_log_gets_one_warning_a_minute()
    {
        var h = new RecorderHarness();

        // A camera that never sends its parameter sets: every group of pictures is dropped.
        for (int second = 0; second <= 150; second++)
        {
            h.Feed(BareKey(second * S), Delta((second * S) + F));
        }

        Assert.Equal(300, h.Counters.FramesDropped);
        Assert.Empty(h.Segments);

        // Dropped at 1 s, 2 s, ... of stream time: logged at 1 s, 61 s and 121 s.
        IReadOnlyList<LoggedLine> warnings = h.Log.At(LogLevel.Warning);
        Assert.Equal(3, warnings.Count);
        Assert.Equal([0L, 59L, 59L], warnings.Select(warning => (long)warning.Properties["Suppressed"]!));
    }

    public static TheoryData<StreamRecorderOptions> UnusableOptions => new()
    {
        new StreamRecorderOptions { SegmentLength = TimeSpan.Zero },
        new StreamRecorderOptions { MaxSampleDuration = TimeSpan.Zero },
        new StreamRecorderOptions { JumpTolerance = TimeSpan.FromSeconds(-1) },
        new StreamRecorderOptions { JumpFactor = 0 },
        new StreamRecorderOptions { MaxGopBytes = 0 },
        new StreamRecorderOptions { FailureLogInterval = TimeSpan.FromSeconds(-1) },
    };

    [Theory]
    [MemberData(nameof(UnusableOptions))]
    public void Options_that_cannot_work_are_refused_when_the_recorder_is_made(StreamRecorderOptions options)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RecorderHarness(options));
    }
}
