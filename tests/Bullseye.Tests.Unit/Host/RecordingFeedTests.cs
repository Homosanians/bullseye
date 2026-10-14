using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Recording;
using Bullseye.Tests.Unit.Mp4;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Extensions.Logging;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Host;

/// <summary>The hand-over from a stream's receive thread to the thread that writes. Here the test is that thread.</summary>
public class RecordingFeedTests
{
    private static readonly int KeyBytes = TestStreams.Keyframe264().Length;
    private static readonly int DeltaBytes = TestStreams.Delta264().Length;

    private readonly Queue<Action> _queued = new();
    private readonly FaultInjectingSegmentStore _store = new();
    private readonly RecordedLog _log = new();
    private bool _writerStopped;

    private RecordingFeed NewFeed(long maxQueuedBytes = 1024 * 1024) =>
        new(
            new StreamRecorder("gate", StreamRole.Main, _store, new StreamRecorderOptions(), _log),
            work =>
            {
                if (_writerStopped)
                {
                    return false;
                }

                _queued.Enqueue(work);
                return true;
            },
            maxQueuedBytes,
            _log);

    private void RunQueued()
    {
        while (_queued.TryDequeue(out Action? work))
        {
            work();
        }
    }

    private List<(double Start, int Fragments, bool Completed)> Stored() =>
        [.. _store.Inner.Segments.Select(segment => ((segment.Id.StartUtc - StartUtc).TotalSeconds, segment.Fragments, segment.Completed))];

    [Fact]
    public void Nothing_is_recorded_on_the_calling_thread_and_everything_in_order_on_the_writing_one()
    {
        RecordingFeed feed = NewFeed();

        feed.BeginSession(VideoCodec.H264);
        feed.Append(Key(0));
        feed.Append(Delta(F));
        feed.Append(Key(2 * F));
        feed.Complete();

        Assert.Empty(_store.Operations);
        Assert.Equal(KeyBytes + DeltaBytes + KeyBytes, feed.QueuedBytes);

        RunQueued();

        Assert.Equal(["begin", "append", "append", "complete"], _store.Operations);
        Assert.Equal([(0, 2, true)], Stored());
        Assert.Equal(0, feed.QueuedBytes);
        Assert.Equal(0, feed.FramesDropped);
    }

    [Fact]
    public void When_the_writer_falls_behind_frames_are_dropped_up_to_a_keyframe_that_fits_and_a_new_segment_starts_there()
    {
        RecordingFeed feed = NewFeed(maxQueuedBytes: KeyBytes + (2 * DeltaBytes));
        feed.BeginSession(VideoCodec.H264);
        feed.Append(Key(0));
        feed.Append(Delta(F));
        feed.Append(Delta(2 * F));

        feed.Append(Delta(3 * F)); // over the limit
        feed.Append(Delta(4 * F));
        feed.Append(Key(5 * F)); // a keyframe, but there is still no room
        RunQueued();
        feed.Append(Delta(6 * F)); // room again, but a group of pictures cannot start in its middle
        feed.Append(BareKey(7 * F)); // the session goes on, so its parameter sets still hold
        feed.Append(Delta(8 * F));
        feed.Complete();
        RunQueued();

        Assert.Equal(4, feed.FramesDropped);
        Assert.Equal([(0, 1, true), (0.28, 1, true)], Stored());
        Assert.Equal(5, feed.Recorder.Counters.FramesWritten);
        Assert.Equal(0, feed.Recorder.Counters.FramesDropped);
        // One line when the drop began and one, with what it cost, when it ended; both from the thread pool.
        Assert.True(SpinWait.SpinUntil(() => _log.At(LogLevel.Warning).Count >= 2, TimeSpan.FromSeconds(10)));
        Assert.Equal(2, _log.At(LogLevel.Warning).Count);
        Assert.All(_log.At(LogLevel.Warning), warning => Assert.Contains("The disk is too slow for gate/main", warning.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void A_new_session_while_frames_are_being_dropped_still_waits_for_a_keyframe_that_fits()
    {
        RecordingFeed feed = NewFeed(maxQueuedBytes: TestStreams.Keyframe265().Length);
        feed.BeginSession(VideoCodec.H264);
        feed.Append(Key(0));
        feed.Append(Delta(F));
        feed.Append(Delta(2 * F)); // over the limit

        feed.BeginSession(VideoCodec.H265);
        feed.Append(Key(S, VideoCodec.H265)); // no room yet
        RunQueued();
        feed.Append(Key(2 * S, VideoCodec.H265));
        feed.Complete();
        RunQueued();

        Assert.Equal(2, feed.FramesDropped);

        // The first session is in a segment of its own, and so is the H.265 keyframe, which lasts one frame at the pace known.
        Assert.Equal([(0, 1, true), (2, 1, true)], Stored());
        Assert.Equal(0, feed.Recorder.Counters.FramesDropped);
    }

    [Fact]
    public void An_error_in_the_recorder_stays_on_the_writing_thread_is_logged_and_does_not_stop_the_stream()
    {
        _store.FailWhen = static _ => throw new InvalidOperationException("a bug");
        RecordingFeed feed = NewFeed();
        feed.BeginSession(VideoCodec.H264);
        feed.Append(Key(0));
        feed.Append(Delta(F));
        feed.Append(Key(2 * F));
        RunQueued();

        Assert.Equal(1, feed.Faults);
        Assert.IsType<InvalidOperationException>(Assert.Single(_log.At(LogLevel.Error)).Error);

        _store.FailWhen = static _ => false;
        feed.Append(Delta(3 * F));
        feed.Append(BareKey(4 * F));
        feed.Append(Delta(5 * F));
        feed.Complete();
        RunQueued();

        Assert.Equal([(0.16, 1, true)], Stored());

        // Every frame is accounted for: two were in hand and one was being taken when the store threw, one came before the next keyframe.
        Assert.Equal(1, feed.FramesDropped);
        Assert.Equal(3, feed.Recorder.Counters.FramesDropped);
        Assert.Equal(2, feed.Recorder.Counters.FramesWritten);
        Assert.Equal(0, feed.QueuedBytes);
    }

    [Fact]
    public void Frames_offered_after_the_writer_has_stopped_are_counted_as_dropped_and_hold_no_memory()
    {
        RecordingFeed feed = NewFeed();
        feed.BeginSession(VideoCodec.H264);
        _writerStopped = true;

        feed.Append(Key(0));
        feed.Append(Delta(F));
        feed.Complete();

        Assert.Equal(2, feed.FramesDropped);
        Assert.Equal(0, feed.QueuedBytes);
    }
}

public class VolumeWriterTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    [Fact]
    public void Work_runs_in_the_order_posted_on_one_thread_that_is_not_the_callers()
    {
        var threads = new List<int>();
        var order = new List<int>();
        using var writer = new VolumeWriter("test", static _ => { });

        for (int i = 0; i < 100; i++)
        {
            int n = i;
            Assert.True(writer.Post(() =>
            {
                order.Add(n);
                threads.Add(Environment.CurrentManagedThreadId);
            }));
        }

        Assert.True(writer.Stop(Soon));

        Assert.Equal(Enumerable.Range(0, 100), order);
        int thread = Assert.Single(threads.Distinct());
        Assert.NotEqual(Environment.CurrentManagedThreadId, thread);
    }

    [Fact]
    public async Task Stopping_runs_what_was_posted_before_and_refuses_what_comes_after()
    {
        using var writer = new VolumeWriter("test", static _ => { });
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int ran = 0;
        writer.Post(() =>
        {
            started.Set();
            release.Wait(Soon);
            ran++;
        });
        writer.Post(() => ran++);
        Assert.True(started.Wait(Soon));

        Task<bool> stopping = Task.Run(() => writer.Stop(Soon));
        release.Set();

        Assert.True(await stopping.WaitAsync(Soon));
        Assert.Equal(2, ran);
        Assert.False(writer.Post(() => ran++));
        Assert.Equal(2, ran);
    }

    [Fact]
    public void Work_that_throws_is_reported_and_the_work_after_it_still_runs()
    {
        var errors = new List<Exception>();
        using var writer = new VolumeWriter("test", errors.Add);
        bool ran = false;

        writer.Post(static () => throw new InvalidOperationException("broken"));
        writer.Post(() => ran = true);
        Assert.True(writer.Stop(Soon));

        Assert.True(ran);
        Assert.IsType<InvalidOperationException>(Assert.Single(errors));
    }

    [Fact]
    public void An_error_callback_that_throws_itself_does_not_end_the_thread()
    {
        using var writer = new VolumeWriter("test", static _ => throw new InvalidOperationException("the callback is broken too"));
        int ran = 0;

        writer.Post(static () => throw new InvalidOperationException("broken"));
        writer.Post(() => ran++);
        writer.Post(static () => throw new InvalidOperationException("broken again"));
        writer.Post(() => ran++);

        Assert.True(writer.Stop(Soon));
        Assert.Equal(2, ran);
    }

    [Fact]
    public void A_stop_that_gave_up_on_a_blocked_thread_is_not_waited_out_again_by_disposal()
    {
        using var release = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        var writer = new VolumeWriter("test", static _ => { });
        writer.Post(() =>
        {
            started.Set();
            release.Wait(Soon);
        });
        Assert.True(started.Wait(Soon));
        Assert.False(writer.Stop(TimeSpan.FromMilliseconds(100)));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        writer.Dispose();
        TimeSpan disposing = watch.Elapsed;
        release.Set();

        // Disposal used to join the same stuck thread for another five seconds.
        Assert.True(disposing < TimeSpan.FromSeconds(1), $"disposal took {disposing}");
    }

    [Fact]
    public void Stopping_twice_and_disposing_after_stopping_is_harmless()
    {
        var writer = new VolumeWriter("test", static _ => { });

        Assert.True(writer.Stop(Soon));
        Assert.True(writer.Stop(Soon));
        writer.Dispose();
        writer.Dispose();
    }
}
