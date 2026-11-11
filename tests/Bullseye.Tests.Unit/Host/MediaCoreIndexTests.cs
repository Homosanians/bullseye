using System.Diagnostics.Metrics;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Mp4;
using Bullseye.Media.Recording;
using Bullseye.Media.Retention;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Mp4;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// The media core with a segment index: what the recorders report reaches it, what is on disk is read into it
/// beside the recording, and the stop closes it in time. Stand-in cameras, no sockets; a group of pictures is a
/// keyframe and a delta frame, 80 ms long. The index is a real SQLite file in a temporary directory.
/// </summary>
public sealed class MediaCoreIndexTests : IDisposable
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Minutes = TimeSpan.FromMinutes(10);

    private readonly TempDirectory _directory = new();
    private readonly SharedStore _store = new();
    private readonly RecordedLog _log = new();
    private readonly StandInCameras _cameras = new();
    private readonly List<SegmentIndex> _indexes = [];

    public void Dispose()
    {
        _cameras.Dispose();
        foreach (SegmentIndex index in _indexes)
        {
            index.Dispose();
        }

        _directory.Dispose();
    }

    private string IndexPath => Path.Combine(_directory.Path, SegmentIndex.FileName);

    private SegmentIndex NewIndex(TimeProvider? time = null)
    {
        SegmentIndex index = SegmentIndex.OpenOrRebuild(IndexPath, _store, time ?? TimeProvider.System, out _, fill: false, verify: false);
        _indexes.Add(index);
        return index;
    }

    /// <summary>The index as the file holds it after the core closed it, without reading anything back from the files.</summary>
    private SegmentIndex Reopened() => NewIndex();

    private static CoreCamera Camera(string id, string path = "main") =>
        new(id, null, null, [new CoreStream(StreamRole.Main, new Uri($"rtsp://192.0.2.1/{id}/{path}"), TimeSpan.FromSeconds(20), Recorded: true)], CoreConfiguration.DefaultRetention);

    private static CoreConfiguration Config(long version, TimeSpan segmentLength, params CoreCamera[] cameras) =>
        CoreConfiguration.Empty with { Version = version, SegmentLength = segmentLength, Cameras = cameras };

    private MediaCore NewCore(SegmentIndex? index, TimeSpan segmentLength, CoreCamera[] cameras, TimeProvider? time = null, TimeSpan? budget = null, ILoggerFactory? loggers = null) => new(
        "volume",
        Config(1, segmentLength, cameras),
        _store,
        loggers ?? new RecordedLogFactory(_log),
        time ?? TimeProvider.System,
        static () => 0,
        new MediaCoreOptions
        {
            Sessions = _cameras.Sessions,
            Index = index,
            ReceiverStopTimeout = TimeSpan.FromSeconds(2),
            WriterStopTimeout = TimeSpan.FromSeconds(2),
            StopBudget = budget ?? TimeSpan.FromSeconds(8),
        });

    private MediaCore Started(MediaCore core)
    {
        core.Start();
        Until(() => _cameras.Total >= core.Streams.Count, "a session did not begin");
        return core;
    }

    private static void Until(Func<bool> condition, string what) => Assert.True(SpinWait.SpinUntil(condition, Soon), what);

    private static SegmentId[] Ids(SegmentIndex index) => [.. index.AllClosed().Select(segment => segment.Id)];

    /// <summary>The length of a stored segment as its own fragments say, in 90 kHz ticks.</summary>
    private static long LengthOf(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        FragmentScan scan = FragmentReader.Read(stream);
        return scan.Fragments.Sum(fragment => fragment.Duration) * MediaTime.ClockRate / scan.Timescales[1];
    }

    // ---- what the recorders report ----

    [Fact]
    public async Task Every_segment_the_recorders_close_is_a_row_with_its_true_length_size_and_keyframes_before_the_index_is_closed()
    {
        MediaCore core = Started(NewCore(NewIndex(), TimeSpan.FromSeconds(1), [Camera("gate"), Camera("yard")]));
        _cameras.Last("gate/main").Deliver(groups: 40);
        _cameras.Last("yard/main").Deliver(groups: 30);

        Assert.True(await core.StopAsync().WaitAsync(Soon));
        await core.DisposeAsync();

        // Read from the file the core closed, with nothing read back from the recordings: what is there was reported.
        SegmentIndex index = Reopened();
        StoredSegment[] stored = _store.Segments();
        Assert.True(stored.Length >= 5, $"{stored.Length} segments");
        Assert.Equal(stored.Select(segment => SegmentPath.For(segment.Id)).Order(), Ids(index).Select(SegmentPath.For).Order());
        foreach (StoredSegment segment in stored)
        {
            IndexedSegment row = index.Find(segment.Id)!;
            Assert.Equal((LengthOf(segment.Bytes), (long)segment.Bytes.Length, false), (row.DurationTicks, row.SizeBytes, row.Open));
            Assert.Equal(segment.Fragments, index.Keyframes(segment.Id)!.Count);
        }

        Assert.Equal(0, index.Totals().OpenBytes);
        Assert.DoesNotContain(_log.Lines, line => line.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task The_segment_being_written_is_listed_as_open_while_the_core_runs()
    {
        SegmentIndex index = NewIndex();
        await using MediaCore core = Started(NewCore(index, TimeSpan.FromSeconds(60), [Camera("gate")]));
        _cameras.Last("gate/main").Deliver(groups: 3);

        // Four whole groups are on disk; the fifth waits for the next keyframe.
        Until(() => index.Segments("gate", StreamRole.Main, StartUtc, StartUtc.AddDays(1)) is [{ Open: true, DurationTicks: 4 * 2 * F }], "the open segment was not listed with four groups");
        Assert.Same(index, core.Index);
        Assert.True(index.Totals().OpenBytes > 0);
    }

    [Fact]
    public void Events_for_an_index_that_fails_cost_a_warning_once_per_cause_and_never_throw()
    {
        SegmentIndex failing = NewIndex();
        SegmentEvents events = MediaCore.IndexEvents(failing, _log);
        var id = new SegmentId("gate", StreamRole.Main, StartUtc);
        failing.Dispose();

        events.Opened(id, 100);
        events.Grown(id, new SegmentGrowth(200, S, 100, 0, 0));
        events.Closed(id, true);
        events.Dropped(new DropRange("gate", StreamRole.Main, StartUtc, StartUtc.AddSeconds(1), DropCause.StorageFailure));
        events.Opened(id with { StartUtc = StartUtc.AddMinutes(1) }, 100);

        LoggedLine line = Assert.Single(_log.At(LogLevel.Warning));
        Assert.Equal(("gate", "main", "closed"), ((string)line.Properties["Camera"]!, (string)line.Properties["Stream"]!, (string)line.Properties["Cause"]!));
        Assert.IsType<ObjectDisposedException>(line.Error);
        Assert.Empty(_log.At(LogLevel.Error));
    }

    [Fact]
    public void Two_recorders_of_one_stream_reporting_into_each_other_never_touch_each_others_segment()
    {
        // A stream restarted in the middle of a segment: the old recorder's last reports come after the new one's first.
        SegmentIndex index = NewIndex();
        var feed = new IndexFeed(index, _log);
        SegmentEvents old = feed.NewSink().Events;
        SegmentEvents fresh = feed.NewSink().Events;
        var before = new SegmentId("gate", StreamRole.Main, StartUtc);
        var after = new SegmentId("gate", StreamRole.Main, StartUtc.AddSeconds(30));

        old.Opened(before, 100);
        old.Grown(before, new SegmentGrowth(1_000, 10 * S, 100, 0, 0));
        fresh.Opened(after, 100);
        fresh.Grown(after, new SegmentGrowth(500, S, 100, 0, 0));
        old.Grown(before, new SegmentGrowth(2_000, 20 * S, 1_000, 10 * S, 1));
        old.Closed(before, true);

        Assert.Equal(new IndexedSegment(before, 20 * S, 2_000, Open: false), index.Find(before));
        Assert.Equal(new IndexedSegment(after, S, 500, Open: true), index.Find(after));
        Assert.Equal(2, index.Keyframes(before)!.Count);
        Assert.DoesNotContain(_log.Lines, line => line.Level >= LogLevel.Warning);
    }

    [Fact]
    public void A_close_or_an_open_that_was_left_out_is_made_good_from_the_reports_that_follow()
    {
        SegmentIndex index = NewIndex();
        int reconciles = 0;
        var feed = new IndexFeed(index, _log, reconcile: () => Interlocked.Increment(ref reconciles));
        IndexSink sink = feed.NewSink();
        SegmentEvents events = sink.Events;
        var first = new SegmentId("gate", StreamRole.Main, StartUtc);
        var second = first with { StartUtc = StartUtc.AddSeconds(10) };
        var third = first with { StartUtc = StartUtc.AddSeconds(20) };
        var fourth = first with { StartUtc = StartUtc.AddSeconds(30) };

        // The close of the first was left out: the open of the second closes it, with its last growth.
        events.Opened(first, 100);
        events.Grown(first, new SegmentGrowth(900, 10 * S, 100, 0, 0));
        events.Opened(second, 100);
        Assert.Equal(new IndexedSegment(first, 10 * S, 900, Open: false), index.Find(first));

        // The close of the second and the open of the third were left out: growth of the third does both.
        events.Grown(second, new SegmentGrowth(800, 10 * S, 100, 0, 0));
        events.Grown(third, new SegmentGrowth(700, 9 * S, 100, 0, 3));
        Assert.Equal(new IndexedSegment(second, 10 * S, 800, Open: false), index.Find(second));
        Assert.Equal(new IndexedSegment(third, 9 * S, 700, Open: true), index.Find(third));

        // The recorder ended and its last close was left out too: finishing the sink closes the third.
        sink.Finish();
        Assert.Equal(new IndexedSegment(third, 9 * S, 700, Open: false), index.Find(third));

        // A segment opened and closed with every report of it left out but the close is in the files only: a reconcile is asked for.
        events.Closed(fourth, false);
        Assert.Null(index.Find(fourth));
        Assert.Equal(1, reconciles);

        // And the recorder's own flag asks for one too.
        sink.Attach(() => true);
        events.Dropped(new DropRange("gate", StreamRole.Main, StartUtc, StartUtc.AddSeconds(1), DropCause.WriterBehind));
        Assert.Equal(2, reconciles);
        Assert.Equal(3, _log.At(LogLevel.Warning).Count(line => line.Message.Contains("never got the close", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_reconcile_asked_for_because_reports_were_lost_adds_the_rows_the_files_have_and_drops_none()
    {
        var time = new ManualTimeProvider(StartUtc);
        SegmentIndex index = NewIndex();
        using var upkeep = new IndexUpkeep(index, _store, time, _log, meter: null);
        IndexSink sink = new IndexFeed(index, _log, reconcile: upkeep.AskForReconcile).NewSink();
        upkeep.Start();
        Until(() => Reconciles() == 1, "the first reconcile did not run");

        // A file the index never heard of, and a row whose file is not listed.
        var behind = new SegmentId("barn", StreamRole.Main, StartUtc.AddDays(-1));
        _store.Write(behind);
        var rowOnly = new SegmentId("barn", StreamRole.Sub, StartUtc.AddDays(-1));
        index.Opened(rowOnly, 100);
        index.Closed(rowOnly);

        // The recorder's flag is found set at its next report.
        sink.Attach(() => true);
        sink.Events.Dropped(new DropRange("gate", StreamRole.Main, StartUtc, StartUtc.AddSeconds(1), DropCause.WriterBehind));

        // Not back to back with the one that just ended: it waits out the spacing, and asking again meanwhile does not shorten it.
        Assert.Equal(IndexUpkeep.AskedSpacing, await time.NextDelayAsync());
        upkeep.AskForReconcile();
        Assert.Equal(1, Reconciles());
        time.Advance(IndexUpkeep.AskedSpacing);
        Until(() => Reconciles() == 2, "no reconcile was run for the lost reports");
        upkeep.AskForReconcile();
        Assert.Equal(IndexUpkeep.AskedSpacing, await time.NextDelayAsync());
        Assert.Equal(2, Reconciles());
        Assert.NotNull(index.Find(behind));
        Assert.NotNull(index.Find(rowOnly));
        Assert.True(index.IsComplete);
        Assert.True(await upkeep.StopAsync(Soon));
    }

    private int Reconciles() => _log.Lines.Count(line => line.Message.Contains("was reconciled with the files", StringComparison.Ordinal));

    // ---- what is on disk before the start ----

    [Fact]
    public async Task What_is_on_disk_before_the_start_is_read_into_the_index_beside_the_recording_which_does_not_wait_for_it()
    {
        var earlier = Enumerable.Range(0, 3).Select(i => new SegmentId("gate", StreamRole.Main, StartUtc.AddDays(-1).AddMinutes(i))).ToArray();
        foreach (SegmentId id in earlier)
        {
            _store.Write(id);
        }

        // The scan is held at the first file it reads.
        _store.HoldRead = id => id.StartUtc < StartUtc;
        SegmentIndex index = NewIndex();
        await using MediaCore core = Started(NewCore(index, TimeSpan.FromSeconds(1), [Camera("gate")]));
        await _store.Holding.Task.WaitAsync(Soon);

        // Meanwhile the camera is recorded and reported.
        _cameras.Last("gate/main").Deliver(groups: 20);
        Until(() => index.AllClosed().Any(segment => segment.Id.StartUtc >= StartUtc), "nothing was recorded while the scan was held");
        Assert.All(earlier, id => Assert.Null(index.Find(id)));
        Assert.False(index.IsComplete);

        _store.Release();
        Until(() => Reconciles() == 1, "the scan did not finish");
        Assert.All(earlier, id => Assert.False(index.Find(id)!.Open));
        Assert.True(index.IsComplete);
        Assert.Equal(3, (int)Assert.Single(_log.Lines, line => line.Message.Contains("was reconciled", StringComparison.Ordinal)).Properties["Added"]!);
    }

    [Fact]
    public async Task A_reconcile_whose_listing_failed_is_tried_again_after_a_wait_that_grows_and_drops_no_row()
    {
        var time = new ManualTimeProvider(StartUtc);
        _store.FailingListings = 2;
        var earlier = new SegmentId("gate", StreamRole.Main, StartUtc.AddDays(-1));
        _store.Write(earlier);
        SegmentIndex index = NewIndex();
        using var upkeep = new IndexUpkeep(index, _store, time, _log, meter: null);
        upkeep.Start();

        Assert.Equal(IndexUpkeep.FirstRetry, await time.NextDelayAsync());
        Assert.False(index.IsComplete);
        Assert.NotNull(index.Find(earlier)); // what the listing did give is kept
        time.Advance(IndexUpkeep.FirstRetry);
        Assert.Equal(IndexUpkeep.FirstRetry * 2, await time.NextDelayAsync());
        time.Advance(IndexUpkeep.FirstRetry * 2);
        Until(() => index.IsComplete, "the third reconcile did not complete");

        Assert.Equal(2, _log.At(LogLevel.Warning).Count(line => line.Message.Contains("could not be listed", StringComparison.Ordinal)));
        Assert.Equal(1, index.Totals().Segments);
        Assert.True(await upkeep.StopAsync(Soon));
    }

    [Fact]
    public async Task A_clean_reconcile_keeps_the_moment_its_listing_began_less_the_margin_and_a_missed_report_keeps_a_stop_from_moving_it()
    {
        var time = new ManualTimeProvider(StartUtc);
        _store.Write(new SegmentId("gate", StreamRole.Main, StartUtc.AddDays(-1)));
        SegmentIndex index = NewIndex();
        using var upkeep = new IndexUpkeep(index, _store, time, _log, meter: null);
        upkeep.Start();

        Until(() => upkeep.WholeAtStop, "the reconcile kept no moment");
        Assert.True(index.IsComplete);
        Assert.Equal(StartUtc - IndexUpkeep.WholeMargin, index.WholeBefore);

        upkeep.Doubt();
        Assert.False(upkeep.WholeAtStop);
        Assert.True(await upkeep.StopAsync(Soon));
    }

    [Fact]
    public async Task The_moment_an_earlier_run_kept_is_vouched_for_once_the_check_passes_without_waiting_for_the_look_over_the_volume()
    {
        var time = new ManualTimeProvider(StartUtc);
        string recordings = Path.Combine(_directory.Path, "recordings");
        using var recoveryBegan = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var files = new FileSegmentStore(recordings)
        {
            RecoveryBegins = () =>
            {
                recoveryBegan.Set();
                release.Wait(Soon);
            },
        };
        using (SegmentIndex before = SegmentIndex.OpenOrRebuild(IndexPath, files, time, out _, fill: false, verify: false))
        {
            before.MarkWholeBefore(StartUtc.AddMinutes(-5));
        }

        SegmentIndex index = SegmentIndex.OpenOrRebuild(IndexPath, files, time, out _, fill: false, verify: false);
        _indexes.Add(index);
        using var upkeep = new IndexUpkeep(index, files, time, _log, meter: null);
        upkeep.Start();
        try
        {
            Assert.True(recoveryBegan.Wait(Soon), "the look over the volume never began");
            Assert.Equal(StartUtc.AddMinutes(-5), index.WholeBefore);
            Assert.False(index.IsComplete);
        }
        finally
        {
            release.Set();
        }

        Assert.True(await upkeep.StopAsync(Soon));
    }

    [Fact]
    public async Task A_report_lost_while_the_scan_runs_keeps_the_reconcile_from_keeping_a_moment()
    {
        var time = new ManualTimeProvider(StartUtc);
        _store.Write(new SegmentId("gate", StreamRole.Main, StartUtc.AddDays(-1)));
        _store.HoldRead = id => id.StartUtc < StartUtc;
        SegmentIndex index = NewIndex();
        using var upkeep = new IndexUpkeep(index, _store, time, _log, meter: null);
        upkeep.Start();
        await _store.Holding.Task.WaitAsync(Soon);

        // A recorder's reports were lost meanwhile: its segment may be one the listing had already passed.
        upkeep.AskForReconcile();
        _store.Release();

        // The reconcile it asked for waits its spacing.
        Assert.Equal(IndexUpkeep.AskedSpacing, await time.NextDelayAsync());
        Assert.True(index.IsComplete);
        Assert.Null(index.WholeBefore);
        Assert.False(upkeep.WholeAtStop);
        Assert.True(await upkeep.StopAsync(Soon));
    }

    [Fact]
    public async Task A_report_the_index_refused_keeps_the_stop_from_moving_the_moment()
    {
        var time = new ManualTimeProvider(StartUtc);
        SegmentIndex index = NewIndex(time);
        MediaCore core = Started(NewCore(index, TimeSpan.FromSeconds(60), [], time));
        Until(() => index.WholeBefore is not null, "the start-up reconcile kept no moment");
        DateTimeOffset kept = index.WholeBefore!.Value;

        core.Feed!.Fault("gate", StreamRole.Main, new IOException("Injected: the index refused a report."));
        time.Advance(TimeSpan.FromHours(1));
        Assert.True(await core.StopAsync());
        await core.DisposeAsync();

        using SegmentIndex next = SegmentIndex.OpenOrRebuild(IndexPath, _store, time, out _, fill: false, verify: true);
        Assert.Equal(kept, next.WholeBefore);
    }

    [Fact]
    public async Task A_partial_file_the_look_over_the_volume_could_not_handle_keeps_both_moments_from_being_kept()
    {
        // A partial file with footage whose final name is taken is left and reported: a later start may name it, older than any moment.
        var time = new ManualTimeProvider(StartUtc);
        string recordings = Path.Combine(_directory.Path, "recordings");
        string final = Path.Combine(recordings, SegmentPath.For(new SegmentId("gate", StreamRole.Main, StartUtc.AddDays(-1))));
        Directory.CreateDirectory(Path.GetDirectoryName(final)!);
        File.WriteAllBytes(final, Mp4Builder.Segment((0, 25)));
        File.WriteAllBytes(final + FileSegmentStore.PartialSuffix, Mp4Builder.Segment((0, 25)));
        var files = new FileSegmentStore(recordings);
        SegmentIndex index = SegmentIndex.OpenOrRebuild(IndexPath, files, time, out _, fill: false, verify: false);
        _indexes.Add(index);
        using var upkeep = new IndexUpkeep(index, files, time, _log, meter: null);
        upkeep.Start();

        Until(() => index.IsComplete, "the reconcile did not complete");
        Assert.True(await upkeep.StopAsync(Soon));

        Assert.True(File.Exists(final + FileSegmentStore.PartialSuffix));
        Assert.Null(index.WholeBefore);
        Assert.False(upkeep.WholeAtStop);
    }

    [Fact]
    public async Task A_reconcile_whose_listing_failed_keeps_no_moment()
    {
        var time = new ManualTimeProvider(StartUtc);
        _store.FailingListings = 1;
        SegmentIndex index = NewIndex();
        using var upkeep = new IndexUpkeep(index, _store, time, _log, meter: null);
        upkeep.Start();

        Assert.Equal(IndexUpkeep.FirstRetry, await time.NextDelayAsync());
        Assert.Null(index.WholeBefore);
        Assert.False(upkeep.WholeAtStop);
        Assert.True(await upkeep.StopAsync(Soon));
    }

    [Fact]
    public async Task A_clean_stop_after_a_whole_run_keeps_its_own_moment_for_the_next_start()
    {
        var time = new ManualTimeProvider(StartUtc);
        SegmentIndex index = NewIndex(time);
        MediaCore core = Started(NewCore(index, TimeSpan.FromSeconds(60), [], time));
        Until(() => index.WholeBefore is not null, "the start-up reconcile kept no moment");

        time.Advance(TimeSpan.FromHours(1));
        Assert.True(await core.StopAsync());
        await core.DisposeAsync();

        using SegmentIndex next = SegmentIndex.OpenOrRebuild(IndexPath, _store, time, out _, fill: false, verify: true);
        Assert.Equal(StartUtc + TimeSpan.FromHours(1) - IndexUpkeep.WholeMargin, next.WholeBefore);
    }

    [Fact]
    public async Task A_scan_held_at_a_read_when_the_core_stops_reads_nothing_more_once_the_stop_has_returned()
    {
        for (int i = 0; i < 3; i++)
        {
            _store.Write(new SegmentId("gate", StreamRole.Main, StartUtc.AddDays(-1).AddMinutes(i)));
        }

        _store.HoldRead = id => id.StartUtc < StartUtc && Interlocked.Exchange(ref _held, 1) == 0;
        var time = new ManualTimeProvider(StartUtc);
        MediaCore core = Started(NewCore(NewIndex(), TimeSpan.FromSeconds(60), [Camera("gate")], time));
        await _store.Holding.Task.WaitAsync(Soon);

        Task<bool> stopping = core.StopAsync();
        for (int step = 0; step < 100 && !stopping.IsCompleted; step++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.WhenAny(stopping, Task.Delay(50));
        }

        Assert.True(await stopping.WaitAsync(Soon));
        int reads = _store.Reads;
        _store.Release();

        // The scan was told to stop: let go, it ends at its next file instead of reading the two left. (A scan that was
        // not told goes on at once; this wait can only let such a core pass on a machine too slow to read two files in it.)
        await Task.Delay(500);
        Assert.Equal(reads, _store.Reads);
        await core.DisposeAsync();
    }

    private int _held;

    [Fact]
    public async Task An_apply_that_removes_a_camera_returns_only_once_its_recorder_s_last_reports_have_reached_the_index()
    {
        // The leaving recorder's close waits about a second for a database another program holds, and is counted as a
        // fault only then: so the fault is counted when the apply returns only if the apply waited for the delivery.
        SegmentIndex index = NewIndex();
        MediaCore core = Started(NewCore(index, TimeSpan.FromSeconds(60), [Camera("gate"), Camera("yard")]));
        using var listener = new FaultListener(core);
        Until(() => Reconciles() == 1, "the start-up reconcile did not run");
        _cameras.Last("yard/main").Deliver(groups: 3);
        Until(() => index.Segments("yard", StreamRole.Main, StartUtc, StartUtc.AddDays(1)).Count == 1, "yard was not reported");

        using var foreign = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = IndexPath, Pooling = false }.ToString());
        foreign.Open();
        using (SqliteCommand begin = foreign.CreateCommand())
        {
            begin.CommandText = "BEGIN IMMEDIATE;";
            begin.ExecuteNonQuery();
        }

        await core.ApplyAsync(Config(2, TimeSpan.FromSeconds(60), Camera("gate"))).WaitAsync(Soon);

        Assert.True(listener.Busy >= 1, "the apply returned before the leaving recorder's close reached the index");
        using (SqliteCommand rollback = foreign.CreateCommand())
        {
            rollback.CommandText = "ROLLBACK;";
            rollback.ExecuteNonQuery();
        }

        Assert.True(await core.StopAsync().WaitAsync(Soon));
        await core.DisposeAsync();
    }

    // ---- cameras that come and go ----

    [Fact]
    public async Task A_camera_removed_while_running_has_its_segment_closed_in_the_index_and_its_rows_kept_and_one_added_again_records_anew()
    {
        SegmentIndex index = NewIndex();
        MediaCore core = Started(NewCore(index, TimeSpan.FromSeconds(60), [Camera("gate"), Camera("yard")]));
        _cameras.Last("yard/main").Deliver(groups: 3);
        Until(() => index.Segments("yard", StreamRole.Main, StartUtc, StartUtc.AddDays(1)).Count == 1, "yard was not reported");

        await core.ApplyAsync(Config(2, TimeSpan.FromSeconds(60), Camera("gate")));

        // When the apply returns, the index already knows the segment closed, with everything that was written.
        IndexedSegment yard = Assert.Single(index.Segments("yard", StreamRole.Main, StartUtc, StartUtc.AddDays(1)));
        StoredSegment file = _store.Segments().Single(segment => segment.Id.CameraId == "yard");
        Assert.Equal((false, (long)file.Bytes.Length, LengthOf(file.Bytes)), (yard.Open, yard.SizeBytes, yard.DurationTicks));

        // Added again: a new session, a new segment, and the old row stays.
        await core.ApplyAsync(Config(3, TimeSpan.FromSeconds(60), Camera("gate"), Camera("yard")));
        Until(() => _cameras.Began("yard/main") == 2, "yard was not connected to again");
        _cameras.Last("yard/main").Deliver(groups: 1);
        Until(() => index.Segments("yard", StreamRole.Main, StartUtc, StartUtc.AddDays(1)).Count == 2, "the camera added again was not reported");

        Assert.True(await core.StopAsync().WaitAsync(Soon));
        await core.DisposeAsync();
        SegmentIndex closed = Reopened();
        Assert.Equal(2, closed.Segments("yard", StreamRole.Main, StartUtc, StartUtc.AddDays(1)).Count);
        Assert.DoesNotContain(_log.Lines, line => line.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task A_stream_restarted_in_the_middle_of_a_segment_leaves_two_segments_each_with_its_own_recorder_s_figures()
    {
        SegmentIndex index = NewIndex();
        MediaCore core = Started(NewCore(index, TimeSpan.FromSeconds(60), [Camera("gate")]));
        _cameras.Last("gate/main").Deliver(groups: 5);

        await core.ApplyAsync(Config(2, TimeSpan.FromSeconds(60), Camera("gate", path: "other")));
        Until(() => _cameras.Began("gate/main") == 2, "the stream was not connected to again");
        _cameras.Last("gate/main").Deliver(groups: 2);

        Assert.True(await core.StopAsync().WaitAsync(Soon));
        await core.DisposeAsync();
        SegmentIndex closed = Reopened();
        StoredSegment[] files = _store.Segments();
        Assert.Equal(2, files.Length);
        foreach (StoredSegment file in files)
        {
            IndexedSegment row = closed.Find(file.Id)!;
            Assert.Equal(((long)file.Bytes.Length, LengthOf(file.Bytes)), (row.SizeBytes, row.DurationTicks));
            Assert.Equal(file.Fragments, closed.Keyframes(file.Id)!.Count);
        }
    }

    // ---- the stop, and an index that fails ----

    [Fact]
    public async Task A_report_stuck_in_the_index_cannot_hold_the_stop_past_its_budget_and_the_stop_stays_clean()
    {
        // The index is closed under the core; the first report that fails is held at its log line, so its recorder's
        // delivery never ends. The clock is the test's: the budget runs out when the test says so.
        var time = new ManualTimeProvider(StartUtc);
        using var loggers = new GatedLogFactory(_log, holdAt: "could not take a report");
        SegmentIndex index = NewIndex();
        MediaCore core = Started(NewCore(index, TimeSpan.FromSeconds(1), [Camera("gate")], time, budget: TimeSpan.FromSeconds(8), loggers: loggers));
        index.Dispose();
        _cameras.Last("gate/main").Deliver(groups: 15);
        await loggers.Held.WaitAsync(Soon);

        Task<bool> stopping = core.StopAsync();
        for (int step = 0; step < 100 && !stopping.IsCompleted; step++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.WhenAny(stopping, Task.Delay(50));
        }

        Assert.True(stopping.IsCompleted, "the stop was held past its budget");
        Assert.True(await stopping);
        LoggedLine left = Assert.Single(_log.At(LogLevel.Warning), line => line.Message.Contains("had not taken", StringComparison.Ordinal));
        Assert.Equal(1, (int)left.Properties["Recorders"]!);
        Assert.InRange((double)left.Properties["Seconds"]!, 0, 8);
        loggers.LetGo();
        await core.DisposeAsync();
    }

    [Fact]
    public async Task A_database_another_program_holds_costs_one_warning_and_no_footage_and_the_rows_are_written_once_it_is_let_go()
    {
        SegmentIndex index = NewIndex();
        MediaCore core = Started(NewCore(index, TimeSpan.FromSeconds(1), [Camera("gate")]));
        using var listener = new FaultListener(core);
        Until(() => Reconciles() == 1, "the start-up reconcile did not run");

        using (var foreign = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = IndexPath, Pooling = false }.ToString()))
        {
            foreign.Open();
            using (SqliteCommand begin = foreign.CreateCommand())
            {
                begin.CommandText = "BEGIN IMMEDIATE;";
                begin.ExecuteNonQuery();
            }

            // Three segments close while the database is held: none can be written, and the recording goes on.
            _cameras.Last("gate/main").Deliver(groups: 45);
            Until(() => core.Streams[0].Recorder.Counters.SegmentsCompleted >= 3, "the recording did not go on");
            Until(() => index.PendingWrites >= 3, "the closed segments were not kept waiting");
            Until(() => listener.Busy >= 3, "the failures were not counted");
            LoggedLine warning = Assert.Single(_log.At(LogLevel.Warning));
            Assert.Equal("busy", warning.Properties["Cause"]);
        }

        // Let go: the stop writes what waited, and every segment has its row with its keyframes.
        Assert.True(await core.StopAsync().WaitAsync(Soon));
        await core.DisposeAsync();
        SegmentIndex closed = Reopened();
        StoredSegment[] files = _store.Segments();
        Assert.Equal(files.Length, closed.AllClosed().Count);
        Assert.All(files, file => Assert.Equal(file.Fragments, closed.Keyframes(file.Id)!.Count));
        Assert.Equal(files.Sum(file => file.Fragments), core.Streams[0].Recorder.Counters.FragmentsWritten);
    }

    [Fact]
    public async Task A_database_still_held_when_the_core_stops_does_not_hold_the_stop_and_the_next_start_reads_back_what_could_not_be_written()
    {
        var time = new ManualTimeProvider(StartUtc);
        SegmentIndex index = NewIndex();
        MediaCore core = Started(NewCore(index, TimeSpan.FromSeconds(1), [Camera("gate")], time, budget: TimeSpan.FromSeconds(8)));
        Until(() => Reconciles() == 1, "the start-up reconcile did not run");

        using var foreign = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = IndexPath, Pooling = false }.ToString());
        foreign.Open();
        using (SqliteCommand begin = foreign.CreateCommand())
        {
            begin.CommandText = "BEGIN IMMEDIATE;";
            begin.ExecuteNonQuery();
        }

        _cameras.Last("gate/main").Deliver(groups: 30);
        Until(() => index.PendingWrites >= 2, "the closed segments were not kept waiting");

        // The stop, with the database held all through it, on a clock the test steps a second at a time.
        Task<bool> stopping = core.StopAsync();
        for (int step = 0; step < 100 && !stopping.IsCompleted; step++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.WhenAny(stopping, Task.Delay(50));
        }

        Assert.True(stopping.IsCompleted, "the stop was held past its budget");
        Assert.True(await stopping);
        await core.DisposeAsync();

        // Let go: the next start's reconcile gives every file its row; nothing that was written is lost.
        using (SqliteCommand rollback = foreign.CreateCommand())
        {
            rollback.CommandText = "ROLLBACK;";
            rollback.ExecuteNonQuery();
        }

        foreign.Close();

        // The stop may have stopped waiting for the close (this clock runs faster than the database's busy wait); it closes on its own.
        Until(() => !File.Exists(IndexPath + ".lock"), "the index never closed");
        SegmentIndex next = Reopened();
        next.AddMissing(_store);
        Assert.Equal(_store.Segments().Select(file => SegmentPath.For(file.Id)).Order(), Ids(next).Select(SegmentPath.For).Order());
    }

    [Theory]
    [InlineData(5, "busy")]
    [InlineData(6, "busy")]
    [InlineData(13, "full")]
    [InlineData(11, "corrupt")]
    [InlineData(26, "corrupt")]
    [InlineData(10, "io")]
    [InlineData(8, "refused")]
    [InlineData(1, "sqlite")]
    [InlineData(5 | (1 << 8), "busy")] // an extended code of busy
    public void A_database_failure_is_told_by_a_cause_from_a_fixed_list(int code, string cause) =>
        Assert.Equal(cause, IndexFeed.CauseOf(new SqliteException("made up", code)));

    [Fact]
    public void A_cause_of_failure_is_logged_again_an_hour_later_and_not_before()
    {
        var time = new ManualTimeProvider(StartUtc);
        var feed = new IndexFeed(NewIndex(), _log, time: time);

        feed.Fault("gate", StreamRole.Main, new SqliteException("made up", 5));
        time.Advance(IndexFeed.LogEvery - TimeSpan.FromSeconds(1));
        feed.Fault("gate", StreamRole.Main, new SqliteException("made up", 5));
        Assert.Single(_log.At(LogLevel.Warning));

        time.Advance(TimeSpan.FromSeconds(1));
        feed.Fault("yard", StreamRole.Sub, new SqliteException("made up", 5));
        Assert.Equal(2, _log.At(LogLevel.Warning).Count);
    }

    [Fact]
    public async Task Whether_the_index_accounts_for_everything_on_disk_is_measured_and_turns_true_once_the_reconcile_is_done()
    {
        var store = _store;
        store.Write(new SegmentId("gate", StreamRole.Main, StartUtc.AddDays(-1)));
        store.HoldRead = id => id.StartUtc < StartUtc;
        SegmentIndex index = NewIndex();
        await using MediaCore core = Started(NewCore(index, TimeSpan.FromSeconds(60), [Camera("gate")]));
        await store.Holding.Task.WaitAsync(Soon);
        using var gauge = new GaugeReader(core, "bullseye.index.complete");

        Assert.Equal(0, gauge.Read());
        store.Release();
        Until(() => gauge.Read() == 1, "the gauge never said the index is complete");
        Assert.Equal("1", gauge.Unit);
    }

    /// <summary>Reads an observable gauge of one core's meter when asked.</summary>
    private sealed class GaugeReader : IDisposable
    {
        private readonly MeterListener _listener = new();
        private long _value = -1;

        public GaugeReader(MediaCore core, string name)
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Name == name && ReferenceEquals(instrument.Meter.Scope, core))
                {
                    Unit = instrument.Unit;
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<int>((_, value, _, _) => Interlocked.Exchange(ref _value, value));
            _listener.Start();
        }

        public string? Unit { get; private set; }

        public long Read()
        {
            _listener.RecordObservableInstruments();
            return Interlocked.Read(ref _value);
        }

        public void Dispose() => _listener.Dispose();
    }

    [Fact]
    public void A_damaged_index_asks_for_a_check_and_a_full_disk_does_not()
    {
        int checks = 0;
        var feed = new IndexFeed(NewIndex(), _log, verify: () => Interlocked.Increment(ref checks));

        feed.Fault("gate", StreamRole.Main, new SqliteException("made up", 13));
        feed.Fault("gate", StreamRole.Main, new SqliteException("made up", 11));
        feed.Fault("gate", StreamRole.Sub, new SqliteException("made up", 11));

        Assert.Equal(2, checks);
        Assert.Equal(["full", "corrupt"], _log.At(LogLevel.Warning).Select(line => (string)line.Properties["Cause"]!));
    }

    /// <summary>Counts the index's report failures of cause "busy" on one core's meter, and on no other test's.</summary>
    private sealed class FaultListener : IDisposable
    {
        private readonly MeterListener _listener = new();
        private long _busy;

        public FaultListener(MediaCore core)
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Name == "bullseye.index.report_faults" && ReferenceEquals(instrument.Meter.Scope, core))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
            {
                foreach (KeyValuePair<string, object?> tag in tags)
                {
                    if (tag is { Key: "cause", Value: "busy" })
                    {
                        Interlocked.Add(ref _busy, value);
                    }
                }
            });
            _listener.Start();
        }

        public long Busy => Interlocked.Read(ref _busy);

        public void Dispose() => _listener.Dispose();
    }
}

/// <summary>An in-memory store that may be used from many threads at once, as the files are, with a hold on reads for a test.</summary>
internal sealed class SharedStore : ISegmentStore
{
    private readonly Lock _gate = new();
    private readonly InMemorySegmentStore _inner = new();

    /// <summary>Asked before a read; a read it says to hold waits until <see cref="Release"/>.</summary>
    public Func<SegmentId, bool> HoldRead { get; set; } = static _ => false;

    /// <summary>How many of the next listings fail at their end, as a store fails for a part it cannot read.</summary>
    public int FailingListings { get; set; }

    public ManualResetEventSlim Released { get; } = new();

    public TaskCompletionSource Holding { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Release() => Released.Set();

    public StoredSegment[] Segments()
    {
        lock (_gate)
        {
            return [.. _inner.Segments];
        }
    }

    /// <summary>Writes a whole segment of two groups of pictures, as a recorder before this start would have.</summary>
    public void Write(SegmentId id)
    {
        lock (_gate)
        {
            using ISegmentWriter writer = _inner.Begin(id, new byte[] { 0, 0, 0, 8, (byte)'f', (byte)'t', (byte)'y', (byte)'p' });
            writer.Complete();
        }
    }

    public ISegmentWriter Begin(SegmentId id, ReadOnlyMemory<byte> header)
    {
        lock (_gate)
        {
            return new Writer(this, _inner.Begin(id, header));
        }
    }

    public IEnumerable<SegmentEntry> List()
    {
        SegmentEntry[] entries;
        bool fail;
        lock (_gate)
        {
            entries = [.. _inner.List()];
            fail = FailingListings > 0;
            if (fail)
            {
                FailingListings--;
            }
        }

        foreach (SegmentEntry entry in entries)
        {
            yield return entry;
        }

        if (fail)
        {
            throw new SegmentStoreException(SegmentStoreFailure.Io, "Injected: a part of the store could not be listed.");
        }
    }

    /// <summary>How many reads were asked for.</summary>
    public int Reads => Volatile.Read(ref _reads);

    private int _reads;

    public Stream? OpenRead(SegmentId id)
    {
        Interlocked.Increment(ref _reads);
        if (HoldRead(id))
        {
            Holding.TrySetResult();
            Released.Wait(TimeSpan.FromSeconds(30));
        }

        lock (_gate)
        {
            return _inner.OpenRead(id);
        }
    }

    public bool IsWriting(SegmentId id)
    {
        lock (_gate)
        {
            return _inner.IsWriting(id);
        }
    }

    public void Delete(SegmentId id)
    {
        lock (_gate)
        {
            _inner.Delete(id);
        }
    }

    private sealed class Writer(SharedStore owner, ISegmentWriter inner) : ISegmentWriter
    {
        public void Append(ReadOnlyMemory<byte> fragment)
        {
            lock (owner._gate)
            {
                inner.Append(fragment);
            }
        }

        public void Complete()
        {
            lock (owner._gate)
            {
                inner.Complete();
            }
        }

        public void Dispose()
        {
            lock (owner._gate)
            {
                inner.Dispose();
            }
        }
    }
}
