using System.Buffers.Binary;
using System.Text;
using Bullseye.Media.Domain;
using Bullseye.Media.Recording;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Storage;
using Bullseye.Tools.GapCheck;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Recording;

/// <summary>
/// What the recorder reports about its segments is true of the files, arrives in order and costs the
/// recording nothing, whatever the receiver of the reports does.
/// </summary>
public class StreamRecorderEventsTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly FaultInjectingSegmentStore _store = new();
    private readonly List<string> _events = [];
    private readonly List<(SegmentId Id, SegmentGrowth Growth)> _grown = [];
    private readonly List<DropRange> _drops = [];
    private readonly StreamRecorder _recorder;

    public StreamRecorderEventsTests() => _recorder = NewRecorder(_store, Options(2), Collect());

    private static StreamRecorderOptions Options(int segmentSeconds) => new() { SegmentLength = TimeSpan.FromSeconds(segmentSeconds) };

    private static StreamRecorder NewRecorder(ISegmentStore store, StreamRecorderOptions options, SegmentEvents? events)
    {
        var recorder = new StreamRecorder("gate", StreamRole.Main, store, options, new RecordedLog(), events);
        recorder.BeginSession(VideoCodec.H264);
        return recorder;
    }

    private SegmentEvents Collect() => new()
    {
        Opened = (id, bytes) => _events.Add($"opened {Seconds(id)} {bytes}"),
        Grown = (id, growth) =>
        {
            _events.Add($"grown {Seconds(id)}");
            _grown.Add((id, growth));
        },
        Closed = (id, completed) => _events.Add($"closed {Seconds(id)} {completed}"),
        Dropped = drop => _drops.Add(drop),
    };

    private static double Seconds(SegmentId id) => (id.StartUtc - StartUtc).TotalSeconds;

    /// <summary>One second of 25 fps video starting at <paramref name="second"/>, a keyframe first.</summary>
    private static void FeedSecond(StreamRecorder recorder, int second)
    {
        recorder.Append(Key(second * S));
        for (int i = 1; i < 25; i++)
        {
            recorder.Append(Delta((second * S) + (i * F)));
        }
    }

    private static async Task<bool> Delivered(StreamRecorder recorder, TimeSpan? within = null)
    {
        try
        {
            await recorder.ReportsDelivered().WaitAsync(within ?? Wait);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    private static async Task<bool> Finished(Task task)
    {
        try
        {
            await task.WaitAsync(Wait);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    private void FeedSecond(int second) => FeedSecond(_recorder, second);

    private async Task Finish()
    {
        _recorder.Complete();
        Assert.True(await Delivered(_recorder));
    }

    [Fact]
    public async Task A_segment_is_opened_grows_by_its_fragments_and_is_closed_in_that_order()
    {
        for (int second = 0; second < 5; second++)
        {
            FeedSecond(second);
        }

        await Finish();

        Assert.Equal(
            [
                "opened 0 " + HeaderBytes(0), "grown 0", "grown 0", "closed 0 True",
                "opened 2 " + HeaderBytes(1), "grown 2", "grown 2", "closed 2 True",
                "opened 4 " + HeaderBytes(2), "grown 4", "closed 4 True",
            ],
            _events);
    }

    [Fact]
    public async Task Growth_says_how_long_and_how_large_the_segment_is_and_where_each_fragment_begins()
    {
        FeedSecond(0);
        FeedSecond(1);
        await Finish();

        byte[] file = _store.Inner.Segments[0].Bytes;
        Assert.Equal(2, _grown.Count);
        Assert.Equal(S, _grown[0].Growth.DurationTicks);
        Assert.Equal(2 * S, _grown[1].Growth.DurationTicks);
        Assert.Equal(file.Length, _grown[1].Growth.SizeBytes);
        Assert.Equal(0, _grown[0].Growth.FragmentTimeTicks);
        Assert.Equal(S, _grown[1].Growth.FragmentTimeTicks);
        // The second fragment begins where the first one ended in the file.
        Assert.Equal(_grown[0].Growth.SizeBytes, _grown[1].Growth.FragmentOffset);
    }

    [Fact]
    public async Task Every_keyframe_entry_points_at_a_fragment_that_starts_with_a_keyframe_at_the_time_it_says()
    {
        for (int second = 0; second < 7; second++)
        {
            FeedSecond(second);
        }

        await Finish();

        Assert.Equal(7, _grown.Count);
        foreach ((SegmentId id, SegmentGrowth growth) in _grown)
        {
            byte[] file = _store.Inner.Read(id)!;
            (bool sync, long baseTime) = ReadFragmentAt(file, growth.FragmentOffset);
            Assert.True(sync);
            Assert.Equal(growth.FragmentTimeTicks, baseTime);
            KeyframeEntry entry = growth.Keyframe;
            Assert.Equal((uint)growth.FragmentOffset, entry.ByteOffset);
            Assert.Equal((uint)growth.FragmentTimeTicks, entry.TimeOffsetTicks);
        }
    }

    [Fact]
    public async Task The_id_reported_is_the_one_the_file_is_named_by()
    {
        FeedSecond(0);
        await Finish();

        Assert.Equal(SegmentPath.For(_store.Inner.Segments[0].Id), SegmentPath.For(_grown[0].Id));
        Assert.Equal(_store.Inner.Segments[0].Id, _grown[0].Id);
    }

    [Fact]
    public async Task A_segment_the_store_fails_on_is_closed_as_not_completed_and_the_next_one_is_reported_too()
    {
        FeedSecond(0);
        _store.FailWhen = operation => operation == "append";
        FeedSecond(1);
        FeedSecond(2);
        _store.FailWhen = static _ => false;
        FeedSecond(3);
        FeedSecond(4);
        await Finish();

        Assert.Contains("closed 0 False", _events);
        Assert.Equal("closed 4 True", _events[^1]);
        Assert.Equal(_events.Count(line => line.StartsWith("opened", StringComparison.Ordinal)), _events.Count(line => line.StartsWith("closed", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_segment_whose_completion_fails_is_closed_as_not_completed()
    {
        FeedSecond(0);
        _store.FailWhen = operation => operation == "complete";

        await Finish();

        Assert.Equal("closed 0 False", _events[^1]);
    }

    [Fact]
    public async Task A_segment_that_cannot_be_begun_is_not_reported_at_all()
    {
        _store.FailWhen = operation => operation == "begin";
        FeedSecond(0);
        FeedSecond(1);
        FeedSecond(2);
        _store.FailWhen = static _ => false;
        FeedSecond(3);
        FeedSecond(4);
        await Finish();

        Assert.DoesNotContain(_events, line => line.StartsWith("opened 0 ", StringComparison.Ordinal) || line.StartsWith("opened 1 ", StringComparison.Ordinal));
        Assert.Contains(_events, line => line.StartsWith("opened 2 ", StringComparison.Ordinal));
        Assert.Equal(_events.Count(line => line.StartsWith("opened", StringComparison.Ordinal)), _events.Count(line => line.StartsWith("closed", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_new_session_closes_the_open_segment_before_anything_else()
    {
        FeedSecond(0);

        _recorder.BeginSession(VideoCodec.H264);
        Assert.True(await Delivered(_recorder));

        Assert.Equal("closed 0 True", _events[^1]);
    }

    [Fact]
    public async Task A_changed_segment_length_applies_at_the_next_cut()
    {
        FeedSecond(0);
        _recorder.SegmentLength = TimeSpan.FromSeconds(1);
        for (int second = 1; second < 4; second++)
        {
            FeedSecond(second);
        }

        await Finish();

        Assert.Equal([0, 1, 2, 3], _store.Inner.Segments.Select(segment => Seconds(segment.Id)));
        Assert.Equal(TimeSpan.FromSeconds(1), _recorder.SegmentLength);
        Assert.Throws<ArgumentOutOfRangeException>(() => _recorder.SegmentLength = TimeSpan.Zero);
    }

    [Fact]
    public async Task A_recorder_without_events_records_as_before()
    {
        StreamRecorder plain = NewRecorder(_store, new StreamRecorderOptions(), events: null);
        plain.Append(Key(10 * S));
        plain.Append(Delta((10 * S) + F));
        plain.Complete();

        Assert.Contains(_store.Inner.Segments, segment => Seconds(segment.Id) == 10 && segment.Completed);
        Assert.True(await Delivered(plain));
    }

    [Fact]
    public async Task Reports_are_made_only_after_the_step_they_tell_of_is_done()
    {
        // The store and the receiver write to one log: a report must come after the store call it speaks of returned.
        var log = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var store = new LoggingStore(_store.Inner, log);
        var events = new SegmentEvents
        {
            Opened = (_, _) => log.Enqueue("report opened"),
            Grown = (_, _) => log.Enqueue("report grown"),
            Closed = (_, _) => log.Enqueue("report closed"),
        };
        StreamRecorder recorder = NewRecorder(store, Options(60), events);

        FeedSecond(recorder, 0);
        FeedSecond(recorder, 1);
        recorder.Complete();
        Assert.True(await Delivered(recorder));

        string[] lines = [.. log];
        AssertEachReportFollowsItsStep(lines, "store begun", "report opened", 1);
        AssertEachReportFollowsItsStep(lines, "store appended", "report grown", 2);
        AssertEachReportFollowsItsStep(lines, "store completed", "report closed", 1);
    }

    private static void AssertEachReportFollowsItsStep(string[] lines, string step, string report, int count)
    {
        int[] steps = [.. lines.Select((line, index) => (line, index)).Where(item => item.line == step).Select(item => item.index)];
        int[] reports = [.. lines.Select((line, index) => (line, index)).Where(item => item.line == report).Select(item => item.index)];
        Assert.Equal(count, steps.Length);
        Assert.Equal(count, reports.Length);
        for (int i = 0; i < count; i++)
        {
            Assert.True(reports[i] > steps[i], $"{report} number {i + 1} came before {step}");
        }
    }

    [Fact]
    public async Task A_receiver_that_throws_on_every_call_changes_nothing_in_the_recording()
    {
        (byte[][] reference, RecorderCounters referenceCounters, _) = Record(events: null);

        int calls = 0;
        var throwing = new SegmentEvents
        {
            Opened = (_, _) => throw new InvalidOperationException("opened"),
            Grown = (_, _) => throw new InvalidOperationException("grown"),
            Closed = (_, _) => throw new InvalidOperationException("closed"),
            Dropped = _ => throw new InvalidOperationException("dropped"),
        };
        SegmentEvents counting = new()
        {
            Opened = (id, bytes) =>
            {
                Interlocked.Increment(ref calls);
                throwing.Opened(id, bytes);
            },
            Grown = (id, growth) =>
            {
                Interlocked.Increment(ref calls);
                throwing.Grown(id, growth);
            },
            Closed = (id, completed) =>
            {
                Interlocked.Increment(ref calls);
                throwing.Closed(id, completed);
            },
            Dropped = drop =>
            {
                Interlocked.Increment(ref calls);
                throwing.Dropped(drop);
            },
        };

        (byte[][] files, RecorderCounters counters, StreamRecorder recorder) = Record(counting);
        Assert.True(await Delivered(recorder));

        Assert.Equal(reference.Length, files.Length);
        for (int i = 0; i < files.Length; i++)
        {
            Assert.Equal(reference[i], files[i]);
        }

        Assert.Equal(referenceCounters, counters);
        Assert.True(Volatile.Read(ref calls) >= 3 * files.Length, "the receiver was called for every segment");
    }

    [Fact]
    public async Task A_receiver_that_throws_is_logged_once_and_counted_by_camera_and_stream()
    {
        long failures = 0;
        using var listener = new System.Diagnostics.Metrics.MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Name == "bullseye.recorder.report_failures")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            if (tags.ToArray().Any(tag => tag.Key == "camera" && Equals(tag.Value, "meter-gate")) && tags.ToArray().Any(tag => tag.Key == "stream" && Equals(tag.Value, "main")))
            {
                Interlocked.Add(ref failures, value);
            }
        });
        listener.Start();
        var log = new RecordedLog();
        var recorder = new StreamRecorder("meter-gate", StreamRole.Main, new InMemorySegmentStore(), Options(2), log, new SegmentEvents { Opened = (_, _) => throw new InvalidOperationException("no") });
        recorder.BeginSession(VideoCodec.H264);

        for (int second = 0; second < 6; second++)
        {
            FeedSecond(recorder, second);
        }

        recorder.Complete();
        Assert.True(await Delivered(recorder));

        Assert.Equal(3, Interlocked.Read(ref failures));
        LoggedLine line = Assert.Single(log.At(Microsoft.Extensions.Logging.LogLevel.Warning));
        Assert.Equal("meter-gate", line.Properties["Camera"]);
        Assert.Equal("main", line.Properties["Stream"]);
    }

    [Fact]
    public async Task A_receiver_that_blocks_does_not_hold_up_the_recording_and_gets_every_report_when_it_returns()
    {
        (byte[][] reference, RecorderCounters referenceCounters, _) = Record(events: null);

        using var release = new ManualResetEventSlim(false);
        using var entered = new ManualResetEventSlim(false);
        var delivered = new List<string>();
        var blocking = new SegmentEvents
        {
            Opened = (id, _) =>
            {
                entered.Set();
                release.Wait();
                Note(delivered, $"opened {Seconds(id)}");
            },
            Grown = (id, _) => Note(delivered, $"grown {Seconds(id)}"),
            Closed = (id, completed) => Note(delivered, $"closed {Seconds(id)} {completed}"),
            Dropped = drop => Note(delivered, $"dropped {(drop.Start - StartUtc).TotalSeconds}"),
        };

        // The recording runs to its end while the receiver is stuck in its first call.
        Task<(byte[][] Files, RecorderCounters Counters, StreamRecorder Recorder)> recording = Task.Run(() => Record(blocking));
        Assert.True(await Finished(recording), "the recorder was held up by the receiver");
        Assert.True(entered.Wait(Wait));
        Assert.False(release.IsSet);
        (byte[][] files, RecorderCounters counters, StreamRecorder recorder) = await recording;
        Assert.Equal(reference.Length, files.Length);
        for (int i = 0; i < reference.Length; i++)
        {
            Assert.Equal(reference[i], files[i]);
        }

        Assert.Equal(referenceCounters, counters);
        Assert.False(await Delivered(recorder, TimeSpan.FromMilliseconds(100)));

        release.Set();
        Assert.True(await Delivered(recorder));
        lock (delivered)
        {
            Assert.Equal("opened 0", delivered[0]);
            Assert.Equal(reference.Length, delivered.Count(line => line.StartsWith("opened", StringComparison.Ordinal)));
            Assert.Equal(reference.Length, delivered.Count(line => line.StartsWith("closed", StringComparison.Ordinal)));
            Assert.Contains(delivered, line => line.StartsWith("dropped", StringComparison.Ordinal));
        }
    }

    private static void Note(List<string> list, string line)
    {
        lock (list)
        {
            list.Add(line);
        }
    }

    [Fact]
    public async Task A_stuck_receiver_that_catches_up_a_little_still_gets_growth_in_order_ending_with_the_files_size()
    {
        using var permits = new SemaphoreSlim(0);
        int entered = 0;
        var sizes = new List<long>();
        var ordinals = new List<long>();
        var kinds = new List<string>();
        void Pass(string kind)
        {
            Interlocked.Increment(ref entered);
            permits.Wait();
            lock (kinds)
            {
                kinds.Add(kind);
            }
        }

        var blocking = new SegmentEvents
        {
            Opened = (_, _) => Pass("opened"),
            Grown = (_, growth) =>
            {
                Pass("grown");
                lock (kinds)
                {
                    sizes.Add(growth.SizeBytes);
                    ordinals.Add(growth.FragmentOrdinal);
                }
            },
            Closed = (_, completed) => Pass(completed ? "closed" : "abandoned"),
        };
        var store = new InMemorySegmentStore();
        StreamRecorder recorder = NewRecorder(store, Options(10_000), blocking);

        // The receiver is stuck in the first call while more fragments are made than the queue holds.
        Task feeding = Task.Run(() =>
        {
            for (int second = 0; second < 1_030; second++)
            {
                recorder.Append(Key(second * S));
                recorder.Append(Delta((second * S) + F));
            }
        });
        Assert.True(await Finished(feeding), "the recorder was held up by the receiver");

        // Two calls get through, so the queue has room again; one more fragment, then the end.
        permits.Release(2);
        using (var cancel = new CancellationTokenSource(Wait))
        {
            while (Volatile.Read(ref entered) < 3)
            {
                await Task.Delay(1, cancel.Token);
            }
        }

        recorder.Append(Key(1_030 * S));
        recorder.Append(Delta((1_030 * S) + F));
        recorder.Complete();
        permits.Release(1_000_000);
        Assert.True(await Delivered(recorder));

        long size = store.Segments[0].Bytes.Length;
        lock (kinds)
        {
            Assert.Equal("opened", kinds[0]);
            Assert.Equal("closed", kinds[^1]);
            Assert.Single(kinds, kind => kind == "closed");
            Assert.True(kinds.Count < 1_031, "growth reports were not all queued");
            Assert.Equal(sizes.Order().ToArray(), sizes);
            Assert.Equal(ordinals.Order().ToArray(), ordinals);
            Assert.Equal(size, sizes[^1]);
            Assert.Equal(1_030, ordinals[^1]);
        }
    }

    [Fact]
    public async Task Fragments_are_numbered_from_zero_in_each_segment()
    {
        for (int second = 0; second < 5; second++)
        {
            FeedSecond(second);
        }

        await Finish();

        Assert.Equal([0L, 1L, 0L, 1L, 0L], _grown.Select(item => item.Growth.FragmentOrdinal));
    }

    [Fact]
    public async Task Each_kind_of_loss_is_reported_with_its_cause()
    {
        // The store failing.
        _store.FailWhen = operation => operation == "append";
        FeedSecond(0);
        FeedSecond(1);
        await Finish();
        Assert.Equal(DropCause.StorageFailure, Assert.Single(_drops).Cause);

        // The writer refusing a keyframe that has no parameter sets to start from.
        var refused = new List<DropRange>();
        StreamRecorder refusing = NewRecorder(new InMemorySegmentStore(), Options(2), new SegmentEvents { Dropped = refused.Add });
        refusing.Append(BareKey(0));
        refusing.Append(Delta(F));
        refusing.Append(Key(S));
        refusing.Complete();
        Assert.True(await Delivered(refusing));
        Assert.Equal(DropCause.GroupRefused, Assert.Single(refused).Cause);

        // A group that grows past what is kept.
        var oversize = new List<DropRange>();
        var small = new StreamRecorderOptions { MaxGopBytes = 200 };
        StreamRecorder big = NewRecorder(new InMemorySegmentStore(), small, new SegmentEvents { Dropped = oversize.Add });
        big.Append(Key(0));
        for (int i = 1; i < 25; i++)
        {
            big.Append(Delta(i * F));
        }

        big.Complete();
        Assert.True(await Delivered(big));
        Assert.Equal(DropCause.GroupOversize, oversize[0].Cause);

        // A keyframe on its own, with nothing to say how long it lasts.
        var lone = new List<DropRange>();
        StreamRecorder single = NewRecorder(new InMemorySegmentStore(), Options(2), new SegmentEvents { Dropped = lone.Add });
        single.Append(Key(0));
        single.Complete();
        Assert.True(await Delivered(single));
        Assert.Equal(DropCause.LoneKeyframe, Assert.Single(lone).Cause);
    }

    [Fact]
    public async Task A_loss_that_goes_on_is_told_again_once_a_minute_with_the_same_start_and_cause()
    {
        StreamRecorder recorder = NewRecorder(_store, Options(1_000), Collect());
        _store.FailWhen = operation => operation == "begin";
        for (int second = 0; second < 150; second++)
        {
            FeedSecond(recorder, second);
        }

        _store.FailWhen = static _ => false;
        FeedSecond(recorder, 150);
        FeedSecond(recorder, 151);
        recorder.Complete();
        Assert.True(await Delivered(recorder));

        Assert.True(_drops.Count >= 3, $"told {_drops.Count} time(s)");
        Assert.All(_drops, drop => Assert.Equal((StartUtc, DropCause.StorageFailure), (drop.Start, drop.Cause)));
        Assert.Equal(_drops.Select(drop => drop.End).Order().ToArray(), _drops.Select(drop => drop.End));
        Assert.True(_drops[0].End <= StartUtc.AddSeconds(65));
        Assert.Equal(StartUtc.AddSeconds(149), _drops[^1].End);
    }

    [Fact]
    public async Task A_stretch_dropped_after_a_storage_failure_is_reported_with_the_bounds_gapcheck_finds()
    {
        using var temp = new TempDirectory();
        StreamRecorder recorder = NewRecorder(_store, Options(100), Collect());

        FeedSecond(recorder, 0);
        FeedSecond(recorder, 1);
        _store.FailWhen = operation => operation == "append";
        FeedSecond(recorder, 2);
        _store.FailWhen = static _ => false;
        FeedSecond(recorder, 3);
        FeedSecond(recorder, 4);
        recorder.Complete();
        Assert.True(await Delivered(recorder));

        GapReport report = ScanOf(temp.Path);
        Gap gap = Assert.Single(report.Gaps);
        DropRange drop = Assert.Single(_drops);
        Assert.Equal(("gate", StreamRole.Main), (drop.CameraId, drop.Stream));
        Assert.True(Math.Abs((drop.Start - gap.From).TotalMilliseconds) <= 1, $"drop starts {drop.Start:O}, gap {gap.From:O}");
        Assert.True(Math.Abs((drop.End - gap.To).TotalMilliseconds) <= 1, $"drop ends {drop.End:O}, gap {gap.To:O}");
        Assert.Equal(StartUtc.AddSeconds(1), drop.Start);
        Assert.Equal(StartUtc.AddSeconds(2), drop.End);
    }

    [Fact]
    public async Task A_stretch_dropped_at_the_end_of_a_stream_ends_one_frame_after_its_last_dropped_frame()
    {
        FeedSecond(0);
        _store.FailWhen = operation => operation == "append";
        FeedSecond(1);
        await Finish();

        DropRange drop = Assert.Single(_drops);
        Assert.Equal(StartUtc, drop.Start);
        Assert.Equal(StartUtc.AddSeconds(2), drop.End);
    }

    [Fact]
    public async Task Frames_before_the_first_keyframe_and_after_a_break_are_counted_but_are_not_a_dropped_stretch()
    {
        _recorder.Append(Delta(0));
        _recorder.Append(Delta(F));
        FeedSecond(1);
        _recorder.FramesLost();
        _recorder.Append(Delta(5 * S));
        FeedSecond(6);
        await Finish();

        Assert.Empty(_drops);
    }

    [Fact]
    public async Task Frames_the_host_dropped_on_their_way_are_one_stretch_with_their_cause_that_gapcheck_finds_and_the_recorder_does_not_count()
    {
        using var temp = new TempDirectory();
        StreamRecorder recorder = NewRecorder(_store, Options(100), Collect());

        FeedSecond(recorder, 0);
        recorder.Append(Key(S));
        for (int i = 1; i <= 10; i++)
        {
            recorder.Append(Delta(S + (i * F)));
        }

        // Frames 11 to 24 of the second never reached the recorder: the write queue had no room.
        // The host says so when the drop begins and again, with its last frame so far, while it lasts.
        recorder.FramesLost(At(S + (11 * F)), At(S + (11 * F)), DropCause.WriterBehind);
        recorder.FramesLost(At(S + (11 * F)), At(S + (24 * F)), DropCause.WriterBehind);
        FeedSecond(recorder, 2);
        FeedSecond(recorder, 3);
        recorder.Complete();
        Assert.True(await Delivered(recorder));

        DropRange drop = Assert.Single(_drops);
        Assert.Equal(("gate", StreamRole.Main, DropCause.WriterBehind), (drop.CameraId, drop.Stream, drop.Cause));
        Assert.Equal(StartUtc.AddMilliseconds(1440), drop.Start);
        Assert.Equal(StartUtc.AddSeconds(2), drop.End);
        Gap gap = Assert.Single(ScanOf(temp.Path).Gaps);
        Assert.True(Math.Abs((drop.Start - gap.From).TotalMilliseconds) <= 1, $"drop starts {drop.Start:O}, gap {gap.From:O}");
        Assert.True(Math.Abs((drop.End - gap.To).TotalMilliseconds) <= 1, $"drop ends {drop.End:O}, gap {gap.To:O}");

        // The head of the group before the drop is written and ends the segment; the next one starts at the keyframe after it.
        Assert.Equal([0, 2], _store.Inner.Segments.Select(segment => (segment.Id.StartUtc - StartUtc).TotalSeconds));
        Assert.All(_store.Inner.Segments, segment => Assert.True(segment.Completed));
        Assert.Equal(0, recorder.Counters.FramesDropped);
        Assert.Equal(25 + 11 + 50, recorder.Counters.FramesWritten);
    }

    [Fact]
    public async Task A_stretch_the_host_dropped_that_a_new_session_ends_lasts_one_frame_past_its_last_frame()
    {
        FeedSecond(0);
        _recorder.FramesLost(At(S), At(S + (24 * F)), DropCause.WriterBehind);
        _recorder.BeginSession(VideoCodec.H264);
        FeedSecond(5);
        await Finish();

        DropRange drop = Assert.Single(_drops);
        Assert.Equal((StartUtc.AddSeconds(1), StartUtc.AddSeconds(2), DropCause.WriterBehind), (drop.Start, drop.End, drop.Cause));
    }

    [Fact]
    public async Task A_stretch_the_host_dropped_after_one_the_recorder_dropped_is_a_drop_of_its_own()
    {
        FeedSecond(0);
        _store.FailWhen = operation => operation == "append";
        FeedSecond(1);
        _store.FailWhen = static _ => false;
        _recorder.Append(Key(2 * S));
        _recorder.FramesLost(At((2 * S) + F), At((2 * S) + (24 * F)), DropCause.WriterBehind);
        FeedSecond(3);
        FeedSecond(4);
        await Finish();

        Assert.Equal(
            [(StartUtc, StartUtc.AddSeconds(1), DropCause.StorageFailure), (StartUtc.AddMilliseconds(2040), StartUtc.AddSeconds(3), DropCause.WriterBehind)],
            _drops.Select(drop => (drop.Start, drop.End, drop.Cause)));
    }

    [Fact]
    public async Task Reported_sizes_and_segments_are_those_of_the_files_on_disk()
    {
        using var temp = new TempDirectory();
        var store = new FileSegmentStore(temp.Path);
        var growth = new List<(SegmentId Id, SegmentGrowth Growth)>();
        var closed = new List<(SegmentId Id, bool Completed)>();
        var opened = new List<(SegmentId Id, long Bytes)>();
        var events = new SegmentEvents
        {
            Opened = (id, bytes) => opened.Add((id, bytes)),
            Grown = (id, g) => growth.Add((id, g)),
            Closed = (id, completed) => closed.Add((id, completed)),
        };
        StreamRecorder recorder = NewRecorder(store, Options(2), events);

        for (int second = 0; second < 5; second++)
        {
            FeedSecond(recorder, second);
        }

        recorder.Complete();
        Assert.True(await Delivered(recorder));

        Assert.Equal(3, opened.Count);
        Assert.Equal(3, closed.Count);
        Assert.All(closed, item => Assert.True(item.Completed));
        foreach ((SegmentId id, long headerBytes) in opened)
        {
            string path = Path.Combine(temp.Path, SegmentPath.For(id));
            byte[] file = File.ReadAllBytes(path);
            var mine = growth.Where(item => item.Id == id).Select(item => item.Growth).ToList();
            Assert.Equal(file.Length, mine[^1].SizeBytes);
            Assert.Equal(headerBytes, mine[0].FragmentOffset);
            for (int i = 0; i < mine.Count; i++)
            {
                (bool sync, long baseTime) = ReadFragmentAt(file, mine[i].FragmentOffset);
                Assert.True(sync);
                Assert.Equal(mine[i].FragmentTimeTicks, baseTime);
                long end = i + 1 < mine.Count ? mine[i + 1].FragmentOffset : file.Length;
                Assert.Equal(end, mine[i].SizeBytes);
            }
        }
    }

    /// <summary>Writes the segments of the in-memory store out as files, as gapcheck reads them, and scans them.</summary>
    private GapReport ScanOf(string root)
    {
        foreach (StoredSegment segment in _store.Inner.Segments)
        {
            string path = Path.Combine(root, SegmentPath.For(segment.Id));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, segment.Bytes);
        }

        return GapScanner.Scan(root, TimeSpan.FromMilliseconds(5));
    }

    /// <summary>Records the same ten seconds into a fresh store and returns the bytes of every segment.</summary>
    private static (byte[][] Files, RecorderCounters Counters, StreamRecorder Recorder) Record(SegmentEvents? events)
    {
        var store = new FaultInjectingSegmentStore();
        StreamRecorder recorder = NewRecorder(store, Options(3), events);
        for (int second = 0; second < 10; second++)
        {
            // Two seconds in which the store fails, so that there are drops to report as well.
            store.FailWhen = second is 4 ? (operation => operation == "append") : static _ => false;
            FeedSecond(recorder, second);
        }

        recorder.Complete();
        return ([.. store.Inner.Segments.Select(segment => segment.Bytes)], recorder.Counters, recorder);
    }

    private int HeaderBytes(int segment)
    {
        // The header is everything before the first moof box.
        byte[] file = _store.Inner.Segments[segment].Bytes;
        return Encoding.Latin1.GetString(file).IndexOf("moof", StringComparison.Ordinal) - 4;
    }

    /// <summary>Reads the fragment that begins at <paramref name="offset"/>: whether its first sample is a sync sample and its decode time.</summary>
    private static (bool Sync, long BaseTime) ReadFragmentAt(byte[] file, long offset)
    {
        int at = (int)offset;
        Assert.Equal("moof", Encoding.ASCII.GetString(file, at + 4, 4));
        int end = at + (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
        int tfdt = FindBox(file, at + 8, end, "tfdt");
        int trun = FindBox(file, at + 8, end, "trun");
        long baseTime = (long)BinaryPrimitives.ReadUInt64BigEndian(file.AsSpan(tfdt + 12));
        uint firstFlags = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(trun + 8 + 4 + 4 + 4 + 8));
        return ((firstFlags & 0x00010000) == 0, baseTime);
    }

    /// <summary>The offset of the first box of this type in [start, end), looking inside traf.</summary>
    private static int FindBox(byte[] file, int start, int end, string type)
    {
        for (int at = start; at < end;)
        {
            int size = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
            string name = Encoding.ASCII.GetString(file, at + 4, 4);
            if (name == type)
            {
                return at;
            }

            if (name == "traf")
            {
                int inside = FindBox(file, at + 8, at + size, type);
                if (inside >= 0)
                {
                    return inside;
                }
            }

            at += size;
        }

        return -1;
    }

    private sealed class LoggingStore(InMemorySegmentStore inner, System.Collections.Concurrent.ConcurrentQueue<string> log) : ISegmentStore
    {
        public ISegmentWriter Begin(SegmentId id, ReadOnlyMemory<byte> header)
        {
            ISegmentWriter writer = inner.Begin(id, header);
            log.Enqueue("store begun");
            return new Writer(writer, log);
        }

        public IEnumerable<SegmentEntry> List() => inner.List();

        public Stream? OpenRead(SegmentId id) => inner.OpenRead(id);

        public bool IsWriting(SegmentId id) => inner.IsWriting(id);

        public void Delete(SegmentId id) => inner.Delete(id);

        private sealed class Writer(ISegmentWriter writer, System.Collections.Concurrent.ConcurrentQueue<string> log) : ISegmentWriter
        {
            public void Append(ReadOnlyMemory<byte> fragment)
            {
                writer.Append(fragment);
                log.Enqueue("store appended");
            }

            public void Complete()
            {
                writer.Complete();
                log.Enqueue("store completed");
            }

            public void Dispose() => writer.Dispose();
        }
    }
}
