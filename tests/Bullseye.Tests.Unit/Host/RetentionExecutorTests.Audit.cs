using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Retention;
using Bullseye.Media.Storage;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// The space audit: the executor's cases where the volume and the files matter, beyond the ones above.
/// Each figure differs from the others, so a swapped field cannot pass by chance.
/// </summary>
public sealed partial class RetentionExecutorTests
{
    [Fact]
    public async Task The_owners_case_a_size_over_what_the_volume_holds_keeps_footage_under_what_it_holds_and_the_report_gives_each_figure()
    {
        // 512 asked for; 300 recorded, 210 free, a reserve of 2: the volume holds 508.
        _configuration = _configuration with { SpaceLimitBytes = 512 * U };
        _volume = new VolumeFigures(TotalBytes: 1_000 * U, FreeBytes: 210 * U);
        for (int day = 30; day > 0; day--)
        {
            Recorded(day - 0.5, units: 10);
        }

        RetentionReport report = await Executor(new RetentionExecutorOptions { MinReserveBytes = 2 * U, ReserveShare = 0 }).RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, report.Deleted);
        Assert.Equal(512 * U, report.ConfiguredLimitBytes);
        Assert.Equal(508 * U, report.FilesystemBytes);
        Assert.Equal(508 * U, report.LimitBytes);
        Assert.Equal(300 * U, report.UsedBytes);
        Assert.True(report.LimitCapped);
        Assert.Single(report.Alerts, alert => alert.Kind == RetentionAlertKind.LimitUnreachable);
    }

    [Fact]
    public async Task Other_data_growing_on_the_volume_lowers_the_limit_at_the_next_pass_and_shrinking_again_deletes_nothing_more()
    {
        SegmentId[] ids = [Recorded(4), Recorded(3), Recorded(2), Recorded(1)];

        // The streams write 6 in an interval, so the margin is 12; the limit asked for is 60.
        _configuration = _configuration with { SpaceLimitBytes = 60 * U };
        _bitsPerSecond = 800;
        RetentionExecutor executor = Executor();

        // 40 recorded and 30 free: 70 held, so the 60 asked for, less the margin, is 48.
        _volume = new VolumeFigures(TotalBytes: 100 * U, FreeBytes: 30 * U);
        RetentionReport roomy = await executor.RunOnceAsync(CancellationToken.None);

        // Other data takes all the free space: 40 held, less the margin is 28, so the two oldest go.
        _volume = new VolumeFigures(TotalBytes: 100 * U, FreeBytes: 0);
        RetentionReport full = await executor.RunOnceAsync(CancellationToken.None);

        // The other data shrinks again: what went is not brought back, and nothing more goes.
        _volume = new VolumeFigures(TotalBytes: 100 * U, FreeBytes: 60 * U);
        RetentionReport freed = await executor.RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, roomy.Deleted);
        Assert.Equal((2, 40 * U, 28 * U), (full.Deleted, full.FilesystemBytes, full.LimitBytes));
        Assert.Equal(0, freed.Deleted);
        Assert.Equal(ids[2..], OnDisk);
        Assert.False(freed.LimitCapped);
        Assert.DoesNotContain(freed.Alerts, alert => alert.Kind == RetentionAlertKind.LimitUnreachable);
    }

    [Fact]
    public async Task Free_space_under_the_reserve_gives_the_reserve_back_from_the_oldest_footage()
    {
        _volume = new VolumeFigures(TotalBytes: 1_000 * U, FreeBytes: 3 * U);
        SegmentId[] ids = [Recorded(4), Recorded(3), Recorded(2), Recorded(1)];

        RetentionReport report = await Executor(new RetentionExecutorOptions { MinReserveBytes = 15 * U, ReserveShare = 0 }).RunOnceAsync(CancellationToken.None);

        // 40 recorded, 3 free, 15 kept free: 28 held, so two segments go and 23 is free afterwards.
        Assert.Equal(28 * U, report.FilesystemBytes);
        Assert.Equal(ids[2..], OnDisk);
    }

    [Fact]
    public async Task Other_data_that_leaves_less_than_the_reserve_even_with_no_footage_is_said_and_never_reported_as_negative_room()
    {
        // The spec: "If the configured limit cannot be reached on this filesystem, settings show a warning." Here the volume
        // cannot hold even the reserve: 20 recorded, nothing free, a reserve of 30. Deleting footage cannot make room, and the
        // user must be told; the room shown must not be less than nothing.
        _volume = new VolumeFigures(TotalBytes: 1_000 * U, FreeBytes: 0);
        Recorded(2);
        Recorded(1);

        RetentionReport report = await Executor(new RetentionExecutorOptions { MinReserveBytes = 30 * U, ReserveShare = 0 }).RunOnceAsync(CancellationToken.None);

        Assert.True(report.FilesystemBytes is null or >= 0, $"room reported as {report.FilesystemBytes}");
        Assert.True(report.LimitCapped);
        Assert.Single(report.Alerts, alert => alert.Kind == RetentionAlertKind.LimitUnreachable);
        Assert.Equal("The disk has no room for recordings beside its other data and the space kept free.", MediaControl.LimitUnreachableMessage(report));

        // Nothing is deleted for room that deleting cannot make: the limit used is the one configured.
        Assert.Equal(0, report.Deleted);
        Assert.Equal(1_000 * U, report.LimitBytes);
    }

    [Fact]
    public async Task The_unreachable_alert_clears_on_the_first_pass_whose_volume_holds_the_limit_again()
    {
        _configuration = _configuration with { SpaceLimitBytes = 60 * U };
        Recorded(2);
        Recorded(1);
        RetentionExecutor executor = Executor();

        _volume = new VolumeFigures(TotalBytes: 100 * U, FreeBytes: 30 * U);
        RetentionReport capped = await executor.RunOnceAsync(CancellationToken.None);
        _volume = new VolumeFigures(TotalBytes: 100 * U, FreeBytes: 40 * U);
        RetentionReport exact = await executor.RunOnceAsync(CancellationToken.None);

        Assert.True(capped.LimitCapped);
        Assert.Contains(capped.Alerts, alert => alert.Kind == RetentionAlertKind.LimitUnreachable);

        // 20 recorded and 40 free hold exactly the 60 asked for: the limit is kept, and nothing is said.
        Assert.False(exact.LimitCapped);
        Assert.Equal(60 * U, exact.LimitBytes);
        Assert.DoesNotContain(exact.Alerts, alert => alert.Kind == RetentionAlertKind.LimitUnreachable);
    }

    [Fact]
    public async Task A_volume_that_turned_read_only_deletes_nothing_keeps_every_row_and_counts_each_refusal()
    {
        _configuration = _configuration with { SpaceLimitBytes = 15 * U };
        SegmentId[] ids = [Recorded(31), Recorded(3), Recorded(2), Recorded(1)];
        _store.Failure = SegmentStoreFailure.ReadOnly;
        _store.FailWhen = operation => operation == "delete";

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, report.Deleted);
        Assert.Equal(ids, OnDisk);
        Assert.Equal(ids, Rows);
        Assert.True(report.DeleteFailures >= 3, $"{report.DeleteFailures} failures");
        Assert.True(report.UsedBytes > report.LimitBytes);
    }

    [Fact]
    public async Task A_limit_lowered_while_recording_deletes_down_to_it_at_the_next_pass_and_a_raised_one_deletes_nothing()
    {
        SegmentId[] ids = [Recorded(5), Recorded(4), Recorded(3), Recorded(2), Recorded(1)];
        RetentionExecutor executor = Executor();

        _configuration = _configuration with { SpaceLimitBytes = 30 * U };
        RetentionReport lowered = await executor.RunOnceAsync(CancellationToken.None);
        _configuration = _configuration with { SpaceLimitBytes = 1_000 * U };
        RetentionReport raised = await executor.RunOnceAsync(CancellationToken.None);

        Assert.Equal(2, lowered.Deleted);
        Assert.Equal(0, raised.Deleted);
        Assert.Equal(ids[2..], OnDisk);
    }

    [Fact]
    public async Task A_new_executor_after_a_restart_mid_pass_removes_the_rows_whose_files_went_and_deletes_nothing_else()
    {
        _configuration = _configuration with { SpaceLimitBytes = 20 * U };
        SegmentId[] ids = [Recorded(4), Recorded(3), Recorded(2), Recorded(1)];

        // The crash: the two oldest files went, their rows did not.
        _store.Inner.Delete(ids[0]);
        _store.Inner.Delete(ids[1]);

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(ids[2..], OnDisk);
        Assert.Equal(ids[2..], Rows);
        Assert.Equal(0, report.DeleteFailures);
    }

    [Fact]
    public async Task After_a_pass_the_footage_kept_is_within_the_limit_the_report_gives()
    {
        _configuration = _configuration with { SpaceLimitBytes = 47 * U };
        _volume = new VolumeFigures(TotalBytes: 1_000 * U, FreeBytes: 900 * U);
        for (int day = 9; day > 0; day--)
        {
            Recorded(day, units: 7);
        }

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(47 * U, report.LimitBytes);
        Assert.True(report.UsedBytes <= report.LimitBytes);
        Assert.Equal(_index.Totals().ClosedBytes, report.UsedBytes);
        Assert.Equal(6 * 7 * U, report.UsedBytes);
    }
}
