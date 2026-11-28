using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Retention;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Mp4;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using RecordedSegment = Bullseye.Media.Retention.RecordedSegment;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// The retention executor against a real index and a store in memory. Every row's size is its file's size, so a row
/// and its file agree unless a test makes them disagree. Sizes are in units of a thousand bytes.
/// </summary>
public sealed partial class RetentionExecutorTests : IDisposable
{
    private const long U = 1_000;
    private static readonly DateTimeOffset Now = new(2026, 10, 13, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    private readonly TempDirectory _directory = new();
    private readonly FaultInjectingSegmentStore _store = new();
    private readonly ManualTimeProvider _time = new(Now);
    private readonly RecordedLog _log = new();
    private readonly Meter _meter = new("Bullseye.Media");
    private SegmentIndex _index;
    private CoreConfiguration _configuration = CoreConfiguration.Empty with { Version = 1, SpaceLimitBytes = 1_000 * U };

    /// <summary>Event footage kept in both streams for the total days: what every camera did before the event mode.</summary>
    private static readonly CameraRetention KeepingEvents = CoreConfiguration.DefaultRetention with { EventMode = EventFootageMode.Days, EventHighQualityDays = 30, EventLowQualityDays = 30 };
    private VolumeFigures? _volume = new VolumeFigures(100_000 * U, 50_000 * U);
    private double _bitsPerSecond;
    private RetentionMarks _marks = RetentionMarks.None;
    private Func<Action, bool>? _post;
    private int _posts;

    public RetentionExecutorTests()
    {
        _index = SegmentIndex.OpenOrRebuild(IndexPath, _store.Inner, _time, out _);
    }

    private string IndexPath => Path.Combine(_directory.Path, SegmentIndex.FileName);

    private IEnumerable<SegmentId> OnDisk => _store.Inner.Segments.Select(segment => segment.Id);

    private IEnumerable<SegmentId> Rows => _index.AllClosed().Select(segment => segment.Id);

    public void Dispose()
    {
        _meter.Dispose();
        _index.Dispose();
        _directory.Dispose();
    }

    private static RetentionExecutorOptions NoReserve => new() { MinReserveBytes = 0, ReserveShare = 0 };

    private RetentionExecutor Executor(RetentionExecutorOptions? options = null) => new(
        _index,
        _store,
        work =>
        {
            Interlocked.Increment(ref _posts);
            if (_post is { } post)
            {
                return post(work);
            }

            work();
            return true;
        },
        () => _configuration,
        () => _volume,
        _time,
        _log,
        options ?? NoReserve,
        () => _bitsPerSecond,
        () => _marks,
        _meter);

    private static SegmentId Id(double daysAgo, string camera = "gate", StreamRole stream = StreamRole.Sub) =>
        new(camera, stream, DateTimeOffset.FromUnixTimeMilliseconds(Now.AddDays(-daysAgo).ToUnixTimeMilliseconds()));

    /// <summary>A closed segment of <paramref name="units"/> thousand bytes that began <paramref name="daysAgo"/> days ago, on disk and in the index.</summary>
    private SegmentId Recorded(double daysAgo, long units = 10, string camera = "gate", StreamRole stream = StreamRole.Sub, TimeSpan? length = null)
    {
        SegmentId id = Id(daysAgo, camera, stream);
        long bytes = units * U;
        using (ISegmentWriter writer = _store.Inner.Begin(id, new byte[bytes]))
        {
            writer.Complete();
        }

        Row(id, bytes, length ?? TimeSpan.FromMinutes(1));
        return id;
    }

    private void Row(SegmentId id, long bytes, TimeSpan length)
    {
        _index.Opened(id, bytes);
        _index.Grown(id, bytes, (long)(length.TotalSeconds * MediaTime.ClockRate), new KeyframeEntry(0, 1));
        _index.Closed(id);
    }

    [Fact]
    public async Task Footage_past_its_days_is_deleted_from_the_disk_and_the_index_and_the_rest_stays()
    {
        SegmentId old = Recorded(daysAgo: 31);
        SegmentId young = Recorded(daysAgo: 29);

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal((1, 10 * U, 0), (report.Deleted, report.DeletedBytes, report.DeleteFailures));
        Assert.Equal([young], OnDisk);
        Assert.Equal([young], Rows);
        Assert.DoesNotContain(old, OnDisk);
        Assert.Empty(report.Alerts);
    }

    [Fact]
    public async Task A_segment_is_said_to_be_removing_from_before_its_file_is_deleted_until_its_row_has_gone()
    {
        // A clip that finds the file missing between the delete and the removal of the row is told retention removed it.
        SegmentId old = Recorded(daysAgo: 31);
        Recorded(daysAgo: 29);
        bool removingWhileDeleting = false;
        _store.FailWhen = operation =>
        {
            if (operation == "delete")
            {
                removingWhileDeleting = _index.IsRemoving(old);
            }

            return false;
        };

        await Executor().RunOnceAsync(CancellationToken.None);

        Assert.True(removingWhileDeleting);
        Assert.Null(_index.Find(old));
        Assert.False(_index.IsRemoving(old));
    }

    [Fact]
    public async Task A_segment_whose_delete_failed_is_not_said_to_be_removing()
    {
        SegmentId old = Recorded(daysAgo: 31);
        _store.FailWhen = operation => operation == "delete";

        await Executor().RunOnceAsync(CancellationToken.None);

        Assert.False(_index.IsRemoving(old));
        Assert.Single(_index.Segments(old.CameraId, old.Stream, old.StartUtc, old.StartUtc.AddMilliseconds(1)));
    }

    [Fact]
    public async Task A_row_whose_removal_failed_after_its_file_went_stays_in_the_shared_list_and_the_next_pass_removes_it()
    {
        // The release of an id and retention's own plan read the shared list: the row is in it as long as it stays.
        SegmentId old = Recorded(daysAgo: 31);
        Microsoft.Data.Sqlite.SqliteConnection? holder = null;
        _store.FailWhen = operation =>
        {
            if (operation == "delete" && holder is null)
            {
                // Another program takes the write lock as the file goes: the removal of the row is refused.
                holder = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = IndexPath, Pooling = false }.ToString());
                holder.Open();
                using Microsoft.Data.Sqlite.SqliteCommand begin = holder.CreateCommand();
                begin.CommandText = "BEGIN IMMEDIATE;";
                begin.ExecuteNonQuery();
            }

            return false;
        };

        await Executor().RunOnceAsync(CancellationToken.None);

        Assert.DoesNotContain(old, OnDisk);
        Assert.NotNull(_index.Find(old));
        Assert.Single(_index.Segments(old.CameraId, old.Stream, old.StartUtc, old.StartUtc.AddMilliseconds(1)));
        Assert.True(_index.IsRemoving(old));

        holder!.Dispose();
        await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Null(_index.Find(old));
        Assert.False(_index.IsRemoving(old));
    }

    [Fact]
    public async Task Under_space_pressure_the_oldest_goes_first_until_what_is_kept_fits_the_limit()
    {
        _configuration = _configuration with { SpaceLimitBytes = 25 * U };
        SegmentId[] ids = [Recorded(4), Recorded(3), Recorded(2), Recorded(1)];

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal([ids[2], ids[3]], OnDisk);
        Assert.True(_index.Totals().ClosedBytes <= 25 * U);
        Assert.Equal(2, report.Deleted);
        Assert.Equal(25 * U, report.LimitBytes);
    }

    [Fact]
    public async Task The_limit_handed_to_the_planner_leaves_room_for_twice_what_the_recorded_streams_write_in_an_interval()
    {
        _configuration = _configuration with { SpaceLimitBytes = 100 * U };
        SegmentId[] ids = [.. Enumerable.Range(0, 8).Select(i => Recorded(8 - i))];

        // 80 fit under 100. But the streams write 15 a minute, and the next pass is a minute away: twice that is kept free.
        _bitsPerSecond = 15 * U * 8 / 60.0;
        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(70 * U, report.LimitBytes);
        Assert.Equal(1, report.Deleted);
        Assert.Equal(ids[1..], OnDisk);
        Assert.False(report.MarginCapped);
    }

    [Fact]
    public async Task The_segments_being_written_count_against_the_limit_too()
    {
        _configuration = _configuration with { SpaceLimitBytes = 100 * U };
        SegmentId[] ids = [.. Enumerable.Range(0, 8).Select(i => Recorded(8 - i))];
        _index.Opened(Id(0, camera: "yard"), 30 * U);

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(70 * U, report.LimitBytes);
        Assert.Equal(ids[1..], OnDisk);
        Assert.Equal(100 * U, report.UsedBytes);
    }

    [Fact]
    public async Task A_margin_that_would_take_more_than_half_of_the_limit_is_held_at_half_and_the_report_says_so()
    {
        _configuration = _configuration with { SpaceLimitBytes = 100 * U };
        SegmentId[] ids = [.. Enumerable.Range(0, 8).Select(i => Recorded(8 - i))];
        _bitsPerSecond = 1_000 * U * 8 / 60.0;

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.True(report.MarginCapped);
        Assert.Equal(50 * U, report.LimitBytes);
        Assert.Equal(ids[3..], OnDisk);
        Assert.Contains(_log.At(LogLevel.Warning), line => line.Message.Contains("margin", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_percent_is_taken_of_the_volume_and_the_filesystem_figure_caps_it()
    {
        _configuration = _configuration with { SpaceLimitBytes = null, SpaceLimitPercent = 90 };
        _volume = new VolumeFigures(TotalBytes: 100 * U, FreeBytes: 5 * U);
        Recorded(3);
        Recorded(2);
        Recorded(1);

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        // 90 % of the volume is 90, but the filesystem can hold only what is recorded plus what is free: 35.
        Assert.Equal(35 * U, report.FilesystemBytes);
        Assert.Equal(35 * U, report.LimitBytes);
        Assert.False(report.FilesystemUnreadable);
        Assert.Equal(3, OnDisk.Count());

        // There is less space than the share asks for: the user is told, as for a size set (owner ruling, Task 46).
        Assert.True(report.LimitCapped);
        Assert.Contains(report.Alerts, alert => alert.Kind == RetentionAlertKind.LimitUnreachable);
        Assert.Equal(90 * U, report.ConfiguredLimitBytes);
        Assert.Equal(90.0, report.ConfiguredLimitPercent);
    }

    [Fact]
    public async Task A_limit_set_as_bytes_over_what_the_volume_holds_is_capped_the_same_and_raises_the_alert()
    {
        _configuration = _configuration with { SpaceLimitBytes = 90 * U };
        _volume = new VolumeFigures(TotalBytes: 100 * U, FreeBytes: 5 * U);
        Recorded(3);
        Recorded(2);
        Recorded(1);

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(35 * U, report.FilesystemBytes);
        Assert.Equal(35 * U, report.LimitBytes);
        Assert.Equal(3, OnDisk.Count());
        Assert.True(report.LimitCapped);
        Assert.Contains(report.Alerts, alert => alert.Kind == RetentionAlertKind.LimitUnreachable);
        Assert.Equal(90 * U, report.ConfiguredLimitBytes);
        Assert.Null(report.ConfiguredLimitPercent);
    }

    [Fact]
    public async Task All_the_space_a_share_of_one_hundred_percent_is_what_the_volume_holds_and_is_never_said_to_be_capped()
    {
        // "Use all the space" is the share at 100 % of what recordings may use: what is recorded, plus what is
        // free, less the reserve. 100 % of the whole volume could never be reached beside the reserve and the other data.
        _configuration = _configuration with { SpaceLimitBytes = null, SpaceLimitPercent = 100 };
        _volume = new VolumeFigures(TotalBytes: 100 * U, FreeBytes: 5 * U);
        SegmentId[] ids = [Recorded(4), Recorded(3), Recorded(2), Recorded(1)];

        RetentionReport report = await Executor(new RetentionExecutorOptions { MinReserveBytes = 15 * U, ReserveShare = 0 }).RunOnceAsync(CancellationToken.None);

        // 40 recorded and 5 free, less 15 kept free: 30.
        Assert.Equal((30 * U, 30 * U, 30 * U), (report.FilesystemBytes, report.LimitBytes, report.ConfiguredLimitBytes));
        Assert.Equal(100.0, report.ConfiguredLimitPercent);
        Assert.Equal(ids[1..], OnDisk);
        Assert.False(report.LimitCapped);
        Assert.DoesNotContain(report.Alerts, alert => alert.Kind == RetentionAlertKind.LimitUnreachable);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_capped_limit_deletes_the_same_footage_and_raises_the_alert_whether_set_as_bytes_or_as_the_share(bool explicitLimit)
    {
        // 90 % of 100 is 90; the volume holds what is recorded (40) and what is free (5), less the reserve (15): 30.
        _configuration = explicitLimit ? _configuration with { SpaceLimitBytes = 90 * U } : _configuration with { SpaceLimitBytes = null, SpaceLimitPercent = 90 };
        _volume = new VolumeFigures(TotalBytes: 100 * U, FreeBytes: 5 * U);
        SegmentId[] ids = [Recorded(4), Recorded(3), Recorded(2), Recorded(1)];

        RetentionReport report = await Executor(new RetentionExecutorOptions { MinReserveBytes = 15 * U, ReserveShare = 0 }).RunOnceAsync(CancellationToken.None);

        Assert.True(report.LimitCapped);
        Assert.Equal((1, 10 * U, 30 * U), (report.Deleted, report.DeletedBytes, report.LimitBytes));
        Assert.Contains(report.Alerts, alert => alert.Kind == RetentionAlertKind.LimitUnreachable);
        Assert.Equal(ids[1..], OnDisk);
    }

    [Fact]
    public async Task The_cap_is_logged_once_when_it_starts_once_for_another_configured_limit_and_once_when_it_ends_not_at_every_pass()
    {
        _configuration = _configuration with { SpaceLimitBytes = null, SpaceLimitPercent = 90 };
        _volume = new VolumeFigures(TotalBytes: 100 * U, FreeBytes: 5 * U);
        Recorded(2);
        Recorded(1);
        RetentionExecutor executor = Executor();
        int Capped() => _log.At(LogLevel.Information).Count(line => line.Message.Contains("more than the recordings location can hold", StringComparison.Ordinal));
        int Fits() => _log.At(LogLevel.Information).Count(line => line.Message.Contains("fits the recordings location again", StringComparison.Ordinal));

        await executor.RunOnceAsync(CancellationToken.None);
        _volume = new VolumeFigures(TotalBytes: 100 * U, FreeBytes: 6 * U);
        await executor.RunOnceAsync(CancellationToken.None);
        Assert.Equal((1, 0), (Capped(), Fits()));

        // A pass that cannot read the volume says nothing of the cap: it neither ends nor starts again.
        _volume = null;
        await executor.RunOnceAsync(CancellationToken.None);
        _volume = new VolumeFigures(TotalBytes: 100 * U, FreeBytes: 5 * U);
        await executor.RunOnceAsync(CancellationToken.None);
        Assert.Equal((1, 0), (Capped(), Fits()));

        // Another configured limit, still more than the location holds, is said once more.
        _configuration = _configuration with { SpaceLimitPercent = 80 };
        await executor.RunOnceAsync(CancellationToken.None);
        await executor.RunOnceAsync(CancellationToken.None);
        Assert.Equal((2, 0), (Capped(), Fits()));

        _volume = new VolumeFigures(TotalBytes: 100 * U, FreeBytes: 95 * U);
        RetentionReport freed = await executor.RunOnceAsync(CancellationToken.None);
        await executor.RunOnceAsync(CancellationToken.None);

        Assert.False(freed.LimitCapped);
        Assert.Equal((2, 1), (Capped(), Fits()));
    }

    [Fact]
    public async Task The_reserve_is_kept_free_on_the_volume_beside_the_footage()
    {
        _volume = new VolumeFigures(TotalBytes: 1_000 * U, FreeBytes: 5 * U);
        SegmentId[] ids = [Recorded(3), Recorded(2), Recorded(1)];

        RetentionReport report = await Executor(new RetentionExecutorOptions { MinReserveBytes = 15 * U, ReserveShare = 0.01 }).RunOnceAsync(CancellationToken.None);

        // A reserve of the larger of 15 and 1 % of 1,000: recorded 30 plus free 5 less 15 is 20.
        Assert.Equal(20 * U, report.FilesystemBytes);
        Assert.Equal(ids[1..], OnDisk);
    }

    [Fact]
    public async Task When_the_filesystem_cannot_be_asked_the_byte_limit_is_used_alone_and_the_report_says_so()
    {
        _volume = null;
        _configuration = _configuration with { SpaceLimitBytes = 15 * U };
        Recorded(2);
        SegmentId newest = Recorded(1);

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.True(report.FilesystemUnreadable);
        Assert.Null(report.FilesystemBytes);
        Assert.Equal([newest], OnDisk);
        Assert.Contains(_log.At(LogLevel.Warning), line => line.Message.Contains("cannot be read", StringComparison.Ordinal));
    }

    [Fact]
    public async Task With_only_a_percent_and_no_filesystem_figure_ever_footage_still_expires_by_age_and_nothing_else_is_deleted()
    {
        _volume = null;
        _configuration = _configuration with { SpaceLimitBytes = null };
        Recorded(31);
        SegmentId kept = Recorded(1, units: 900_000);

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal([kept], OnDisk);
        Assert.True(report.FilesystemUnreadable);
        Assert.Null(report.LimitBytes);
    }

    [Fact]
    public async Task With_only_a_percent_the_size_the_volume_last_had_is_used_while_it_cannot_be_asked()
    {
        _configuration = _configuration with { SpaceLimitBytes = null, SpaceLimitPercent = 50 };
        _volume = new VolumeFigures(TotalBytes: 40 * U, FreeBytes: 30 * U);
        RetentionExecutor executor = Executor();
        Recorded(3);
        await executor.RunOnceAsync(CancellationToken.None);
        SegmentId[] kept = [Recorded(2), Recorded(1)];

        _volume = null;
        RetentionReport report = await executor.RunOnceAsync(CancellationToken.None);

        Assert.True(report.FilesystemUnreadable);
        Assert.Equal(20 * U, report.LimitBytes);
        Assert.Equal(kept, OnDisk);
    }

    [Fact]
    public async Task A_file_that_cannot_be_deleted_stays_in_the_index_and_is_retried_after_a_while()
    {
        SegmentId stuck = Recorded(40);
        SegmentId gone = Recorded(35);
        _store.FailWhen = operation => operation == "delete" && _store.Operations.Count(name => name == "delete") == 1;
        RetentionExecutor executor = Executor();

        RetentionReport first = await executor.RunOnceAsync(CancellationToken.None);

        Assert.Equal((1, 1), (first.Deleted, first.DeleteFailures));
        Assert.Equal([stuck], Rows);
        Assert.Equal([stuck], OnDisk);
        Assert.Contains(_log.At(LogLevel.Error), line => line.Message.Contains("could not be deleted", StringComparison.Ordinal));
        Assert.DoesNotContain(gone, OnDisk);

        // It is not asked about again at once, so a file that is always refused does not cost every pass a try and a line.
        _store.FailWhen = static _ => false;
        _time.Advance(TimeSpan.FromMinutes(1));
        RetentionReport second = await executor.RunOnceAsync(CancellationToken.None);
        Assert.Equal((0, 0), (second.Deleted, second.DeleteFailures));

        _time.Advance(new RetentionExecutorOptions().RetryFailedAfter);
        RetentionReport third = await executor.RunOnceAsync(CancellationToken.None);
        Assert.Equal((1, 0), (third.Deleted, third.DeleteFailures));
        Assert.Empty(Rows);
        Assert.Empty(OnDisk);
    }

    [Fact]
    public async Task A_segment_that_failed_and_whose_row_went_some_other_way_is_forgotten_once_its_wait_is_over()
    {
        SegmentId stuck = Recorded(40);
        _store.FailWhen = operation => operation == "delete";
        RetentionExecutor executor = Executor();
        await executor.RunOnceAsync(CancellationToken.None);
        Assert.Equal(1, executor.FailedWaiting);

        // The row goes without retention: nothing will ask about the id again.
        _index.Removed([stuck]);
        _store.FailWhen = static _ => false;
        _time.Advance(new RetentionExecutorOptions().RetryFailedAfter);
        await executor.RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, executor.FailedWaiting);
    }

    [Fact]
    public async Task Under_space_pressure_a_file_that_cannot_be_deleted_is_passed_over_and_the_next_oldest_goes_in_its_place()
    {
        _configuration = _configuration with { SpaceLimitBytes = 25 * U };
        SegmentId[] ids = [Recorded(4), Recorded(3), Recorded(2), Recorded(1)];
        _store.FailWhen = operation => operation == "delete" && _store.Operations.Count(name => name == "delete") == 1;

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        // What is freed is what really went: the stuck one stays, so three must go where two would have done.
        Assert.Equal((2, 1), (report.Deleted, report.DeleteFailures));
        Assert.Equal([ids[0], ids[3]], OnDisk);
        Assert.Equal([ids[0], ids[3]], Rows);
        Assert.True(report.UsedBytes > 15 * U);
    }

    [Fact]
    public async Task A_file_that_is_already_gone_is_dropped_from_the_index()
    {
        SegmentId id = Recorded(40);
        _store.Inner.Delete(id);

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(1, report.Deleted);
        Assert.Empty(Rows);
    }

    [Fact]
    public async Task A_segment_that_is_being_written_is_not_deleted_and_keeps_its_row()
    {
        SegmentId id = Id(40);
        using ISegmentWriter writer = _store.Inner.Begin(id, new byte[10 * U]);
        Row(id, 10 * U, TimeSpan.FromMinutes(1));

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal((0, 1), (report.Deleted, report.DeleteFailures));
        Assert.Equal([id], OnDisk);
        Assert.Equal([id], Rows);
        Assert.DoesNotContain("delete", _store.Operations);
    }

    [Fact]
    public async Task An_invalid_policy_deletes_nothing_and_raises_the_alert()
    {
        _configuration = _configuration with { GlobalRetention = CoreConfiguration.DefaultRetention with { TotalDays = 0 }, SpaceLimitBytes = 1 * U };
        Recorded(400);
        Recorded(1);

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, report.Deleted);
        Assert.Equal(2, OnDisk.Count());
        Assert.Contains(report.Alerts, alert => alert.Kind == RetentionAlertKind.PolicyInvalid && alert.Field == "retention.total_days");
        Assert.DoesNotContain("delete", _store.Operations);
        Assert.Contains(_log.At(LogLevel.Error), line => line.Message.Contains("retention.total_days", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0L, 90.0, "storage.space_limit_bytes")]
    [InlineData(-5L, 90.0, "storage.space_limit_bytes")]
    [InlineData(null, 0.0, "storage.space_limit_percent")]
    [InlineData(null, 101.0, "storage.space_limit_percent")]
    [InlineData(null, double.NaN, "storage.space_limit_percent")]
    public async Task A_space_limit_that_makes_no_sense_deletes_nothing_at_all_and_raises_the_alert(long? bytes, double percent, string field)
    {
        _configuration = _configuration with { SpaceLimitBytes = bytes, SpaceLimitPercent = percent };
        Recorded(400);
        Recorded(1);

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, report.Deleted);
        Assert.Equal(2, OnDisk.Count());
        Assert.Contains(report.Alerts, alert => alert.Kind == RetentionAlertKind.PolicyInvalid && alert.Field == field);
    }

    [Fact]
    public async Task A_camera_keeps_its_own_days_and_footage_of_a_camera_that_is_gone_keeps_the_global_ones()
    {
        var gate = new CoreCamera("gate", null, null, [], CoreConfiguration.DefaultRetention with { TotalDays = 7 });
        _configuration = _configuration with { Cameras = [gate] };
        Recorded(10, camera: "gate");
        SegmentId removed = Recorded(10, camera: "removed");
        Recorded(31, camera: "removed");

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal([removed], OnDisk);
        Assert.Equal(["removed"], report.CamerasWithFootage);
    }

    [Fact]
    public async Task When_the_last_footage_of_a_camera_that_is_no_longer_configured_goes_it_is_said_and_the_camera_has_no_footage()
    {
        Recorded(31, camera: "removed");
        Recorded(31, camera: "removed", stream: StreamRole.Main);
        SegmentId kept = Recorded(1);

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal([kept], OnDisk);
        Assert.Equal(["gate"], report.CamerasWithFootage);
        LoggedLine line = Assert.Single(_log.Lines, line => line.Message.Contains("last footage", StringComparison.Ordinal));
        Assert.Equal("removed", line.Properties["Camera"]);
    }

    [Fact]
    public async Task A_thousand_deletions_go_to_the_writing_thread_sixty_four_at_a_time_and_nothing_else_does()
    {
        for (int i = 0; i < 1_000; i++)
        {
            Recorded(40 + (i / 1440.0), units: 1);
        }

        RetentionReport report = await Executor(new RetentionExecutorOptions { DeleteBatch = 64, MinReserveBytes = 0, ReserveShare = 0 }).RunOnceAsync(CancellationToken.None);

        Assert.Equal(1_000, report.Deleted);
        Assert.Equal(16, _posts);
        Assert.Empty(OnDisk);
    }

    [Fact]
    public async Task A_backlog_larger_than_one_snapshot_is_deleted_in_rounds_within_one_pass()
    {
        for (int i = 0; i < 300; i++)
        {
            Recorded(40 + (i / 1440.0), units: 1);
        }

        SegmentId kept = Recorded(1, units: 1);

        RetentionReport report = await Executor(new RetentionExecutorOptions { MaxSnapshotSegments = 50, MinReserveBytes = 0, ReserveShare = 0 }).RunOnceAsync(CancellationToken.None);

        Assert.Equal(300, report.Deleted);
        Assert.Equal([kept], OnDisk);
    }

    [Fact]
    public async Task While_the_index_does_not_yet_account_for_everything_on_disk_nothing_is_deleted_for_space_and_aged_footage_still_goes()
    {
        _configuration = _configuration with { SpaceLimitBytes = 15 * U };
        Recorded(40);
        SegmentId[] young = [Recorded(3), Recorded(2), Recorded(1)];
        _index.Dispose();
        _index = SegmentIndex.OpenOrRebuild(IndexPath, _store.Inner, _time, out _, fill: false);
        Assert.False(_index.IsComplete);

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.True(report.SpaceSkipped);
        Assert.Equal(1, report.Deleted);
        Assert.Equal(young, OnDisk);

        // Which cameras have footage cannot be told while files may be on disk without rows: no retired id is given out on it.
        Assert.Null(report.CamerasWithFootage);

        _index.AddMissing(_store.Inner);
        RetentionReport later = await Executor().RunOnceAsync(CancellationToken.None);
        Assert.False(later.SpaceSkipped);
        Assert.Equal(["gate"], later.CamerasWithFootage);
        Assert.Equal([young[2]], OnDisk);
    }

    [Fact]
    public async Task A_segment_that_is_both_aged_out_and_among_the_oldest_under_pressure_is_deleted_once_and_raises_no_row_alert()
    {
        _configuration = _configuration with { SpaceLimitBytes = 15 * U };
        SegmentId old = Recorded(40);
        Recorded(2);
        SegmentId newest = Recorded(1);

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal([newest], OnDisk);
        Assert.Equal(2, report.Deleted);
        Assert.Equal(2, _store.Operations.Count(operation => operation == "delete"));
        Assert.DoesNotContain(old, OnDisk);
        Assert.DoesNotContain(report.Alerts, alert => alert.Kind == RetentionAlertKind.SnapshotRowInvalid);
    }

    [Fact]
    public async Task A_locked_clip_is_never_deleted_by_age_or_for_space()
    {
        _configuration = _configuration with { SpaceLimitBytes = 15 * U };
        SegmentId locked = Recorded(40);
        SegmentId lockedYoung = Recorded(3);
        Recorded(2);
        SegmentId newest = Recorded(1);
        _marks = new RetentionMarks([], [new LockedRange("gate", locked.StartUtc, locked.StartUtc.AddSeconds(10)), new LockedRange("gate", lockedYoung.StartUtc, lockedYoung.StartUtc)]);

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        // The limit is hard: whatever may go goes, the newest too, and the locked clips alone are over it.
        Assert.Equal([locked, lockedYoung], OnDisk);
        Assert.DoesNotContain(newest, OnDisk);
        Assert.Contains(report.Alerts, alert => alert.Kind == RetentionAlertKind.LockedExceedsLimit);
    }

    [Fact]
    public async Task Under_space_pressure_regular_footage_goes_before_older_event_footage()
    {
        _configuration = _configuration with { SpaceLimitBytes = 35 * U, GlobalRetention = KeepingEvents };
        SegmentId evented = Recorded(5);
        SegmentId[] regular = [Recorded(4), Recorded(3), Recorded(2)];
        SegmentId newest = Recorded(1);
        _marks = new RetentionMarks([new RecordedEvent("gate", evented.StartUtc.AddSeconds(5), evented.StartUtc.AddSeconds(6), Counted: true, TimeSpan.Zero, TimeSpan.Zero)], []);

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal([evented, regular[2], newest], OnDisk);
        Assert.Equal(2, report.Deleted);
    }

    [Fact]
    public async Task When_a_plan_sees_only_part_of_what_must_go_for_space_older_event_footage_in_it_still_waits_for_all_regular_footage()
    {
        // Twenty-one segments, a window of five: each round sees the event footage and four regular segments, and cannot
        // meet the limit with them. The planner would then take the event footage too; it must wait until no regular footage is left.
        _configuration = _configuration with { SpaceLimitBytes = 5 * U, GlobalRetention = KeepingEvents };
        SegmentId evented = Recorded(10, units: 1);
        SegmentId[] regular = [.. Enumerable.Range(0, 20).Select(i => Recorded(9.5 - (i * 0.45), units: 1))];
        _marks = new RetentionMarks([new RecordedEvent("gate", evented.StartUtc, evented.StartUtc.AddSeconds(1), Counted: true, TimeSpan.Zero, TimeSpan.Zero)], []);

        RetentionReport report = await Executor(new RetentionExecutorOptions { MaxSnapshotSegments = 5, MinReserveBytes = 0, ReserveShare = 0 }).RunOnceAsync(CancellationToken.None);

        Assert.Equal([evented, .. regular[16..]], OnDisk);
        Assert.Equal(16, report.Deleted);
        Assert.Empty(report.Alerts);
    }

    [Fact]
    public async Task A_file_larger_than_its_row_is_kept_while_the_file_says_it_is_young_and_goes_once_it_is_not()
    {
        // The row says a segment of no length 30 days and an hour old: past 30 days. The file holds two hours of footage.
        SegmentId id = Id(30 + (1 / 24.0));
        byte[] file = Mp4Builder.Concat(Mp4Builder.Moov(1, 90_000), Mp4Builder.Fragment(0, 1, sampleDuration: 2 * 3_600 * 90_000));
        using (ISegmentWriter writer = _store.Inner.Begin(id, file))
        {
            writer.Complete();
        }

        Row(id, 1, TimeSpan.Zero);
        RetentionExecutor executor = Executor();

        RetentionReport first = await executor.RunOnceAsync(CancellationToken.None);
        Assert.Equal((0, 1), (first.Deleted, first.DeleteFailures));
        Assert.Equal([id], OnDisk);
        Assert.Contains(_log.At(LogLevel.Warning), line => line.Message.Contains("disagrees", StringComparison.Ordinal));

        _time.Advance(TimeSpan.FromHours(1.5));
        RetentionReport second = await executor.RunOnceAsync(CancellationToken.None);
        Assert.Equal(1, second.Deleted);
        Assert.Empty(OnDisk);
        Assert.Empty(Rows);
    }

    [Fact]
    public async Task A_row_of_no_length_is_not_taken_at_its_word_and_the_file_says_how_long_the_footage_is()
    {
        // As a reconcile writes for a file it could not read then: the size is right, the length is none.
        SegmentId id = Id(30 + (1 / 24.0));
        byte[] file = Mp4Builder.Concat(Mp4Builder.Moov(1, 90_000), Mp4Builder.Fragment(0, 1, sampleDuration: 2 * 3_600 * 90_000));
        using (ISegmentWriter writer = _store.Inner.Begin(id, file))
        {
            writer.Complete();
        }

        Row(id, file.Length, TimeSpan.Zero);
        RetentionExecutor executor = Executor();

        RetentionReport first = await executor.RunOnceAsync(CancellationToken.None);
        Assert.Equal((0, 1), (first.Deleted, first.DeleteFailures));
        Assert.Equal([id], OnDisk);

        _time.Advance(TimeSpan.FromHours(1.5));
        RetentionReport second = await executor.RunOnceAsync(CancellationToken.None);
        Assert.Equal(1, second.Deleted);
        Assert.Empty(OnDisk);
    }

    [Fact]
    public async Task A_file_smaller_than_its_row_holds_less_than_the_row_says_and_goes_by_the_row()
    {
        // As after a power cut: the row was grown by a fragment that never reached the disk.
        SegmentId id = Id(31);
        using (ISegmentWriter writer = _store.Inner.Begin(id, new byte[5 * U]))
        {
            writer.Complete();
        }

        Row(id, 10 * U, TimeSpan.FromMinutes(1));

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(1, report.Deleted);
        Assert.Empty(OnDisk);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task What_a_pass_deletes_is_what_the_planner_would_delete_given_every_segment_at_once(int seed)
    {
        // Several cameras, one of them tiered, of mixed sizes and lengths: the executor shows the planner only a window,
        // and that window must be enough for the planner to choose what it would choose seeing everything.
        var random = new Random(seed);
        var tiered = new CoreCamera("dock", null, null, [], CoreConfiguration.DefaultRetention with { TotalDays = 20, Tiered = true, HighQualityDays = 5 });
        var shortLived = new CoreCamera("yard", null, null, [], CoreConfiguration.DefaultRetention with { TotalDays = 9 });
        _configuration = _configuration with { Cameras = [tiered, shortLived], SpaceLimitBytes = 600 * U };
        foreach (string camera in new[] { "gate", "dock", "yard", "gone" })
        {
            foreach (StreamRole stream in new[] { StreamRole.Main, StreamRole.Sub })
            {
                for (double age = 25; age > 0; age -= 0.3 + random.NextDouble())
                {
                    Recorded(age, units: 1 + random.Next(9), camera, stream, TimeSpan.FromSeconds(30 + random.Next(600)));
                }
            }
        }

        RetentionPolicy policy = new()
        {
            Global = _configuration.GlobalRetention,
            Cameras = _configuration.Cameras.ToDictionary(camera => camera.Id, camera => camera.Retention, StringComparer.Ordinal),
            SpaceLimitBytes = 600 * U,
        };
        var everything = new RetentionSnapshot
        {
            Segments = [.. _index.AllClosed().Select(segment => new RecordedSegment(segment.Id, TimeSpan.FromTicks(segment.DurationTicks * 1000 / 9), segment.SizeBytes))],
            Events = [],
            Locked = [],
            FilesystemCapacityBytes = null,
        };
        RetentionPlan whole = RetentionPlanner.Plan(everything, policy, Now);
        Assert.Contains(whole.Deletions, deletion => deletion.Reason == DeletionReason.SpacePressure);

        RetentionReport report = await Executor(new RetentionExecutorOptions { MinReserveBytes = 0, ReserveShare = 0, MaxSnapshotSegments = 40 }).RunOnceAsync(CancellationToken.None);

        HashSet<SegmentId> expected = [.. whole.Deletions.Select(deletion => deletion.Segment)];
        HashSet<SegmentId> left = [.. OnDisk];
        Assert.Empty(expected.Intersect(left));
        Assert.Equal(everything.Segments.Count - expected.Count, left.Count);
        Assert.Equal(expected.Count, report.Deleted);
    }

    [Fact]
    public async Task A_pass_that_meets_the_index_closed_by_the_stop_ends_quietly()
    {
        // The core stops beside retention and closes the index at the end of its stop; the pass may still be reading it.
        Recorded(40);
        using var cancel = new CancellationTokenSource();
        Func<VolumeFigures?> volume = () =>
        {
            cancel.Cancel();
            _index.Dispose();
            return null;
        };
        var executor = new RetentionExecutor(_index, _store, work => { work(); return true; }, () => _configuration, volume, _time, _log, NoReserve);

        await executor.RunAsync(cancel.Token).WaitAsync(Soon);

        Assert.Empty(_log.At(LogLevel.Error));
        Assert.Single(OnDisk);
    }

    [Fact]
    public async Task Two_passes_never_run_at_once()
    {
        Recorded(40);
        using var held = new ManualResetEventSlim();
        using var entered = new SemaphoreSlim(0);
        int asked = 0;
        Func<VolumeFigures?> volume = () =>
        {
            Interlocked.Increment(ref asked);
            entered.Release();
            held.Wait(Soon);
            return null;
        };
        var executor = new RetentionExecutor(_index, _store, work => { work(); return true; }, () => _configuration, volume, _time, _log, NoReserve);

        Task<RetentionReport> first = Task.Run(() => executor.RunOnceAsync(CancellationToken.None));
        Assert.True(await entered.WaitAsync(Soon));
        Task<RetentionReport> second = Task.Run(() => executor.RunOnceAsync(CancellationToken.None));
        await Task.Delay(100);
        Assert.Equal(1, Volatile.Read(ref asked));
        Assert.False(second.IsCompleted);

        held.Set();
        Assert.Equal(1, (await first.WaitAsync(Soon)).Deleted);
        Assert.Equal(0, (await second.WaitAsync(Soon)).Deleted);
        Assert.Equal(2, Volatile.Read(ref asked));
    }

    [Fact]
    public async Task A_pass_whose_deletions_wait_on_a_writing_thread_that_is_held_ends_when_it_is_cancelled_and_deletes_nothing_afterwards()
    {
        Recorded(40);
        var queued = new ConcurrentQueue<Action>();
        _post = work =>
        {
            queued.Enqueue(work);
            return true;
        };
        using var cancel = new CancellationTokenSource();

        Task<RetentionReport> pass = Executor().RunOnceAsync(cancel.Token);
        Assert.True(SpinWait.SpinUntil(() => !queued.IsEmpty, Soon));
        Assert.False(pass.IsCompleted);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pass.WaitAsync(Soon));

        // The writing thread comes back: the batch it held deletes nothing now.
        Assert.True(queued.TryDequeue(out Action? batch));
        batch();
        Assert.Single(OnDisk);
        Assert.Single(Rows);
    }

    [Fact]
    public async Task Running_does_a_pass_at_once_then_one_per_interval_and_ends_when_cancelled()
    {
        Recorded(40);
        RetentionExecutor executor = Executor();
        using var cancel = new CancellationTokenSource();

        Task running = Task.Run(() => executor.RunAsync(cancel.Token));
        Assert.True(SpinWait.SpinUntil(() => executor.LastReport is not null, Soon));
        Assert.Equal(1, executor.LastReport!.Deleted);
        Assert.Equal(Now, executor.LastReport.At);

        Recorded(31);
        _time.Advance(TimeSpan.FromSeconds(60));
        Assert.True(SpinWait.SpinUntil(() => executor.LastReport!.At == Now.AddSeconds(60), Soon));
        Assert.Equal(1, executor.LastReport!.Deleted);

        await cancel.CancelAsync();
        await running.WaitAsync(Soon);
    }

    [Fact]
    public async Task When_the_index_cannot_take_the_removals_the_files_stay_deleted_the_rows_stay_and_the_next_pass_removes_them_without_deleting_more()
    {
        _configuration = _configuration with { SpaceLimitBytes = 25 * U };
        SegmentId[] ids = [Recorded(4), Recorded(3), Recorded(2), Recorded(1)];
        RetentionExecutor executor = Executor();

        using (var foreign = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = IndexPath, Pooling = false }.ToString()))
        {
            foreign.Open();
            using (SqliteCommand begin = foreign.CreateCommand())
            {
                begin.CommandText = "BEGIN IMMEDIATE;";
                begin.ExecuteNonQuery();
            }

            RetentionReport held = await executor.RunOnceAsync(CancellationToken.None);
            Assert.Equal(ids[2..], OnDisk);
            Assert.Equal(ids, Rows);
            Assert.True(held.DeleteFailures > 0);
            // One wait on the held database, not one per round: the pass stops at the first removal it cannot make.
            Assert.Single(_log.At(LogLevel.Warning), line => line.Message.Contains("could not take the removal", StringComparison.Ordinal));
        }

        RetentionReport next = await executor.RunOnceAsync(CancellationToken.None);
        Assert.Equal(ids[2..], OnDisk);
        Assert.Equal(ids[2..], Rows);
        Assert.Equal(2, next.Deleted);
    }

    [Fact]
    public async Task Drops_older_than_the_oldest_footage_kept_are_forgotten()
    {
        Recorded(40);
        SegmentId kept = Recorded(2);
        _index.Dropped(new DropRange("gate", StreamRole.Sub, Now.AddDays(-41), Now.AddDays(-40.5), DropCause.WriterBehind));
        _index.Dropped(new DropRange("gate", StreamRole.Sub, Now.AddDays(-3), Now.AddDays(-1.5), DropCause.WriterBehind));

        await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal([kept], OnDisk);
        DropRange left = Assert.Single(_index.Drops("gate", Now.AddDays(-50), Now));
        Assert.Equal(Now.AddDays(-3), left.Start);
    }

    [Fact]
    public async Task What_a_pass_did_is_measured_by_camera_stream_reason_and_class_and_said_in_a_line_without_an_address()
    {
        var seen = new ConcurrentDictionary<string, double>(StringComparer.Ordinal);
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, listening) =>
        {
            if (ReferenceEquals(instrument.Meter, _meter) && instrument.Name.StartsWith("bullseye.retention.", StringComparison.Ordinal))
            {
                listening.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => seen.AddOrUpdate(Key(instrument, tags), value, (_, old) => old + value));
        listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => seen[Key(instrument, tags)] = value);
        listener.Start();

        _configuration = _configuration with { SpaceLimitBytes = 25 * U };
        Recorded(40);
        Recorded(2, camera: "yard", stream: StreamRole.Main);
        Recorded(1);

        // A segment of another camera that is still being written: it cannot go, so the space it holds is found elsewhere.
        SegmentId stuck = Id(35, camera: "dock");
        using ISegmentWriter writer = _store.Inner.Begin(stuck, new byte[10 * U]);
        Row(stuck, 10 * U, TimeSpan.FromMinutes(1));

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);
        listener.RecordObservableInstruments();

        Assert.Equal(1, seen["bullseye.retention.delete_failures camera=dock,stream=sub,cause=in_use"]);
        Assert.Equal(1, seen["bullseye.retention.segments_deleted camera=gate,stream=sub,reason=expired,class=regular"]);
        Assert.Equal(1, seen["bullseye.retention.segments_deleted camera=yard,stream=main,reason=space_pressure,class=regular"]);
        Assert.Equal(10 * U, seen["bullseye.retention.bytes_freed camera=yard,stream=main,reason=space_pressure,class=regular"]);
        Assert.Equal(Now.ToUnixTimeMilliseconds() / 1000.0, seen["bullseye.retention.last_pass"]);
        Assert.Equal(report.LimitBytes, (long)seen["bullseye.retention.limit"]);
        Assert.Contains(stuck, OnDisk);

        LoggedLine pressure = Assert.Single(_log.Lines, line => line.Properties.GetValueOrDefault("Reason")?.ToString() == "SpacePressure");
        Assert.Equal(("yard", "main", "Regular"), ((string)pressure.Properties["Camera"]!, (string)pressure.Properties["Stream"]!, pressure.Properties["FootageClass"]!.ToString()));
        Assert.DoesNotContain(_log.Lines, line => line.Message.Contains("rtsp", StringComparison.OrdinalIgnoreCase) || line.Message.Contains(_directory.Path, StringComparison.OrdinalIgnoreCase));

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

    [Fact]
    public void The_figures_of_the_volume_that_holds_a_directory_are_read_and_a_place_that_cannot_be_asked_gives_none()
    {
        VolumeFigures? figures = VolumeFigures.Read(_directory.Path);

        Assert.NotNull(figures);
        Assert.True(figures.Value.TotalBytes > 0);
        Assert.InRange(figures.Value.FreeBytes, 0, figures.Value.TotalBytes);
        Assert.Null(VolumeFigures.Read(string.Empty));
        Assert.Null(VolumeFigures.Read("\0"));
    }

    /// <summary>
    /// A fixed set of seeds from the review's adversarial probe: windows of 15, 60 and unbounded; events or none; the
    /// filesystem or the configured limit binding. Seeds 24 and 36 once stalled on kept event footage (review I1).
    /// </summary>
    public static TheoryData<int, int, bool> AdversarialSeeds()
    {
        var data = new TheoryData<int, int, bool>();
        foreach (int seed in new[] { 1, 2, 3, 4, 5, 6, 9, 12, 18, 24, 30, 36, 42, 48 })
        {
            data.Add(seed, seed % 3 == 0 ? 15 : (seed % 3 == 1 ? 60 : 100_000), seed % 2 == 0);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(AdversarialSeeds))]
    public async Task Pass_after_pass_retention_deletes_exactly_what_the_planner_would_given_every_segment_and_event_at_once(int seed, int window, bool withEvents)
    {
        var random = new Random(seed * 7919);
        var cameras = new List<CoreCamera>();
        for (int c = 0; c < 8; c++)
        {
            double total = 3 + random.Next(30);
            bool tiered = random.Next(2) == 0;
            double? high = tiered ? Math.Max(1, Math.Round(total * (0.1 + (random.NextDouble() * 0.8)), 2)) : null;
            var mode = (EventFootageMode)random.Next(3);
            var quality = (EventFootageQuality)random.Next(3);
            double eventDays = Math.Max(1, total + random.Next(-5, 10));
            cameras.Add(new CoreCamera($"c{c}", null, null, [], CoreConfiguration.DefaultRetention with { TotalDays = total, Tiered = tiered, HighQualityDays = high, EventMode = mode, EventQuality = quality, EventHighQualityDays = eventDays, EventLowQualityDays = Math.Max(1, eventDays - 3), EventSpacePercent = 5 + random.Next(50) }));
        }

        var events = new List<RecordedEvent>();
        foreach (string camera in cameras.Select(camera => camera.Id).Concat(["gone1", "gone2"]))
        {
            foreach (StreamRole stream in new[] { StreamRole.Main, StreamRole.Sub })
            {
                for (double age = 40; age > 0.01; age -= 0.05 + (random.NextDouble() * 1.5))
                {
                    long units = 1 + random.Next(30);
                    var length = TimeSpan.FromSeconds(10 + random.Next(1800));
                    SegmentId id = Id(age, camera, stream);
                    if (OnDisk.Contains(id))
                    {
                        continue;
                    }

                    Recorded(age, units, camera, stream, length);
                    if (withEvents && random.Next(25) == 0)
                    {
                        events.Add(new RecordedEvent(camera, id.StartUtc.AddSeconds(random.Next(5)), id.StartUtc.AddSeconds(5 + random.Next(60)), Counted: random.Next(4) != 0, TimeSpan.FromSeconds(random.Next(30)), TimeSpan.FromSeconds(random.Next(30))));
                    }
                }
            }
        }

        _marks = new RetentionMarks(events, []);
        long closed = _index.Totals().ClosedBytes;
        long limit = (long)(closed * (0.2 + (random.NextDouble() * 0.5)));
        long free = random.Next(2) == 0 ? (long)(closed * 0.05) : closed * 10;
        long volume = closed + free + 1;
        _configuration = _configuration with { Cameras = cameras, SpaceLimitBytes = limit };
        _volume = new VolumeFigures(volume, free);

        var policy = new RetentionPolicy
        {
            Global = _configuration.GlobalRetention,
            Cameras = cameras.ToDictionary(camera => camera.Id, camera => camera.Retention, StringComparer.Ordinal),
            SpaceLimitBytes = limit,
        };
        var everything = new RetentionSnapshot
        {
            Segments = [.. _index.AllClosed().Select(segment => new RecordedSegment(segment.Id, TimeSpan.FromTicks(segment.DurationTicks * 1000 / 9), segment.SizeBytes))],
            Events = events,
            Locked = [],
            FilesystemCapacityBytes = closed + free,
        };
        HashSet<SegmentId> expected = [.. RetentionPlanner.Plan(everything, policy, Now).Deletions.Select(deletion => deletion.Segment)];
        HashSet<SegmentId> before = [.. OnDisk];
        var deleted = new HashSet<SegmentId>();

        using RetentionExecutor executor = Executor(new RetentionExecutorOptions { MinReserveBytes = 0, ReserveShare = 0, MaxSnapshotSegments = window, MaxRounds = 1_000 });
        for (int pass = 0; pass < 200; pass++)
        {
            RetentionReport report = await executor.RunOnceAsync(CancellationToken.None);
            HashSet<SegmentId> after = [.. OnDisk];
            HashSet<SegmentId> gone = [.. before.Except(after)];
            Assert.Empty(gone.Except(expected));
            deleted.UnionWith(gone);
            before = after;

            // The disk frees what was deleted, as a real one would.
            _volume = new VolumeFigures(volume, free + (closed - _index.Totals().ClosedBytes));
            if (report.Deleted == 0)
            {
                break;
            }
        }

        Assert.Empty(expected.Except(deleted));
    }

    [Fact]
    public async Task Kept_event_footage_larger_than_a_window_does_not_stop_regular_footage_from_going_for_space()
    {
        // Twenty old segments carry an event that keeps them ninety days; the window is ten. The limit is exceeded,
        // and the regular footage behind the event footage must still go, as the planner given everything would have it.
        var gate = new CoreCamera("gate", null, null, [], CoreConfiguration.DefaultRetention with { TotalDays = 30, EventMode = EventFootageMode.Days, EventHighQualityDays = 90, EventLowQualityDays = 90 });
        _configuration = _configuration with { Cameras = [gate], SpaceLimitBytes = 30 * U };
        SegmentId[] evented = [.. Enumerable.Range(0, 20).Select(i => Recorded(60 - i, units: 1))];
        SegmentId[] regular = [.. Enumerable.Range(0, 20).Select(i => Recorded(20 - (i * 0.5), units: 1))];
        _marks = new RetentionMarks([new RecordedEvent("gate", evented[0].StartUtc, evented[^1].StartUtc.AddSeconds(1), Counted: true, TimeSpan.Zero, TimeSpan.Zero)], []);

        RetentionReport report = await Executor(new RetentionExecutorOptions { MaxSnapshotSegments = 10, MinReserveBytes = 0, ReserveShare = 0 }).RunOnceAsync(CancellationToken.None);

        // 40 recorded, 30 allowed: the ten oldest regular segments go; all the event footage stays.
        Assert.Equal(10, report.Deleted);
        Assert.Equal([.. evented, .. regular[10..]], OnDisk);
    }

    [Fact]
    public async Task A_file_the_row_calls_past_a_cap_is_refused_while_the_file_says_it_is_younger_and_goes_once_it_is_not()
    {
        // Regular LQ is kept up to 12 h. The row says a segment of no length, 13 h old; the file holds two hours of footage, so it ends 11 h ago.
        _configuration = _configuration with { GlobalRetention = CoreConfiguration.DefaultRetention with { RegularLowQualityCap = TimeSpan.FromHours(12) } };
        SegmentId id = Id(13 / 24.0);
        byte[] file = Mp4Builder.Concat(Mp4Builder.Moov(1, 90_000), Mp4Builder.Fragment(0, 1, sampleDuration: 2 * 3_600 * 90_000));
        using (ISegmentWriter writer = _store.Inner.Begin(id, file))
        {
            writer.Complete();
        }

        Row(id, 1, TimeSpan.Zero);
        RetentionExecutor executor = Executor();

        RetentionReport first = await executor.RunOnceAsync(CancellationToken.None);
        Assert.Equal((0, 1), (first.Deleted, first.DeleteFailures));
        Assert.Equal([id], OnDisk);
        Assert.Contains(_log.At(LogLevel.Warning), line => line.Message.Contains("disagrees", StringComparison.Ordinal));

        _time.Advance(TimeSpan.FromHours(1.5));
        RetentionReport second = await executor.RunOnceAsync(CancellationToken.None);
        Assert.Equal(1, second.Deleted);
        Assert.Empty(OnDisk);
    }

    [Theory]
    [InlineData("retention.cap_regular_hq")]
    [InlineData("retention.cap_regular_lq")]
    [InlineData("retention.cap_event_hq")]
    [InlineData("retention.cap_event_lq")]
    public async Task A_cap_that_makes_no_sense_deletes_nothing_and_raises_the_alert(string field)
    {
        CameraRetention retention = field switch
        {
            "retention.cap_regular_hq" => CoreConfiguration.DefaultRetention with { RegularHighQualityCap = TimeSpan.Zero },
            "retention.cap_regular_lq" => CoreConfiguration.DefaultRetention with { RegularLowQualityCap = TimeSpan.Zero },
            "retention.cap_event_hq" => CoreConfiguration.DefaultRetention with { EventHighQualityCap = TimeSpan.Zero },
            _ => CoreConfiguration.DefaultRetention with { EventLowQualityCap = TimeSpan.Zero },
        };
        _configuration = _configuration with { GlobalRetention = retention, SpaceLimitBytes = 1 * U };
        Recorded(400);
        Recorded(1);

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, report.Deleted);
        Assert.Equal(2, OnDisk.Count());
        Assert.Contains(report.Alerts, alert => alert.Kind == RetentionAlertKind.PolicyInvalid && alert.Field == field);
        Assert.DoesNotContain("delete", _store.Operations);
    }
}
