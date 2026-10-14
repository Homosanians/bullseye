using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Mp4;
using Bullseye.Media.Recording;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Mp4;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using Bullseye.Tools.GapCheck;
using Microsoft.Extensions.Logging;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// Streams on one shared write-queue budget, with a writing thread the test runs by hand: nothing is
/// written until the test says so, as on a disk that has stalled.
/// </summary>
public class RecordingFeedBudgetTests
{
    private static readonly int KeyBytes = TestStreams.Keyframe264().Length;
    private static readonly int DeltaBytes = TestStreams.Delta264().Length;
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    private readonly Queue<Action> _queued = new();
    private readonly InMemorySegmentStore _store = new();
    private readonly RecordedLog _log = new();
    private readonly List<DropRange> _drops = [];
    private bool _writerStopped;

    private bool Post(Action work)
    {
        if (_writerStopped)
        {
            return false;
        }

        _queued.Enqueue(work);
        return true;
    }

    private SegmentEvents Events() => new()
    {
        Dropped = drop =>
        {
            lock (_drops)
            {
                _drops.Add(drop);
            }
        },
    };

    private RecordingFeed Feed(StreamRole role, WriteQueueBudget budget, ISegmentStore? store = null, ILogger? logger = null, SegmentEvents? events = null)
    {
        var feed = new RecordingFeed(
            new StreamRecorder("gate", role, store ?? _store, new StreamRecorderOptions(), _log, events ?? Events()),
            Post,
            budget,
            logger ?? _log);
        feed.BeginSession(VideoCodec.H264);
        return feed;
    }

    private void RunQueued()
    {
        while (_queued.TryDequeue(out Action? work))
        {
            work();
        }
    }

    private List<DropRange> Drops()
    {
        lock (_drops)
        {
            return [.. _drops];
        }
    }

    private List<LoggedLine> Lines(string text, int atLeast)
    {
        Assert.True(SpinWait.SpinUntil(() => _log.Lines.Count(line => line.Message.Contains(text, StringComparison.Ordinal)) >= atLeast, Soon), $"fewer than {atLeast} lines with \"{text}\"");
        return [.. _log.Lines.Where(line => line.Message.Contains(text, StringComparison.Ordinal))];
    }

    /// <summary>One group of pictures: a keyframe at <paramref name="second"/> and 24 delta frames, 25 fps.</summary>
    private static void Second(RecordingFeed feed, int second, int frames = 25)
    {
        feed.Append(Key(second * S));
        for (int i = 1; i < frames; i++)
        {
            feed.Append(Delta((second * S) + (i * F)));
        }
    }

    /// <summary>The same, with the writing thread keeping up: every frame is written before the next arrives.</summary>
    private void SecondWritten(RecordingFeed feed, int second)
    {
        feed.Append(Key(second * S));
        RunQueued();
        for (int i = 1; i < 25; i++)
        {
            feed.Append(Delta((second * S) + (i * F)));
            RunQueued();
        }
    }

    private static async Task<bool> Delivered(RecordingFeed feed)
    {
        try
        {
            await feed.Recorder.ReportsDelivered().WaitAsync(Soon);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    [Fact]
    public void When_the_disk_stalls_the_main_stream_gives_way_and_the_sub_stream_is_recorded_whole()
    {
        // Room for eight keyframes in all; main may use six of them.
        var budget = new WriteQueueBudget(8L * KeyBytes, WriteQueuePriority.ProtectLowQuality);
        RecordingFeed main = Feed(StreamRole.Main, budget);
        RecordingFeed sub = Feed(StreamRole.Sub, budget);

        // The writing thread does nothing while ten keyframes of main and two of sub arrive.
        for (int i = 0; i < 10; i++)
        {
            main.Append(Key(i * S));
            if (i < 2)
            {
                sub.Append(Key(i * S));
            }
        }

        Assert.Equal(4, main.FramesDropped);
        Assert.Equal(0, sub.FramesDropped);
        Assert.Equal(8L * KeyBytes, budget.UsedBytes);
        Assert.True(main.SlowDisk.Dropping);
        Assert.Equal(StartUtc.AddSeconds(6), main.SlowDisk.DroppingSince);
        Assert.False(sub.SlowDisk.Dropping);

        RunQueued();
        Assert.Equal(0, budget.UsedBytes);
        Assert.Equal(0, budget.DoubleReleases);
    }

    [Fact]
    public void Protecting_high_quality_the_sub_stream_gives_way_and_the_main_stream_is_recorded_whole()
    {
        var budget = new WriteQueueBudget(8L * KeyBytes, WriteQueuePriority.ProtectHighQuality);
        RecordingFeed main = Feed(StreamRole.Main, budget);
        RecordingFeed sub = Feed(StreamRole.Sub, budget);

        for (int i = 0; i < 10; i++)
        {
            sub.Append(Key(i * S));
            if (i < 2)
            {
                main.Append(Key(i * S));
            }
        }

        Assert.Equal((0L, 4L), (main.FramesDropped, sub.FramesDropped));
        RunQueued();
        Assert.Equal(0, budget.UsedBytes);
    }

    [Fact]
    public void With_equal_priority_whoever_comes_first_gets_the_room_and_both_are_refused_once_it_is_gone()
    {
        var budget = new WriteQueueBudget(8L * KeyBytes, WriteQueuePriority.Equal);
        RecordingFeed main = Feed(StreamRole.Main, budget);
        RecordingFeed sub = Feed(StreamRole.Sub, budget);

        for (int i = 0; i < 7; i++)
        {
            main.Append(Key(i * S));
        }

        for (int i = 0; i < 3; i++)
        {
            sub.Append(Key(i * S));
        }

        main.Append(Key(7 * S));

        // Main took seven, sub the eighth; then both are refused.
        Assert.Equal((1L, 2L), (main.FramesDropped, sub.FramesDropped));
        Assert.True(main.SlowDisk.Dropping && sub.SlowDisk.Dropping);
    }

    [Fact]
    public void Several_cameras_share_one_budget_and_every_main_stream_gives_way_before_any_sub_stream()
    {
        var budget = new WriteQueueBudget(16L * KeyBytes, WriteQueuePriority.ProtectLowQuality);
        var mains = new List<RecordingFeed>();
        var subs = new List<RecordingFeed>();
        foreach (string camera in new[] { "gate", "yard", "door", "shed" })
        {
            mains.Add(NewFeed(camera, StreamRole.Main, budget));
            subs.Add(NewFeed(camera, StreamRole.Sub, budget));
        }

        // The disk takes nothing. Four seconds of one keyframe a second on every main stream, and only
        // then the sub streams: however hard the mains push, a quarter is left for the subs.
        for (int second = 0; second < 4; second++)
        {
            for (int camera = 0; camera < 4; camera++)
            {
                mains[camera].Append(Key(second * S));
            }
        }

        Assert.Equal(12L * KeyBytes, budget.Snapshot().MainBytes);
        Assert.Equal(4, mains.Sum(feed => feed.FramesDropped));
        Assert.All(mains, feed => Assert.True(feed.SlowDisk.Dropping));

        for (int camera = 0; camera < 4; camera++)
        {
            subs[camera].Append(Key(3 * S));
        }

        Assert.Equal(4L * KeyBytes, budget.Snapshot().SubBytes);
        Assert.Equal(0, subs.Sum(feed => feed.FramesDropped));

        // Only once the whole budget is gone is a sub stream refused too.
        subs[0].Append(Key(4 * S));
        Assert.Equal(1, subs[0].FramesDropped);
        RunQueued();
        Assert.Equal(0, budget.UsedBytes);

        RecordingFeed NewFeed(string camera, StreamRole role, WriteQueueBudget shared)
        {
            var feed = new RecordingFeed(new StreamRecorder(camera, role, _store, new StreamRecorderOptions(), _log), Post, shared, _log);
            feed.BeginSession(VideoCodec.H264);
            return feed;
        }
    }

    [Fact]
    public async Task A_drop_is_whole_groups_up_to_the_keyframe_that_fits_reported_with_its_cause_and_logged_when_it_begins_and_ends()
    {
        var budget = new WriteQueueBudget(2L * KeyBytes, WriteQueuePriority.Equal);
        RecordingFeed feed = Feed(StreamRole.Main, budget);
        feed.Append(Key(0));
        feed.Append(Key(S));
        feed.Append(Key(2 * S)); // no room: the drop begins
        feed.Append(Delta((2 * S) + F));
        Assert.Empty(Drops());

        RunQueued();
        feed.Append(Delta((2 * S) + (2 * F))); // room again, but not in the middle of a group
        Assert.True(feed.SlowDisk.Dropping);
        feed.Append(Key(3 * S));
        Assert.False(feed.SlowDisk.Dropping);
        feed.Append(Delta((3 * S) + F));
        RunQueued();
        feed.Append(Key(4 * S));
        feed.Complete();
        RunQueued();
        Assert.True(await Delivered(feed));

        DropRange drop = Assert.Single(Drops());
        Assert.Equal(("gate", StreamRole.Main, DropCause.WriterBehind), (drop.CameraId, drop.Stream, drop.Cause));
        Assert.Equal((StartUtc.AddSeconds(2), StartUtc.AddSeconds(3)), (drop.Start, drop.End));
        Assert.Equal(3, feed.FramesDropped);
        Assert.Equal(0, feed.Recorder.Counters.FramesDropped);
        Assert.Equal(1, feed.DropsReported);
        Assert.Equal(new SlowDiskState(false, null, StartUtc.AddSeconds(3), 1, 3, 0, 0, 1, StartUtc.AddSeconds(2)), feed.SlowDisk);

        List<LoggedLine> lines = Lines("disk is too slow", atLeast: 2);
        Assert.Equal(2, lines.Count);
        Assert.All(lines, line => Assert.Equal((LogLevel.Warning, "gate", "main"), (line.Level, line.Properties["Camera"], line.Properties["Stream"])));
        LoggedLine ended = Assert.Single(lines, line => line.Properties.ContainsKey("Frames"));
        Assert.Equal(3L, ended.Properties["Frames"]);
        Assert.Equal(StartUtc.AddSeconds(2), ended.Properties["From"]);
        Assert.Equal(StartUtc.AddSeconds(3), ended.Properties["To"]);

        // Nothing of the drop is in the files; what came after it is, from its keyframe.
        Assert.Equal([0, 3], _store.Segments.Select(segment => (segment.Id.StartUtc - StartUtc).TotalSeconds));
        Assert.Equal(0, budget.UsedBytes);
    }

    [Fact]
    public async Task The_segments_around_a_drop_play_and_the_gap_in_the_files_is_the_drop()
    {
        using var temp = new TempDirectory();
        var store = new FileSegmentStore(temp.Path);

        // Room for a keyframe and ten delta frames.
        var budget = new WriteQueueBudget(KeyBytes + (10L * DeltaBytes), WriteQueuePriority.Equal);
        RecordingFeed feed = Feed(StreamRole.Main, budget, store);
        SecondWritten(feed, 0);

        // The disk stalls: frame 11 of the second group finds the budget full, and the rest of that group and the whole next one go.
        Second(feed, 1);
        Second(feed, 2);
        RunQueued();
        SecondWritten(feed, 3);
        SecondWritten(feed, 4);
        feed.Complete();
        RunQueued();
        Assert.True(await Delivered(feed));

        DropRange drop = Assert.Single(Drops());
        Assert.Equal((StartUtc.AddMilliseconds(1440), StartUtc.AddSeconds(3), DropCause.WriterBehind), (drop.Start, drop.End, drop.Cause));
        Assert.Equal(14 + 25, feed.FramesDropped);
        GapReport report = GapScanner.Scan(temp.Path, TimeSpan.FromMilliseconds(5));
        Gap gap = Assert.Single(report.Gaps);
        Assert.True(Math.Abs((drop.Start - gap.From).TotalMilliseconds) <= 1, $"drop starts {drop.Start:O}, gap {gap.From:O}");
        Assert.True(Math.Abs((drop.End - gap.To).TotalMilliseconds) <= 1, $"drop ends {drop.End:O}, gap {gap.To:O}");
        Assert.Empty(report.TruncatedFiles);
        Assert.Empty(report.UnreadableFiles);
        Assert.Empty(report.Overlaps);
        foreach (string file in Directory.EnumerateFiles(temp.Path, "*.mp4", SearchOption.AllDirectories))
        {
            using FileStream stream = File.OpenRead(file);
            FragmentScan scan = FragmentReader.Read(stream);
            Assert.False(scan.Truncated);
            Assert.NotEmpty(scan.Fragments);
        }

        Assert.Equal(0, budget.UsedBytes);
    }

    /// <summary>
    /// A disk steadily too slow: it writes one queued piece of work for every two frames that arrive, for 120 groups of
    /// 25 frames. Returns the segments as a reader finds them: how many frames each fragment holds.
    /// </summary>
    private async Task<List<int[]>> SteadyOverload(RecordingFeed feed)
    {
        int arrived = 0;
        for (int second = 0; second < 120; second++)
        {
            for (int i = 0; i < 25; i++)
            {
                feed.Append(i == 0 ? Key(second * S) : Delta((second * S) + (i * F)));
                if (++arrived % 2 == 0 && _queued.TryDequeue(out Action? work))
                {
                    work();
                }
            }
        }

        feed.Complete();
        RunQueued();
        Assert.True(await Delivered(feed));
        return
        [
            .. _store.Segments.Select(segment =>
            {
                using MemoryStream stream = segment.Open();
                return FragmentReader.Read(stream).Fragments.Select(fragment => fragment.SampleCount).ToArray();
            }),
        ];
    }

    [Fact]
    public async Task On_a_disk_steadily_too_slow_whole_runs_of_groups_are_written_and_whole_runs_dropped_not_one_of_each_per_group()
    {
        // Room for eight groups; the disk keeps up with half of what arrives.
        var budget = new WriteQueueBudget(8L * (KeyBytes + (24L * DeltaBytes)), WriteQueuePriority.Equal);
        RecordingFeed feed = Feed(StreamRole.Main, budget);

        List<int[]> segments = await SteadyOverload(feed);

        // Before the fix every group was a drop and a segment of its own: 118 of each in 120 groups.
        Assert.True(segments.Count <= 12, $"{segments.Count} segments in 120 groups");
        Assert.True(Drops().Count <= 12, $"{Drops().Count} drops in 120 groups");
        Assert.InRange(feed.FramesDropped, 1000, 2000);

        // A drop resumes at a keyframe and what follows is whole groups: only a segment's last fragment, the head of the
        // group in which the next drop began, may be short.
        Assert.All(segments, fragments =>
        {
            Assert.True(fragments.Length >= 4, $"a segment of {fragments.Length} fragment(s)");
            Assert.All(fragments[..^1], samples => Assert.Equal(25, samples));
        });
        Assert.All(Drops(), drop => Assert.Equal(0, (drop.End - StartUtc).Ticks % TimeSpan.TicksPerSecond));
    }

    [Fact]
    public async Task On_a_disk_steadily_too_slow_with_room_for_about_one_group_every_group_written_is_whole()
    {
        // The reviewer's case: room for a keyframe and 30 delta frames, a group being a keyframe and 24.
        var budget = new WriteQueueBudget(KeyBytes + (30L * DeltaBytes), WriteQueuePriority.Equal);
        RecordingFeed feed = Feed(StreamRole.Main, budget);

        List<int[]> segments = await SteadyOverload(feed);

        // Room for one group cannot carry more than one at a time; but no group is resumed and then cut short.
        Assert.True(segments.Count <= 60, $"{segments.Count} segments in 120 groups");
        Assert.All(segments, fragments => Assert.All(fragments[..^1], samples => Assert.Equal(25, samples)));
        Assert.All(segments, fragments => Assert.Equal(25, fragments[0]));
    }

    [Fact]
    public void Drops_less_than_five_minutes_apart_are_one_episode_of_a_slow_disk_and_a_later_one_begins_another()
    {
        var budget = new WriteQueueBudget(1L * KeyBytes, WriteQueuePriority.Equal);
        RecordingFeed feed = Feed(StreamRole.Main, budget);
        void DropAt(int second)
        {
            feed.Append(Key(second * S));
            feed.Append(Key((second + 1) * S)); // refused: a drop
            RunQueued();
            feed.Append(Key((second + 2) * S)); // fits: the drop ends
            RunQueued();
        }

        DropAt(0);
        DropAt(60);
        DropAt(240);
        Assert.Equal(StartUtc.AddSeconds(1), feed.SlowDisk.SlowSince);
        Assert.Equal(StartUtc.AddSeconds(242), feed.SlowDisk.LastDropEnded);

        // Five minutes without a drop end the episode; the next drop begins a new one.
        DropAt(542);
        Assert.Equal(StartUtc.AddSeconds(543), feed.SlowDisk.SlowSince);
        Assert.Equal(4, feed.SlowDisk.DropsBegun);
    }

    [Fact]
    public void A_keyframe_that_can_never_fit_during_a_drop_for_a_slow_disk_is_counted_and_said_as_a_configuration_problem()
    {
        var budget = new WriteQueueBudget(2L * KeyBytes, WriteQueuePriority.Equal);
        RecordingFeed feed = Feed(StreamRole.Main, budget);
        feed.Append(Key(0));
        feed.Append(Key(S));
        feed.Append(Key(2 * S)); // the disk is too slow: a drop begins
        RunQueued();
        feed.Append(new AccessUnit(At(3 * S), true, new byte[(2 * KeyBytes) + 1])); // larger than the budget can ever hold
        feed.Append(Delta((3 * S) + F));

        Assert.Equal((1L, 2L), (feed.SlowDisk.FramesDroppedSlowDisk, feed.SlowDisk.FramesDroppedTooLarge));
        LoggedLine line = Assert.Single(Lines("can ever hold", atLeast: 1));
        Assert.Equal(LogLevel.Error, line.Level);
    }

    [Fact]
    public void A_frame_the_writer_never_takes_gives_its_bytes_back()
    {
        var budget = new WriteQueueBudget(8L * KeyBytes, WriteQueuePriority.Equal);
        RecordingFeed feed = Feed(StreamRole.Main, budget);
        _writerStopped = true;

        feed.Append(Key(0));

        Assert.Equal(0, budget.UsedBytes);
        Assert.Equal(1, feed.FramesDropped);
        Assert.Equal(1, feed.SlowDisk.FramesDroppedWriterStopped);
        Assert.Equal(0, feed.QueuedBytes);
    }

    [Fact]
    public async Task A_receiver_of_reports_that_throws_does_not_stop_the_recording()
    {
        var budget = new WriteQueueBudget(KeyBytes + (2L * DeltaBytes), WriteQueuePriority.Equal);
        RecordingFeed feed = Feed(StreamRole.Main, budget, events: new SegmentEvents { Dropped = _ => throw new InvalidOperationException("the index is gone") });
        feed.Append(Key(0));
        feed.Append(Delta(F));
        feed.Append(Delta(2 * F));
        feed.Append(Delta(3 * F)); // no room
        RunQueued();
        feed.Append(Key(4 * F));
        feed.Append(Delta(5 * F));
        RunQueued();
        feed.Append(Key(6 * F));
        feed.Complete();
        RunQueued();
        Assert.True(await Delivered(feed));

        Assert.Equal(2, _store.Segments.Count);
        Assert.Equal(0, budget.UsedBytes);
    }

    [Fact]
    public void A_budget_made_smaller_while_the_queues_are_full_refuses_until_they_drain_and_then_takes_frames_again()
    {
        var budget = new WriteQueueBudget(8L * KeyBytes, WriteQueuePriority.Equal);
        RecordingFeed feed = Feed(StreamRole.Main, budget);
        for (int i = 0; i < 6; i++)
        {
            feed.Append(Key(i * S));
        }

        budget.Reconfigure(2L * KeyBytes, WriteQueuePriority.Equal);

        // What was queued stays queued and counted; the next frame finds no room.
        feed.Append(Key(6 * S));
        Assert.Equal((6L * KeyBytes, 1L), (budget.UsedBytes, feed.FramesDropped));

        // The writer catches up: every queued frame is written, the segment ends where the drop began, and the bytes are given back.
        RunQueued();
        Assert.Equal(0, budget.UsedBytes);
        Assert.Equal(6, feed.Recorder.Counters.FramesWritten);

        feed.Append(Key(7 * S));
        feed.Append(Key(8 * S));
        feed.Append(Key(9 * S));
        Assert.Equal((2L * KeyBytes, 2L), (budget.UsedBytes, feed.FramesDropped));
        RunQueued();
        Assert.Equal(0, budget.UsedBytes);
        Assert.Equal(0, budget.DoubleReleases);
    }

    [Fact]
    public async Task A_new_session_ends_the_drop_so_the_time_the_camera_was_away_is_not_dropped_footage()
    {
        var budget = new WriteQueueBudget(KeyBytes + (2L * DeltaBytes), WriteQueuePriority.Equal);
        RecordingFeed feed = Feed(StreamRole.Main, budget);
        feed.Append(Key(0));
        feed.Append(Delta(F));
        feed.Append(Delta(2 * F));
        feed.Append(Delta(3 * F)); // no room: the drop begins
        feed.Append(Delta(4 * F));
        RunQueued();

        // The camera went away and came back a minute later; its new session's first keyframe fits.
        feed.BeginSession(VideoCodec.H264);
        Assert.False(feed.SlowDisk.Dropping);
        feed.Append(Key(62 * S));
        feed.Append(Delta((62 * S) + F));
        feed.Complete();
        RunQueued();

        Assert.True(await Delivered(feed));
        DropRange drop = Assert.Single(Drops());
        Assert.Equal((StartUtc.AddMilliseconds(120), StartUtc.AddMilliseconds(200)), (drop.Start, drop.End));
        Assert.Equal(1, feed.DropsReported);
        Assert.Equal(StartUtc.AddMilliseconds(160), feed.SlowDisk.LastDropEnded);
        Assert.Equal(2, feed.FramesDropped);
    }

    [Fact]
    public void A_frame_of_no_bytes_asks_the_budget_for_nothing()
    {
        var budget = new WriteQueueBudget(1L * KeyBytes, WriteQueuePriority.Equal);
        RecordingFeed feed = Feed(StreamRole.Main, budget);
        feed.Append(Key(0));
        feed.Append(new AccessUnit(At(F), false, ReadOnlyMemory<byte>.Empty));

        Assert.False(feed.SlowDisk.Dropping);
        Assert.Equal(0, feed.FramesDropped);
        RunQueued();
        Assert.Equal(0, budget.UsedBytes);
    }

    [Fact]
    public void A_frame_the_budget_can_never_hold_is_a_configuration_problem_not_a_slow_disk()
    {
        var budget = new WriteQueueBudget(KeyBytes - 1, WriteQueuePriority.Equal);
        RecordingFeed feed = Feed(StreamRole.Main, budget);

        feed.Append(Key(0));
        feed.Append(Key(S));

        Assert.Equal(new SlowDiskState(true, StartUtc, null, 0, 0, 2, 0, 1, StartUtc), feed.SlowDisk);
        LoggedLine line = Assert.Single(Lines("can ever hold", atLeast: 1));
        Assert.Equal(LogLevel.Error, line.Level);
        Assert.Equal(WriteQueueBudget.SmallestBytesFor(KeyBytes), line.Properties["SmallestBytes"]);
        Assert.DoesNotContain(_log.Lines, logged => logged.Message.Contains("disk is too slow", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Drops_are_logged_at_most_once_a_minute_per_stream_and_the_next_line_counts_the_ones_left_out()
    {
        var budget = new WriteQueueBudget(1L * KeyBytes, WriteQueuePriority.Equal);
        RecordingFeed feed = Feed(StreamRole.Main, budget);

        // Every second the disk is too slow for one keyframe: thirty short drops in half a minute.
        for (int second = 0; second < 60; second += 2)
        {
            feed.Append(Key(second * S));
            feed.Append(Key((second + 1) * S)); // refused
            RunQueued();
        }

        // A minute after the first, the next drop is logged again, and says how many were not.
        feed.Append(Key(60 * S));
        feed.Append(Key(61 * S));
        feed.Append(Key(62 * S)); // refused, but the next ends it
        RunQueued();
        feed.Append(Key(63 * S));
        RunQueued();

        Assert.Equal(31, feed.DropsReported);
        List<LoggedLine> begun = Lines("its frames are dropped", atLeast: 2);
        await Task.Delay(100); // a third line would have to come from a pool thread
        begun = [.. _log.Lines.Where(line => line.Message.Contains("its frames are dropped", StringComparison.Ordinal))];
        Assert.Equal(2, begun.Count);
        LoggedLine next = Assert.Single(begun, line => (long)line.Properties["UnloggedDrops"]! > 0);
        Assert.Equal((29L, 29L), ((long)next.Properties["UnloggedDrops"]!, (long)next.Properties["UnloggedFrames"]!));
        Assert.Equal(2, Lines("were dropped", atLeast: 2).Count);
    }

    [Fact]
    public async Task A_drop_that_lasts_is_told_to_the_recorder_once_a_minute_so_it_is_not_all_lost_with_the_process()
    {
        var budget = new WriteQueueBudget(2L * KeyBytes, WriteQueuePriority.Equal);
        RecordingFeed feed = Feed(StreamRole.Main, budget);
        feed.Append(Key(0));
        feed.Append(Key(S));

        // The disk has stalled for good: three minutes of frames are offered and none fits.
        for (int second = 2; second < 182; second++)
        {
            feed.Append(Key(second * S));
        }

        int queued = _queued.Count;
        RunQueued();
        Assert.True(await Delivered(feed));

        // Two frames, a note when it began and one for each minute: no queued work per dropped frame.
        Assert.True(queued <= 2 + 2 + 4, $"{queued} pieces of work queued for 180 dropped frames");
        List<DropRange> told = Drops();
        Assert.NotEmpty(told);
        Assert.All(told, drop => Assert.Equal((StartUtc.AddSeconds(2), DropCause.WriterBehind), (drop.Start, drop.Cause)));
        Assert.True(told[^1].End >= StartUtc.AddSeconds(120), $"the stretch is told only up to {told[^1].End:O}");
        Assert.True(feed.SlowDisk.Dropping);
    }

    [Fact(Timeout = 60_000)]
    public async Task A_log_that_holds_up_whoever_writes_to_it_does_not_hold_up_the_frames()
    {
        using var log = new GatedLogFactory(_log, holdAt: "too slow");
        var budget = new WriteQueueBudget(2L * KeyBytes, WriteQueuePriority.Equal);
        RecordingFeed feed = Feed(StreamRole.Main, budget, logger: log.CreateLogger("test"));
        // On a thread of its own, so that a feed which wrote the line itself would fail this test by timing out instead of hanging the run.
        await Task.Run(() =>
        {
            feed.Append(Key(0));
            feed.Append(Key(S));
            feed.Append(Key(2 * S)); // the drop begins, and its line is held for as long as the test lasts
        }).WaitAsync(Soon);

        await log.Held.WaitAsync(Soon);
        RunQueued();
        for (int i = 3; i < 100; i++)
        {
            feed.Append(Key(i * S));
            RunQueued();
        }

        Assert.Equal(1, feed.FramesDropped);
        Assert.Equal(1, feed.DropsReported);
        Assert.Equal(98, feed.Recorder.Counters.FramesWritten);
    }

    /// <summary>Frames of <paramref name="role"/> hold all of <paramref name="budget"/> but <paramref name="freeBytes"/>.</summary>
    private static WriteQueueReservation Occupy(WriteQueueBudget budget, StreamRole role, long freeBytes)
    {
        long bytes = budget.TotalBytes - budget.UsedBytes - freeBytes;
        Assert.True(budget.TryReserve(role, bytes, out WriteQueueReservation? held));
        return held;
    }

    [Fact]
    public void A_drop_ends_only_once_there_is_room_for_the_keyframe_and_a_group_as_large_as_the_last_even_when_the_stream_holds_little()
    {
        // Equal: main may hold all of the budget, so its own low water is met at once; the sub streams hold the room.
        long group = KeyBytes + (24L * DeltaBytes);
        var budget = new WriteQueueBudget(8 * (KeyBytes + group), WriteQueuePriority.Equal);
        RecordingFeed main = Feed(StreamRole.Main, budget);
        SecondWritten(main, 0);

        // The sub streams fill the budget: main's next keyframe is refused and a drop begins.
        WriteQueueReservation sub = Occupy(budget, StreamRole.Sub, freeBytes: KeyBytes - 1);
        Second(main, 1);
        Assert.True(main.SlowDisk.Dropping);
        Assert.Equal(0, budget.Snapshot().MainBytes);

        // Room for the keyframe but not for a group after it: the drop goes on.
        sub.Release();
        sub = Occupy(budget, StreamRole.Sub, freeBytes: KeyBytes + group - 1);
        Second(main, 2);
        Assert.True(main.SlowDisk.Dropping);
        Assert.Equal(50, main.FramesDropped);

        // Room for both: the next keyframe ends it.
        sub.Release();
        sub = Occupy(budget, StreamRole.Sub, freeBytes: KeyBytes + group);
        main.Append(Key(3 * S));
        Assert.False(main.SlowDisk.Dropping);
        Assert.Equal(1, main.DropsReported);

        RunQueued();
        sub.Release();
        Assert.Equal(0, budget.UsedBytes);
    }

    [Fact]
    public void The_size_of_the_last_group_is_measured_anew_in_each_session()
    {
        long group = KeyBytes + (24L * DeltaBytes);
        var budget = new WriteQueueBudget(16 * (KeyBytes + group), WriteQueuePriority.Equal);
        RecordingFeed main = Feed(StreamRole.Main, budget);

        // A long group the old session never finished: a keyframe and six groups' worth of delta frames.
        main.Append(Key(0));
        RunQueued();
        for (int i = 1; i < 6 * 25; i++)
        {
            main.Append(Delta(i * F));
            RunQueued();
        }

        // The camera comes back. Its first frame is a delta frame, and the disk has no room for it.
        main.BeginSession(VideoCodec.H264);
        RunQueued();
        WriteQueueReservation sub = Occupy(budget, StreamRole.Sub, freeBytes: DeltaBytes - 1);
        main.Append(Delta(60 * S));
        Assert.True(main.SlowDisk.Dropping);

        // Room for the keyframe and for a group of this session's own size, though not for the old session's long one:
        // the session's first keyframe ends the drop.
        sub.Release();
        sub = Occupy(budget, StreamRole.Sub, freeBytes: KeyBytes + group);
        main.Append(Key((60 * S) + F));
        Assert.False(main.SlowDisk.Dropping);

        RunQueued();
        sub.Release();
        Assert.Equal(0, budget.UsedBytes);
    }
}
