using System.Diagnostics.Metrics;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Retention;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// Deleting a deleted camera's footage (the Storage per camera row's "Delete footage"): the exact set it works on, what it
/// never touches, and how it behaves when the store or the index fails halfway. A real index, a store in memory.
/// </summary>
public sealed class CameraFootageDeletionTests : IDisposable
{
    private const long U = 1_000;
    private const string Deleted = "nvt-3";
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();
    private readonly FaultInjectingSegmentStore _store = new();
    private readonly ManualTimeProvider _time = new(Now);
    private readonly RecordedLog _log = new();
    private readonly Meter _meter = new("Bullseye.Media");
    private SegmentIndex _index;
    private CoreConfiguration _configuration = CoreConfiguration.Empty with { Version = 1, Cameras = [Camera("nvt-30"), Camera("nvt")] };

    public CameraFootageDeletionTests()
    {
        _index = SegmentIndex.OpenOrRebuild(IndexPath, _store.Inner, _time, out _);
    }

    private string IndexPath => Path.Combine(_directory.Path, SegmentIndex.FileName);

    private HashSet<SegmentId> OnDisk => [.. _store.Inner.Segments.Select(segment => segment.Id)];

    private HashSet<SegmentId> Rows => [.. _index.AllClosed().Select(segment => segment.Id)];

    public void Dispose()
    {
        _meter.Dispose();
        _index.Dispose();
        _directory.Dispose();
    }

    private static CoreCamera Camera(string id) =>
        new(id, null, null, [new CoreStream(StreamRole.Main, new Uri("rtsp://192.0.2.10/main"), TimeSpan.FromSeconds(20), Recorded: true)], CoreConfiguration.DefaultRetention);

    private RetentionExecutor Executor(SegmentIndex? index = null) => new(
        index ?? _index,
        _store,
        work =>
        {
            work();
            return true;
        },
        () => _configuration,
        () => new VolumeFigures(100_000 * U, 50_000 * U),
        _time,
        _log,
        new RetentionExecutorOptions { MinReserveBytes = 0, ReserveShare = 0, DeleteBatch = 2 },
        meter: _meter);

    private static SegmentId Id(double hoursAgo, string camera = Deleted, StreamRole stream = StreamRole.Sub) =>
        new(camera, stream, DateTimeOffset.FromUnixTimeMilliseconds(Now.AddHours(-hoursAgo).ToUnixTimeMilliseconds()));

    /// <summary>A closed one-minute segment of <paramref name="units"/> thousand bytes, on disk and in the index.</summary>
    private SegmentId Recorded(double hoursAgo, string camera = Deleted, StreamRole stream = StreamRole.Sub, long units = 10)
    {
        SegmentId id = Id(hoursAgo, camera, stream);
        using (ISegmentWriter writer = _store.Inner.Begin(id, new byte[units * U]))
        {
            writer.Complete();
        }

        _index.Opened(id, units * U);
        _index.Grown(id, units * U, (long)(60 * MediaTime.ClockRate), new KeyframeEntry(0, 1));
        _index.Closed(id);
        return id;
    }

    private static LockedRange Keep(double fromHoursAgo, double toHoursAgo, string camera = Deleted) =>
        new(camera, Now.AddHours(-fromHoursAgo), Now.AddHours(-toHoursAgo));

    [Fact]
    public void The_plan_is_the_exact_set_of_the_camera_s_segments_split_into_those_that_go_and_those_a_case_keeps()
    {
        SegmentId goes1 = Recorded(10);
        SegmentId goes2 = Recorded(9, stream: StreamRole.Main);
        SegmentId kept = Recorded(5);
        Recorded(10, camera: "nvt-30");
        Recorded(10, camera: "nvt");
        Recorded(10, camera: "nvt-3x");

        CameraFootagePlan plan = RetentionExecutor.PlanCameraFootage(Deleted, _index.AllClosed(), [Keep(5.01, 4.99)]);

        Assert.Equal(new HashSet<SegmentId> { goes1, goes2 }, [.. plan.Delete.Select(segment => segment.Id)]);
        Assert.Equal([kept], plan.Kept.Select(segment => segment.Id));
        Assert.Equal((20 * U, 10 * U), (plan.DeleteBytes, plan.KeptBytes));
    }

    [Fact]
    public void A_kept_range_of_another_camera_keeps_nothing_of_this_one()
    {
        SegmentId segment = Recorded(5);

        CameraFootagePlan plan = RetentionExecutor.PlanCameraFootage(Deleted, _index.AllClosed(), [Keep(5.01, 4.99, camera: "nvt-30")]);

        Assert.Equal([segment], plan.Delete.Select(row => row.Id));
        Assert.Empty(plan.Kept);
    }

    [Fact]
    public async Task Only_the_deleted_camera_s_footage_goes_and_a_live_camera_with_a_resembling_id_and_another_deleted_camera_keep_theirs()
    {
        SegmentId[] target = [Recorded(10), Recorded(9, stream: StreamRole.Main), Recorded(8)];
        SegmentId[] others =
        [
            Recorded(10, camera: "nvt-30"),
            Recorded(10, camera: "nvt"),
            Recorded(10, camera: "nvt-3-old"),
            Recorded(10, camera: "old-cam"),
        ];

        CameraFootageDeletion done = await Executor().DeleteCameraFootageAsync(Deleted, [], dryRun: false, CancellationToken.None);

        Assert.Equal(new CameraFootageDeletion(3, 30 * U, 0, 0, 0, 0, 0), done);
        Assert.Equal(new HashSet<SegmentId>(others), OnDisk);
        Assert.Equal(new HashSet<SegmentId>(others), Rows);
        Assert.All(target, id => Assert.Null(_store.Inner.Read(id)));
    }

    [Fact]
    public async Task Footage_a_case_holds_stays_on_the_disk_and_in_the_index()
    {
        Recorded(10);
        SegmentId kept = Recorded(5);
        SegmentId keptMain = Recorded(5, stream: StreamRole.Main);

        CameraFootageDeletion done = await Executor().DeleteCameraFootageAsync(Deleted, [Keep(5.01, 4.99)], dryRun: false, CancellationToken.None);

        Assert.Equal(new CameraFootageDeletion(1, 10 * U, 2, 20 * U, 0, 2, 20 * U), done);
        Assert.Equal(new HashSet<SegmentId> { kept, keptMain }, OnDisk);
        Assert.Equal(new HashSet<SegmentId> { kept, keptMain }, Rows);
    }

    [Fact]
    public async Task A_lock_in_the_configuration_that_runs_keeps_its_footage_too()
    {
        Recorded(10);
        SegmentId locked = Recorded(5);
        _configuration = _configuration with { Locked = [Keep(5.01, 4.99)] };

        await Executor().DeleteCameraFootageAsync(Deleted, [], dryRun: false, CancellationToken.None);

        Assert.Equal(new HashSet<SegmentId> { locked }, OnDisk);
    }

    [Fact]
    public async Task A_dry_run_names_the_set_and_deletes_nothing()
    {
        SegmentId[] all = [Recorded(10), Recorded(9), Recorded(5)];

        CameraFootageDeletion would = await Executor().DeleteCameraFootageAsync(Deleted, [Keep(5.01, 4.99)], dryRun: true, CancellationToken.None);

        Assert.Equal(new CameraFootageDeletion(2, 20 * U, 1, 10 * U, 0, 3, 30 * U), would);
        Assert.Equal(new HashSet<SegmentId>(all), OnDisk);
        Assert.Equal(new HashSet<SegmentId>(all), Rows);
    }

    [Fact]
    public async Task A_second_call_deletes_nothing_more_and_does_not_fail()
    {
        Recorded(10);
        SegmentId kept = Recorded(5);
        SegmentId other = Recorded(10, camera: "nvt-30");
        RetentionExecutor executor = Executor();
        await executor.DeleteCameraFootageAsync(Deleted, [Keep(5.01, 4.99)], dryRun: false, CancellationToken.None);

        CameraFootageDeletion again = await executor.DeleteCameraFootageAsync(Deleted, [Keep(5.01, 4.99)], dryRun: false, CancellationToken.None);

        Assert.Equal(new CameraFootageDeletion(0, 0, 1, 10 * U, 0, 1, 10 * U), again);
        Assert.Equal(new HashSet<SegmentId> { kept, other }, OnDisk);
    }

    [Theory]
    [InlineData("")]
    [InlineData("../nvt-30")]
    [InlineData("nvt-3/../nvt-30")]
    [InlineData("..")]
    [InlineData("NVT-3")]
    [InlineData("nvt-3 ")]
    [InlineData("nvt-*")]
    [InlineData("nvt%")]
    public async Task An_id_that_is_not_a_camera_id_is_refused_and_nothing_is_deleted(string id)
    {
        Recorded(10);
        Recorded(10, camera: "nvt-30");
        HashSet<SegmentId> before = OnDisk;

        await Assert.ThrowsAsync<ArgumentException>(() => Executor().DeleteCameraFootageAsync(id, [], dryRun: false, CancellationToken.None));

        Assert.Equal(before, OnDisk);
        Assert.Equal(before, Rows);
        Assert.DoesNotContain("delete", _store.Operations);
    }

    [Fact]
    public async Task An_id_no_footage_is_kept_under_deletes_nothing()
    {
        Recorded(10);
        Recorded(10, camera: "nvt-30");
        HashSet<SegmentId> before = OnDisk;

        CameraFootageDeletion done = await Executor().DeleteCameraFootageAsync("unknown", [], dryRun: false, CancellationToken.None);

        Assert.Equal(new CameraFootageDeletion(0, 0, 0, 0, 0, 0, 0), done);
        Assert.Equal(before, OnDisk);
        Assert.DoesNotContain("delete", _store.Operations);
    }

    [Fact]
    public async Task A_camera_the_configuration_that_runs_has_is_refused_and_nothing_is_deleted()
    {
        Recorded(10, camera: "nvt-30");
        HashSet<SegmentId> before = OnDisk;

        await Assert.ThrowsAsync<ArgumentException>(() => Executor().DeleteCameraFootageAsync("nvt-30", [], dryRun: false, CancellationToken.None));

        Assert.Equal(before, OnDisk);
        Assert.Equal(before, Rows);
    }

    [Fact]
    public async Task A_kept_range_of_another_camera_is_refused()
    {
        Recorded(10);
        HashSet<SegmentId> before = OnDisk;

        await Assert.ThrowsAsync<ArgumentException>(() => Executor().DeleteCameraFootageAsync(Deleted, [Keep(11, 9, camera: "nvt-30")], dryRun: false, CancellationToken.None));

        Assert.Equal(before, OnDisk);
    }

    [Fact]
    public async Task A_segment_still_being_written_is_left_alone()
    {
        SegmentId closed = Recorded(10);
        SegmentId open = Id(1);
        using ISegmentWriter writer = _store.Inner.Begin(open, new byte[10 * U]);
        _index.Opened(open, 10 * U);

        CameraFootageDeletion done = await Executor().DeleteCameraFootageAsync(Deleted, [], dryRun: false, CancellationToken.None);

        Assert.Equal(1, done.Segments);
        Assert.Null(_store.Inner.Read(closed));
        Assert.NotNull(_store.Inner.Read(open));
        Assert.NotNull(_index.Find(open));
    }

    [Fact]
    public async Task A_store_that_refuses_halfway_leaves_each_file_with_its_row_and_a_retry_finishes()
    {
        SegmentId[] target = [Recorded(10), Recorded(9), Recorded(8), Recorded(7)];
        SegmentId other = Recorded(10, camera: "nvt-30");
        int deletes = 0;
        _store.FailWhen = operation => operation == "delete" && ++deletes == 2;
        RetentionExecutor executor = Executor();

        CameraFootageDeletion first = await executor.DeleteCameraFootageAsync(Deleted, [], dryRun: false, CancellationToken.None);

        Assert.Equal((3, 1, 1), (first.Segments, first.Failures, first.LeftSegments));
        Assert.Equal(OnDisk, Rows);

        _store.FailWhen = static _ => false;
        CameraFootageDeletion retry = await executor.DeleteCameraFootageAsync(Deleted, [], dryRun: false, CancellationToken.None);

        Assert.Equal(new CameraFootageDeletion(1, 10 * U, 0, 0, 0, 0, 0), retry);
        Assert.Equal(new HashSet<SegmentId> { other }, OnDisk);
        Assert.Equal(new HashSet<SegmentId> { other }, Rows);
        Assert.All(target, id => Assert.Null(_index.Find(id)));
    }

    [Fact]
    public async Task An_index_that_fails_halfway_keeps_the_rows_of_the_files_it_holds_and_a_retry_removes_the_rest()
    {
        SegmentId[] target = [Recorded(10), Recorded(9), Recorded(8), Recorded(7)];
        SegmentId other = Recorded(10, camera: "nvt-30");
        int deletes = 0;

        // The index goes away while the third file is deleted: the second batch's rows cannot be removed.
        _store.FailWhen = operation =>
        {
            if (operation == "delete" && ++deletes == 3)
            {
                _index.Dispose();
            }

            return false;
        };

        CameraFootageDeletion first = await Executor().DeleteCameraFootageAsync(Deleted, [], dryRun: false, CancellationToken.None);

        Assert.True(first.Failures > 0);
        _store.FailWhen = static _ => false;
        _index = SegmentIndex.OpenOrRebuild(IndexPath, _store.Inner, _time, out _);

        // Every file still on the disk has its row: nothing the volume holds was forgotten.
        Assert.Subset(Rows, OnDisk);

        CameraFootageDeletion retry = await Executor().DeleteCameraFootageAsync(Deleted, [], dryRun: false, CancellationToken.None);

        Assert.Equal(0, retry.Failures);
        Assert.Equal(new HashSet<SegmentId> { other }, OnDisk);
        Assert.Equal(new HashSet<SegmentId> { other }, Rows);
        Assert.All(target, id => Assert.Null(_index.Find(id)));
    }

    [Fact]
    public async Task A_deletion_stopped_midway_says_what_it_deleted_so_far_and_leaves_each_file_with_its_row()
    {
        SegmentId[] target = [Recorded(10), Recorded(9), Recorded(8), Recorded(7), Recorded(6), Recorded(5)];
        using var stop = new CancellationTokenSource();
        int deletes = 0;

        // Stopped (the caller went away, or its deadline passed) while the second batch of two is on the writing thread.
        _store.FailWhen = operation =>
        {
            if (operation == "delete" && ++deletes == 3)
            {
                stop.Cancel();
            }

            return false;
        };

        CameraFootageDeletion done = await Executor().DeleteCameraFootageAsync(Deleted, [], dryRun: false, stop.Token);

        Assert.True(done.Stopped);
        Assert.Equal((4, 40 * U, 2, 20 * U), (done.Segments, done.DeletedBytes, done.LeftSegments, done.LeftBytes));
        Assert.Equal(OnDisk, Rows);
        Assert.Equal(2, OnDisk.Count);
        LoggedLine line = Assert.Single(_log.Lines);
        Assert.Contains("stopped", line.Message, StringComparison.Ordinal);
        Assert.Contains("4 segment(s)", line.Message, StringComparison.Ordinal);
        Assert.Contains((40 * U).ToString(System.Globalization.CultureInfo.InvariantCulture), line.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Deleted, line.Message, StringComparison.Ordinal);
        Assert.All(target.Take(4), id => Assert.Null(_index.Find(id)));
    }

    [Fact]
    public void A_case_clip_that_crosses_a_segment_boundary_keeps_both_segments_and_one_that_ends_before_a_segment_keeps_none_of_it()
    {
        SegmentId first = Recorded(5);
        SegmentId second = Id(5 - (1.0 / 60));
        using (ISegmentWriter writer = _store.Inner.Begin(second, new byte[10 * U]))
        {
            writer.Complete();
        }

        _index.Opened(second, 10 * U);
        _index.Grown(second, 10 * U, (long)(60 * MediaTime.ClockRate), new KeyframeEntry(0, 1));
        _index.Closed(second);
        SegmentId later = Recorded(4);

        // From 10 s before the first segment ends to 10 s after the second begins; and one whose last kept millisecond
        // is the one before the later segment starts (the wire's exclusive end, as MediaControl maps it).
        var crossing = new LockedRange(Deleted, second.StartUtc.AddSeconds(-10), second.StartUtc.AddSeconds(10));
        var endsBefore = new LockedRange(Deleted, later.StartUtc.AddMinutes(-5), later.StartUtc.AddMilliseconds(-1));

        CameraFootagePlan plan = RetentionExecutor.PlanCameraFootage(Deleted, _index.AllClosed(), [crossing, endsBefore]);

        Assert.Equal(new HashSet<SegmentId> { first, second }, [.. plan.Kept.Select(row => row.Id)]);
        Assert.Equal([later], plan.Delete.Select(row => row.Id));
    }

    [Fact]
    public async Task One_line_says_the_count_and_the_size_and_no_path_and_no_camera()
    {
        Recorded(10);
        Recorded(9);

        await Executor().DeleteCameraFootageAsync(Deleted, [], dryRun: false, CancellationToken.None);

        LoggedLine line = Assert.Single(_log.Lines);
        Assert.Contains("2", line.Message, StringComparison.Ordinal);
        Assert.Contains((20 * U).ToString(System.Globalization.CultureInfo.InvariantCulture), line.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Deleted, line.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("/", line.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(".mp4", line.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_dry_run_says_nothing_in_the_log()
    {
        Recorded(10);

        await Executor().DeleteCameraFootageAsync(Deleted, [], dryRun: true, CancellationToken.None);

        Assert.Empty(_log.Lines);
    }

    [Fact]
    public async Task Once_nothing_is_left_the_last_report_no_longer_names_the_camera()
    {
        Recorded(10);
        Recorded(10, camera: "nvt-30");
        RetentionExecutor executor = Executor();
        await executor.RunOnceAsync(CancellationToken.None);
        Assert.Contains(Deleted, executor.LastReport!.CamerasWithFootage!);

        await executor.DeleteCameraFootageAsync(Deleted, [], dryRun: false, CancellationToken.None);

        Assert.Equal(["nvt-30"], executor.LastReport!.CamerasWithFootage!);
        Assert.DoesNotContain(executor.LastReport.Streams, stream => stream.CameraId == Deleted);
    }
}
