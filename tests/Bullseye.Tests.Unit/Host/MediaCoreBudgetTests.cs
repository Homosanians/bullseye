using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Delivery;
using Bullseye.Tests.Unit.Mp4;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Extensions.Logging;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// The media core on a disk that stalls: its one writing thread is held by the test, so nothing queued is
/// written until the test lets it go. Stand-in cameras, no sockets; a group of pictures is a keyframe and a
/// delta frame, 80 ms long. Bounded in frames and steps; a clock is only the ceiling of a wait.
/// </summary>
public sealed class MediaCoreBudgetTests : IDisposable
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);
    private static readonly long GroupBytes = TestStreams.Keyframe264().Length + TestStreams.Delta264().Length;

    private readonly TempDirectory _directory = new();
    private readonly SharedStore _store = new();
    private readonly RecordedLog _log = new();
    private readonly StandInCameras _cameras = new();
    private readonly ManualResetEventSlim _writerHeld = new();
    private readonly ManualResetEventSlim _writerReleased = new();
    private readonly List<SegmentIndex> _indexes = [];

    public void Dispose()
    {
        _writerReleased.Set();
        _cameras.Dispose();
        foreach (SegmentIndex index in _indexes)
        {
            index.Dispose();
        }

        _directory.Dispose();
        _writerHeld.Dispose();
        _writerReleased.Dispose();
    }

    private static CoreCamera Camera(string id, bool mainRecorded = true, bool subRecorded = true) => new(
        id,
        null,
        null,
        [
            new CoreStream(StreamRole.Main, new Uri($"rtsp://192.0.2.1/{id}/main"), TimeSpan.FromSeconds(20), mainRecorded),
            new CoreStream(StreamRole.Sub, new Uri($"rtsp://192.0.2.1/{id}/sub"), TimeSpan.FromSeconds(20), subRecorded),
        ],
        CoreConfiguration.DefaultRetention);

    private static CoreConfiguration Config(long version, long budget, WriteQueuePriority priority, params CoreCamera[] cameras) =>
        CoreConfiguration.Empty with { Version = version, WriteQueueBudgetBytes = budget, SlowDiskPriority = priority, Cameras = cameras };

    private SegmentIndex NewIndex()
    {
        SegmentIndex index = SegmentIndex.OpenOrRebuild(Path.Combine(_directory.Path, SegmentIndex.FileName), _store, TimeProvider.System, out _, fill: false, verify: false);
        _indexes.Add(index);
        return index;
    }

    private MediaCore Started(CoreConfiguration configuration, SegmentIndex? index = null, ILoggerFactory? loggers = null)
    {
        var core = new MediaCore(
            "volume",
            configuration,
            _store,
            loggers ?? new RecordedLogFactory(_log),
            TimeProvider.System,
            static () => 0,
            new MediaCoreOptions
            {
                Sessions = _cameras.Sessions,
                Index = index,
                ReceiverStopTimeout = TimeSpan.FromSeconds(2),
                WriterStopTimeout = TimeSpan.FromSeconds(2),
            });
        core.Start();
        Until(() => _cameras.Total >= core.Streams.Count, "a session did not begin");

        // The two groups each session begins with are written before the disk stalls.
        Until(() => core.Streams.All(stream => stream.Feed.QueuedBytes == 0), "the first groups were not written");
        return core;
    }

    /// <summary>The disk stalls: the writing thread is held at a piece of work until <see cref="ReleaseWriter"/>.</summary>
    private void HoldWriter(MediaCore core)
    {
        Assert.True(core.Writer.Post(() =>
        {
            _writerHeld.Set();
            _writerReleased.Wait();
        }));
        Assert.True(_writerHeld.Wait(Soon), "the writing thread never got to the hold");
    }

    private void ReleaseWriter() => _writerReleased.Set();

    private static void Until(Func<bool> condition, string what) => Assert.True(SpinWait.SpinUntil(condition, Soon), what);

    private static StreamPipeline Stream(MediaCore core, StreamRole role, string camera = "gate") =>
        core.Streams.Single(stream => stream.CameraId == camera && stream.Role == role);

    [Fact]
    public async Task When_the_disk_stalls_main_drops_whole_groups_sub_is_recorded_whole_live_view_gets_every_frame_and_the_index_gets_the_drop()
    {
        MediaCore core = Started(Config(1, 8 * GroupBytes, WriteQueuePriority.ProtectLowQuality, Camera("gate")), NewIndex());
        StreamPipeline main = Stream(core, StreamRole.Main);
        StreamPipeline sub = Stream(core, StreamRole.Sub);
        HoldWriter(core);

        _cameras.Last("gate/main").Deliver(groups: 10);
        _cameras.Last("gate/sub").Deliver(groups: 2);

        // Main may hold six groups of the eight; the rest of its frames are dropped. Sub uses the quarter kept for it.
        Assert.Equal(8, main.Feed.FramesDropped);
        Assert.Equal(0, sub.Feed.FramesDropped);
        Assert.True(main.Feed.SlowDisk.Dropping);
        DateTimeOffset since = main.Feed.SlowDisk.DroppingSince!.Value;
        Assert.Equal(8 * GroupBytes, core.Budget.UsedBytes);
        Assert.Equal(1, core.WriteQueue().StreamsDropping);
        Assert.Equal(core.Budget.UsedBytes, core.WriteQueue().QueuedBytes);

        // Live view is not recording: every frame reached the GOP cache, the dropped ones too.
        Assert.Equal(4 + 20, main.FramesReceived);
        Assert.Equal(_cameras.Last("gate/main").Options.CameraId, main.CameraId);
        AccessUnit newest = main.Cache.Snapshot()[^1];
        Assert.Equal(since + TimeSpan.FromMilliseconds((3 * 80) + 40), newest.Time.ToUtc());

        // The disk catches up: every queued frame gives its bytes back, and the next group of main fits and ends the drop.
        ReleaseWriter();
        Until(() => core.Budget.UsedBytes == 0, "the queued frames did not give their bytes back");
        _cameras.Last("gate/main").Deliver(groups: 2);
        Assert.False(main.Feed.SlowDisk.Dropping);
        Assert.Equal(1, main.Feed.DropsReported);
        Assert.Equal(since + TimeSpan.FromMilliseconds(4 * 80), main.Feed.SlowDisk.LastDropEnded);

        Assert.True(await core.StopAsync().WaitAsync(Soon));
        await core.DisposeAsync();
        Assert.Equal(0, core.Budget.UsedBytes);
        Assert.Equal(0, core.Budget.DoubleReleases);

        // The drop reached the index through the recorder's reports, with its cause, and only main's.
        SegmentIndex reopened = NewIndex();
        DropRange drop = Assert.Single(reopened.Drops("gate", since.AddMinutes(-1), since.AddMinutes(1)));
        Assert.Equal((StreamRole.Main, DropCause.WriterBehind), (drop.Stream, drop.Cause));
        Assert.Equal((since, since + TimeSpan.FromMilliseconds(4 * 80)), (drop.Start, drop.End));
    }

    [Fact]
    public async Task Turning_off_the_recording_of_the_sub_stream_while_the_budget_is_short_gives_its_quarter_to_main()
    {
        MediaCore core = Started(Config(1, 8 * GroupBytes, WriteQueuePriority.ProtectLowQuality, Camera("gate")));
        StreamPipeline main = Stream(core, StreamRole.Main);
        HoldWriter(core);
        _cameras.Last("gate/main").Deliver(groups: 8);
        Assert.True(main.Feed.SlowDisk.Dropping);
        Assert.Equal(6 * GroupBytes, core.Budget.UsedBytes);

        // The apply waits for the held writer before it returns, but the budget follows it at the swap.
        Task<ApplyResult> applying = core.ApplyAsync(Config(2, 8 * GroupBytes, WriteQueuePriority.ProtectLowQuality, Camera("gate", subRecorded: false)));
        Until(() => core.Budget.Priority == WriteQueuePriority.Equal, "the priority did not follow the configuration");

        // With nothing to protect, main may use the whole budget.
        Assert.Equal(8 * GroupBytes, WriteQueueBudget.ShareFor(core.Budget.Snapshot(), StreamRole.Main));
        ReleaseWriter();
        Assert.Equal(1, (await applying.WaitAsync(Soon)).Adjusted);
        Until(() => core.Budget.UsedBytes == 0, "the queued frames did not give their bytes back");

        // Once the queues have drained, main resumes at a keyframe; on the next stall it fills all eight groups, not six.
        _cameras.Last("gate/main").Deliver(groups: 1);
        Assert.False(main.Feed.SlowDisk.Dropping);
        Assert.Equal(1, main.Feed.DropsReported);
        Until(() => core.Budget.UsedBytes == 0, "the queued frames did not give their bytes back");
        _writerHeld.Reset();
        _writerReleased.Reset();
        HoldWriter(core);
        _cameras.Last("gate/main").Deliver(groups: 9);
        Assert.Equal(8 * GroupBytes, core.Budget.Snapshot().MainBytes);
        ReleaseWriter();
        Until(() => core.Budget.UsedBytes == 0, "the queued frames did not give their bytes back");
        Assert.True(await core.StopAsync().WaitAsync(Soon));
        await core.DisposeAsync();
    }

    [Fact]
    public async Task A_stream_whose_recording_is_turned_off_during_a_drop_ends_the_drop_there()
    {
        MediaCore core = Started(Config(1, 8 * GroupBytes, WriteQueuePriority.ProtectLowQuality, Camera("gate")));
        StreamPipeline main = Stream(core, StreamRole.Main);
        HoldWriter(core);
        _cameras.Last("gate/main").Deliver(groups: 8);
        Assert.True(main.Feed.SlowDisk.Dropping);

        Task<ApplyResult> applying = core.ApplyAsync(Config(2, 8 * GroupBytes, WriteQueuePriority.ProtectLowQuality, Camera("gate", mainRecorded: false)));
        Until(() => !main.Feed.SlowDisk.Dropping, "the drop did not end when the recording did");
        Assert.Equal(1, main.Feed.DropsReported);

        // Live view goes on; the frames are not recorded and not dropped.
        long dropped = main.Feed.FramesDropped;
        _cameras.Last("gate/main").Deliver(groups: 3);
        Assert.Equal(dropped, main.Feed.FramesDropped);
        Assert.Equal(4 + 16 + 6, main.FramesReceived);

        ReleaseWriter();
        await applying.WaitAsync(Soon);
        Until(() => core.Budget.UsedBytes == 0, "the queued frames did not give their bytes back");
        Assert.True(await core.StopAsync().WaitAsync(Soon));
        await core.DisposeAsync();
    }

    [Fact]
    public async Task A_budget_made_smaller_while_the_queues_are_full_drops_until_they_drain_and_nothing_waits_for_it()
    {
        MediaCore core = Started(Config(1, 8 * GroupBytes, WriteQueuePriority.Equal, Camera("gate")));
        StreamPipeline main = Stream(core, StreamRole.Main);
        HoldWriter(core);
        _cameras.Last("gate/main").Deliver(groups: 6);
        Assert.Equal(0, main.Feed.FramesDropped);
        Assert.Equal(6 * GroupBytes, core.Budget.UsedBytes);

        // Made smaller with six groups queued: they stay queued and counted, and everything new is refused.
        Task<ApplyResult> applying = core.ApplyAsync(Config(2, 2 * GroupBytes, WriteQueuePriority.Equal, Camera("gate")));
        Until(() => core.Budget.TotalBytes == 2 * GroupBytes, "the budget did not follow the configuration");
        _cameras.Last("gate/main").Deliver(groups: 1);
        _cameras.Last("gate/sub").Deliver(groups: 1);
        Assert.Equal((2L, 2L), (main.Feed.FramesDropped, Stream(core, StreamRole.Sub).Feed.FramesDropped));
        Assert.Equal(6 * GroupBytes, core.Budget.UsedBytes);

        // The disk catches up: everything queued is written and given back, the apply returns, and frames fit again.
        ReleaseWriter();
        await applying.WaitAsync(Soon);
        Until(() => core.Budget.UsedBytes == 0, "the queued frames did not give their bytes back");
        _cameras.Last("gate/main").Deliver(groups: 2);
        Assert.Equal(2, main.Feed.FramesDropped);
        Assert.False(main.Feed.SlowDisk.Dropping);
        Assert.True(await core.StopAsync().WaitAsync(Soon));
        await core.DisposeAsync();
        Assert.Equal(0, core.Budget.DoubleReleases);
    }

    [Fact]
    public async Task What_the_budget_costs_is_on_the_cores_meter_by_camera_stream_and_cause()
    {
        MediaCore core = Started(Config(1, 8 * GroupBytes, WriteQueuePriority.ProtectLowQuality, Camera("gate"), Camera("yard")));
        var seen = new ConcurrentDictionary<string, double>(StringComparer.Ordinal);
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, listening) =>
        {
            if (instrument.Meter.Name == MediaCore.MeterName && ReferenceEquals(instrument.Meter.Scope, core) && instrument.Name.StartsWith("bullseye.write_queue.", StringComparison.Ordinal))
            {
                listening.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => seen[Key(instrument, tags)] = value);
        listener.SetMeasurementEventCallback<int>((instrument, value, tags, _) => seen[Key(instrument, tags)] = value);
        listener.Start();

        HoldWriter(core);
        _cameras.Last("gate/main").Deliver(groups: 10);
        listener.RecordObservableInstruments();

        Assert.Equal(8 * GroupBytes, seen["bullseye.write_queue.budget"]);
        Assert.Equal(6 * GroupBytes, seen["bullseye.write_queue.used stream=main"]);
        Assert.Equal(6 * GroupBytes, seen["bullseye.write_queue.queued camera=gate,stream=main"]);
        Assert.Equal(1, seen["bullseye.write_queue.dropping camera=gate,stream=main"]);
        Assert.Equal(0, seen["bullseye.write_queue.dropping camera=yard,stream=main"]);
        Assert.Equal(8, seen["bullseye.write_queue.frames_dropped camera=gate,stream=main,cause=disk_too_slow"]);
        Assert.Equal(0, seen["bullseye.write_queue.frames_dropped camera=gate,stream=main,cause=budget_too_small"]);
        Assert.Equal(1, seen["bullseye.write_queue.drops camera=gate,stream=main"]);
        Assert.Equal(0, seen["bullseye.write_queue.double_releases"]);

        // A restarted stream is another pipeline; what its predecessor dropped is still counted.
        ReleaseWriter();
        Until(() => core.Budget.UsedBytes == 0, "the queued frames did not give their bytes back");
        var moved = new CoreCamera("gate", null, null, [new CoreStream(StreamRole.Main, new Uri("rtsp://192.0.2.1/gate/other"), TimeSpan.FromSeconds(20), true), Camera("gate").Streams[1]], CoreConfiguration.DefaultRetention);
        Assert.Equal(1, (await core.ApplyAsync(Config(2, 8 * GroupBytes, WriteQueuePriority.ProtectLowQuality, moved, Camera("yard")))).Restarted);
        listener.RecordObservableInstruments();
        Assert.Equal(8, seen["bullseye.write_queue.frames_dropped camera=gate,stream=main,cause=disk_too_slow"]);
        Assert.Equal(1, seen["bullseye.write_queue.drops camera=gate,stream=main"]);
        Assert.DoesNotContain(seen.Keys, key => key.Contains("192.0.2.1", StringComparison.Ordinal));

        Assert.True(await core.StopAsync().WaitAsync(Soon));
        await core.DisposeAsync();

        static string Key(Instrument instrument, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            var parts = new List<string>();
            foreach (KeyValuePair<string, object?> tag in tags)
            {
                parts.Add($"{tag.Key}={tag.Value}");
            }

            return parts.Count == 0 ? instrument.Name : $"{instrument.Name} {string.Join(",", parts)}";
        }
    }
}

/// <summary>What a receive thread pays for a held disk and a held log: measured, so run by itself.</summary>
[Collection(MeasuredAlone.Name)]
public sealed class MediaCoreBudgetTimingTests : IDisposable
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);
    private static readonly long GroupBytes = TestStreams.Keyframe264().Length + TestStreams.Delta264().Length;

    private readonly RecordedLog _log = new();
    private readonly StandInCameras _cameras = new();
    private readonly ManualResetEventSlim _writerHeld = new();
    private readonly ManualResetEventSlim _writerReleased = new();

    public void Dispose()
    {
        _writerReleased.Set();
        _cameras.Dispose();
        _writerHeld.Dispose();
        _writerReleased.Dispose();
    }

    [Fact(Timeout = 120_000)]
    public async Task With_the_disk_and_the_log_both_held_no_frame_waits_on_a_receive_thread()
    {
        string[] ids = ["door", "gate", "shed", "yard"];
        CoreCamera[] cameras =
        [
            .. ids.Select(id => new CoreCamera(
                id,
                null,
                null,
                [
                    new CoreStream(StreamRole.Main, new Uri($"rtsp://192.0.2.1/{id}/main"), TimeSpan.FromSeconds(20), true),
                    new CoreStream(StreamRole.Sub, new Uri($"rtsp://192.0.2.1/{id}/sub"), TimeSpan.FromSeconds(20), true),
                ],
                CoreConfiguration.DefaultRetention)),
        ];

        // Every line about a slow disk holds whoever writes it for as long as the test lasts.
        using var loggers = new GatedLogFactory(_log, holdAt: "too slow");
        var core = new MediaCore(
            "volume",
            CoreConfiguration.Empty with { Version = 1, WriteQueueBudgetBytes = 40 * GroupBytes, Cameras = cameras },
            new SharedStore(),
            loggers,
            TimeProvider.System,
            static () => 0,
            new MediaCoreOptions { Sessions = _cameras.Sessions, ReceiverStopTimeout = TimeSpan.FromSeconds(2), WriterStopTimeout = TimeSpan.FromSeconds(2) });
        await using (core)
        {
            core.Start();
            Assert.True(SpinWait.SpinUntil(() => _cameras.Total >= 8, Soon));
            Assert.True(core.Writer.Post(() =>
            {
                _writerHeld.Set();
                _writerReleased.Wait();
            }));
            Assert.True(_writerHeld.Wait(Soon));

            // Bounded in groups: every stream delivers its share, one receive thread per stream, all at once.
            const int Groups = 3000;
            StandInSession[] sessions = [.. ids.SelectMany(id => new[] { _cameras.Last($"{id}/main"), _cameras.Last($"{id}/sub") })];
            long[][] took = [.. sessions.Select(_ => new long[Groups])];
            long highest = 0;
            using var go = new Barrier(sessions.Length);
            Thread[] threads =
            [
                .. sessions.Select((session, n) => new Thread(() =>
                {
                    go.SignalAndWait();
                    for (int i = 0; i < Groups; i++)
                    {
                        long before = Stopwatch.GetTimestamp();
                        session.Deliver(groups: 1);
                        took[n][i] = Stopwatch.GetTimestamp() - before;
                        if (i % 100 == 0)
                        {
                            long used = core.Budget.UsedBytes;
                            Interlocked.Exchange(ref highest, Math.Max(Interlocked.Read(ref highest), used));
                        }
                    }
                })
                { Priority = ThreadPriority.AboveNormal }),
            ];

            foreach (Thread thread in threads)
            {
                thread.Start();
            }

            await Task.Run(() =>
            {
                foreach (Thread thread in threads)
                {
                    thread.Join();
                }
            });

            // A log line was being written (and is held), and every stream went on delivering all the same.
            Assert.True(SpinWait.SpinUntil(() => loggers.Held.IsCompleted, Soon), "no slow-disk line was ever written");
            Assert.All(core.Streams, stream => Assert.Equal(4 + (2 * Groups), stream.FramesReceived));
            Assert.True(core.Streams.Sum(stream => stream.Feed.FramesDropped) > 0);
            Assert.True(highest <= core.Budget.TotalBytes, $"{highest} bytes queued against a budget of {core.Budget.TotalBytes}");

            // A delivery of a group is microseconds of work; one that waited for the disk or the log would take as long as the test.
            long[] all = [.. took.SelectMany(times => times)];
            Array.Sort(all);
            double Milliseconds(double share) => all[(int)(all.Length * share)] * 1000.0 / Stopwatch.Frequency;
            string measured = $"median {Milliseconds(0.5):F4} ms, p90 {Milliseconds(0.9):F4} ms, p99 {Milliseconds(0.99):F4} ms, max {all[^1] * 1000.0 / Stopwatch.Frequency:F4} ms over {all.Length} groups";
            Assert.True(Milliseconds(0.9) < 1, measured);

            _writerReleased.Set();
            loggers.LetGo();
            Assert.True(SpinWait.SpinUntil(() => core.Budget.UsedBytes == 0, Soon));
            Assert.True(await core.StopAsync().WaitAsync(Soon));
        }
    }
}
