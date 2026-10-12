using Bullseye.Media.Storage;
using Microsoft.Extensions.Logging;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Recording;

/// <summary>A store that fails costs the segment it failed on and nothing more.</summary>
public class StreamRecorderStorageFailureTests
{
    /// <summary>Fails the n-th time the operation is asked for, counted from one.</summary>
    private static Func<string, bool> Nth(string operation, int n)
    {
        int seen = 0;
        return asked => asked == operation && ++seen == n;
    }

    [Fact]
    public void A_segment_that_cannot_be_begun_is_dropped_and_the_next_keyframe_starts_a_fresh_one()
    {
        var h = new RecorderHarness();
        h.Store.FailWhen = Nth("begin", 1);

        h.FeedStream(0, 3 * S);
        h.Recorder.Complete();

        RecordedSegment segment = Assert.Single(h.Segments);
        Assert.Equal(TimeSpan.FromSeconds(1), segment.Start);
        Assert.Equal([Fragment(0, S, 25), Fragment(S, S, 25), Fragment(2 * S, F, 1)], segment.Fragments);
        Assert.True(segment.Completed);
        Assert.Equal(1, h.Counters.StorageFailures);
        Assert.Equal(25, h.Counters.FramesDropped);
        Assert.Equal(51, h.Counters.FramesWritten);
        Assert.Equal(1, h.Counters.SegmentsCompleted);

        LoggedLine error = Assert.Single(h.Log.At(LogLevel.Error));
        Assert.IsType<SegmentStoreException>(error.Error);
        Assert.Equal("gate", error.Properties["Camera"]);
        Assert.Equal("main", error.Properties["Stream"]);
        Assert.Equal(SegmentStoreFailure.DiskFull, error.Properties["Failure"]);
    }

    [Fact]
    public void A_failed_append_abandons_the_segment_with_what_it_already_holds()
    {
        var h = new RecorderHarness();
        h.Store.FailWhen = Nth("append", 3);

        h.FeedStream(0, 5 * S);
        h.Recorder.Complete();

        IReadOnlyList<RecordedSegment> segments = h.Segments;
        Assert.Equal([0, 3], h.Starts);
        Assert.Equal([Fragment(0, S, 25), Fragment(S, S, 25)], segments[0].Fragments);
        Assert.False(segments[0].Completed);
        Assert.True(segments[0].Closed);
        Assert.Equal([Fragment(0, S, 25), Fragment(S, S, 25), Fragment(2 * S, F, 1)], segments[1].Fragments);
        Assert.True(segments[1].Completed);
        Assert.Equal(new { Failures = 1L, Dropped = 25L, Completed = 1L }, new { Failures = h.Counters.StorageFailures, Dropped = h.Counters.FramesDropped, Completed = h.Counters.SegmentsCompleted });
        Assert.Single(h.Log.At(LogLevel.Error));
    }

    [Fact]
    public void A_segment_that_cannot_be_completed_is_counted_as_failed_and_the_next_one_goes_on()
    {
        var h = new RecorderHarness(new Bullseye.Media.Recording.StreamRecorderOptions { SegmentLength = TimeSpan.FromSeconds(2) });
        h.Store.FailWhen = Nth("complete", 1);

        h.FeedStream(0, 5 * S);
        h.Recorder.Complete();

        IReadOnlyList<RecordedSegment> segments = h.Segments;
        Assert.Equal([0, 2, 4], h.Starts);
        Assert.Equal([false, true, true], segments.Select(segment => segment.Completed));
        Assert.All(segments, segment => Assert.True(segment.Closed));
        Assert.Equal([Fragment(0, S, 25), Fragment(S, S, 25)], segments[0].Fragments);
        Assert.Equal(1, h.Counters.StorageFailures);
        Assert.Equal(2, h.Counters.SegmentsCompleted);
        Assert.Equal(0, h.Counters.FramesDropped);
        Assert.Single(h.Log.At(LogLevel.Error));
    }

    [Fact]
    public void While_the_store_keeps_failing_every_segment_is_tried_and_the_log_gets_one_line_a_minute()
    {
        var h = new RecorderHarness();
        h.Store.FailWhen = operation => operation == "begin";

        h.FeedStream(0, 150 * S);

        // One try per group of pictures: each keyframe after a failure starts a fresh segment.
        Assert.Equal(150, h.Counters.StorageFailures);
        Assert.Equal(150, h.Store.Operations.Count(operation => operation == "begin"));
        Assert.Equal(150 * 25, h.Counters.FramesDropped);
        Assert.Empty(h.Segments);

        // Failures at 1 s, 2 s, ... of stream time: logged at 1 s, 61 s and 121 s.
        IReadOnlyList<LoggedLine> errors = h.Log.At(LogLevel.Error);
        Assert.Equal(3, errors.Count);
        Assert.Equal([0L, 59L, 59L], errors.Select(error => (long)error.Properties["Suppressed"]!));
    }

    [Fact]
    public void Recording_goes_on_as_soon_as_the_store_works_again()
    {
        var h = new RecorderHarness();
        h.Store.FailWhen = operation => operation == "begin";
        h.FeedStream(0, 150 * S);

        h.Store.FailWhen = static _ => false;
        h.FeedStream((150 * S) + F, 153 * S, continuing: true);
        h.Recorder.Complete();

        RecordedSegment segment = Assert.Single(h.Segments);
        Assert.Equal(TimeSpan.FromSeconds(150), segment.Start);
        Assert.Equal([Fragment(0, S, 25), Fragment(S, S, 25), Fragment(2 * S, S, 25), Fragment(3 * S, F, 1)], segment.Fragments);
        Assert.Equal(150, h.Counters.StorageFailures);
        Assert.Equal(76, h.Counters.FramesWritten);
    }

    [Fact]
    public void A_failure_long_after_the_last_one_is_logged_at_once()
    {
        var h = new RecorderHarness();
        h.Store.FailWhen = Nth("begin", 1);
        h.FeedStream(0, 100 * S);

        h.Store.FailWhen = Nth("append", 1);
        h.FeedStream((100 * S) + F, 103 * S, continuing: true);

        IReadOnlyList<LoggedLine> errors = h.Log.At(LogLevel.Error);
        Assert.Equal(2, errors.Count);
        Assert.Equal([0L, 0L], errors.Select(error => (long)error.Properties["Suppressed"]!));
    }

    [Fact]
    public void A_store_that_fails_with_something_other_than_a_storage_failure_is_not_hidden()
    {
        var h = new RecorderHarness();
        h.Store.FailWhen = static _ => throw new InvalidOperationException("a bug in the store");

        Assert.Throws<InvalidOperationException>(() => h.FeedStream(0, 2 * S));

        // The frames that went down with it are counted, and the recorder starts over at the next keyframe.
        Assert.Equal(25, h.Counters.FramesDropped);
        h.Store.FailWhen = static _ => false;
        h.FeedStream((2 * S) + F, 4 * S, continuing: true);
        h.Recorder.Complete();
        Assert.Equal([3], h.Starts);
        Assert.Equal(25 + 24, h.Counters.FramesDropped);
    }

    [Theory]
    [InlineData("begin")]
    [InlineData("append")]
    [InlineData("complete")]
    public void An_argument_exception_from_the_store_is_a_bug_of_the_store_and_is_not_taken_for_a_frame_the_writer_refused(string operation)
    {
        var h = new RecorderHarness(new Bullseye.Media.Recording.StreamRecorderOptions { SegmentLength = TimeSpan.FromSeconds(1) });
        h.Store.FailWhen = asked => asked == operation ? throw new ArgumentException("a bug in the store") : false;

        Assert.Throws<ArgumentException>(() => h.FeedStream(0, 3 * S));
        Assert.Empty(h.Log.At(LogLevel.Warning));
    }
}
