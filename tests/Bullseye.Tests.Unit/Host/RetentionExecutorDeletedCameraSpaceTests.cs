using System.Diagnostics.Metrics;
using SettingsLayer = Bullseye.Control.Domain.Settings.SettingsLayer;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Retention;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Mp4;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// A deleted camera's footage under the space strategy, against a real index and a store in memory: it has no space of its own and
/// goes first, oldest first, when space is needed, its last hour of low quality included; nothing of it goes while what is kept fits.
/// Footage is in segments of ten minutes; sizes are in units of a thousand bytes.
/// </summary>
public sealed class RetentionExecutorDeletedCameraSpaceTests : IDisposable
{
    private const long U = 1_000;
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Ten = TimeSpan.FromMinutes(10);
    private static readonly CameraRetention SpaceSplit = CoreConfiguration.DefaultRetention with { QualitySplit = QualitySplit.Space };

    private readonly TempDirectory _directory = new();
    private readonly FaultInjectingSegmentStore _store = new();
    private readonly ManualTimeProvider _time = new(Now);
    private readonly Meter _meter = new("Bullseye.Media");
    private readonly SegmentIndex _index;
    private CoreConfiguration _configuration;
    private RetentionMarks _marks = RetentionMarks.None;

    public RetentionExecutorDeletedCameraSpaceTests()
    {
        _index = SegmentIndex.OpenOrRebuild(Path.Combine(_directory.Path, SegmentIndex.FileName), _store.Inner, _time, out _);
        _configuration = CoreConfiguration.Empty with
        {
            Version = 1,
            RetentionStrategy = RetentionStrategy.Space,
            GlobalRetention = SpaceSplit,
            Cameras = [Camera("gate")],
        };
    }

    public void Dispose()
    {
        _meter.Dispose();
        _index.Dispose();
        _directory.Dispose();
    }

    private static CoreCamera Camera(string id) =>
        new(id, null, null, [new CoreStream(StreamRole.Main, new Uri("rtsp://192.0.2.1/main"), TimeSpan.FromSeconds(20), true), new CoreStream(StreamRole.Sub, new Uri("rtsp://192.0.2.1/sub"), TimeSpan.FromSeconds(20), true)], SpaceSplit);

    private RetentionExecutor Executor() => new(
        _index,
        _store,
        work =>
        {
            work();
            return true;
        },
        () => _configuration,
        () => new VolumeFigures(1_000_000 * U, 900_000 * U),
        _time,
        new RecordedLog(),
        new RetentionExecutorOptions { MinReserveBytes = 0, ReserveShare = 0 },
        () => 0,
        () => _marks,
        _meter);

    /// <summary>Unbroken footage of one stream: <paramref name="days"/> of ten-minute segments of <paramref name="units"/> each, the newest ending <paramref name="startDaysAgo"/> before now.</summary>
    private SegmentId[] Record(string camera, StreamRole stream, double days, long units, double startDaysAgo = 0)
    {
        int count = (int)(TimeSpan.FromDays(days) / Ten);
        var ids = new List<SegmentId>(count);
        for (int i = count; i >= 1; i--)
        {
            DateTimeOffset start = Now - TimeSpan.FromDays(startDaysAgo) - (Ten * i);
            var id = new SegmentId(camera, stream, DateTimeOffset.FromUnixTimeMilliseconds(start.ToUnixTimeMilliseconds()));
            using (ISegmentWriter writer = _store.Inner.Begin(id, new byte[units * U]))
            {
                writer.Complete();
            }

            _index.Opened(id, units * U);
            _index.Grown(id, units * U, (long)(Ten.TotalSeconds * MediaTime.ClockRate), new KeyframeEntry(0, 1));
            _index.Closed(id);
            ids.Add(id);
        }

        return [.. ids];
    }

    private HashSet<SegmentId> Indexed() => [.. _index.AllClosed().Select(segment => segment.Id)];

    private HashSet<SegmentId> OnDisk() => [.. _store.Inner.Segments.Select(segment => segment.Id)];

    private HashSet<SegmentId> Of(string camera) => [.. Indexed().Where(id => id.CameraId == camera)];

    private void AssertDiskMatchesIndex() => Assert.Equal(Indexed(), OnDisk());

    /// <summary>
    /// The locks the core runs with for these clips of open cases, as a server gets them: through the control plane's configuration, in
    /// which only "gate" is a stored camera, and the core's reading of it.
    /// </summary>
    private static IReadOnlyList<LockedRange> LocksSentFor(params (string Camera, DateTimeOffset Start, DateTimeOffset End)[] clips)
    {
        Wire.DesiredConfiguration desired = DesiredConfigurationBuilder.Build(
            2,
            [new StoredCamera(new CameraRecord("gate", "gate", "CameraSim", "H264 Dual", "192.0.2.1", null, "main", "sub", Now), new CameraSecret("viewer", "sim-password", new Uri("rtsp://192.0.2.1/main"), new Uri("rtsp://192.0.2.1/sub")))],
            new StoredSettings(SettingsLayer.Empty, new Dictionary<string, SettingsLayer>(), [], new Dictionary<string, long>()),
            locked: clips);
        CoreConfiguration core = WireMapping.ToCore(desired, HostConfiguration.DefaultGopCacheBytes, out IReadOnlyList<string> problems, out _);
        Assert.Empty(problems);
        return core.Locked;
    }

    [Fact]
    public async Task A_clip_of_an_open_case_on_a_deleted_camera_across_a_segment_boundary_keeps_both_segments_and_the_rest_goes_oldest_first()
    {
        SegmentId[] removed = Record("nvt-3", StreamRole.Main, 1, 20, startDaysAgo: 29);
        HashSet<SegmentId> gate = [.. Record("gate", StreamRole.Main, 3, 50), .. Record("gate", StreamRole.Sub, 3, 5)];

        // The clip runs from the last minute of removed[5] into the first minute of removed[6]; the camera is deleted, the case open.
        _marks = new RetentionMarks([], LocksSentFor(("nvt-3", removed[5].StartUtc.AddMinutes(9), removed[6].StartUtc.AddMinutes(1))));
        _configuration = _configuration with { SpaceLimitBytes = _index.Totals().ClosedBytes - (100 * 20 * U) };

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        // A hundred segments of nvt-3 go, the oldest of them, passing over the two the clip holds; the gate keeps everything.
        SegmentId[] expected = [.. removed.Take(5), .. removed.Skip(7).Take(95)];
        Assert.Equal(100, report.Deleted);
        Assert.Equal(removed.Except(expected).ToHashSet(), Of("nvt-3"));
        Assert.Contains(removed[5], Indexed());
        Assert.Contains(removed[6], Indexed());
        Assert.Equal(gate, Of("gate"));
        AssertDiskMatchesIndex();
    }

    [Fact]
    public async Task A_deleted_camera_whose_last_hour_of_low_quality_is_all_it_holds_gives_it_up_first_and_the_live_camera_keeps_everything()
    {
        // Seen on a real server: nvt-3 was deleted 29 days ago and all it holds is the last hour of its sub stream.
        SegmentId[] gone = Record("nvt-3", StreamRole.Sub, 1 / 24.0, 50, startDaysAgo: 29);
        HashSet<SegmentId> gate = [.. Record("gate", StreamRole.Main, 3, 50), .. Record("gate", StreamRole.Sub, 3, 5)];
        long limit = _index.Totals().ClosedBytes - (gone.Length * 50 * U);
        _configuration = _configuration with { SpaceLimitBytes = limit };

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(6, gone.Length);
        Assert.Equal((gone.Length, gone.Length * 50 * U), (report.Deleted, report.DeletedBytes));
        Assert.Empty(Of("nvt-3"));
        Assert.Equal(gate, Of("gate"));
        Assert.Equal(limit, _index.Totals().ClosedBytes);
        AssertDiskMatchesIndex();
    }

    [Fact]
    public async Task A_deleted_camera_gives_up_its_footage_oldest_first_before_older_footage_of_a_live_camera_over_its_budget()
    {
        // The gate holds ten days and the yard two at the same rate, so the gate is far over its budget and its oldest footage is
        // older than anything of nvt-3, deleted a day ago. Space needs half of nvt-3: that half goes, oldest first, and nothing else.
        HashSet<SegmentId> gate = [.. Record("gate", StreamRole.Main, 10, 50), .. Record("gate", StreamRole.Sub, 10, 5)];
        HashSet<SegmentId> yard = [.. Record("yard", StreamRole.Main, 2, 50), .. Record("yard", StreamRole.Sub, 2, 5)];
        SegmentId[] removed = [.. Record("nvt-3", StreamRole.Main, 1, 20, startDaysAgo: 1), .. Record("nvt-3", StreamRole.Sub, 1, 2, startDaysAgo: 1)];
        long removedBytes = 144 * 22 * U;
        long limit = _index.Totals().ClosedBytes - (removedBytes / 2);
        _configuration = _configuration with { SpaceLimitBytes = limit, Cameras = [Camera("gate"), Camera("yard")] };

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.True(report.Deleted > 0);
        Assert.Equal(gate, Of("gate"));
        Assert.Equal(yard, Of("yard"));
        HashSet<SegmentId> left = Of("nvt-3");
        DateTimeOffset lastGone = removed.Where(id => !left.Contains(id)).Max(id => id.StartUtc);
        DateTimeOffset firstLeft = left.Min(id => id.StartUtc);
        Assert.True(lastGone <= firstLeft);
        Assert.InRange(_index.Totals().ClosedBytes, limit - (20 * U), limit);
        AssertDiskMatchesIndex();
    }

    [Fact]
    public async Task Nothing_of_a_deleted_camera_goes_early_while_what_is_kept_fits_the_limit()
    {
        Record("nvt-3", StreamRole.Main, 1, 20, startDaysAgo: 29);
        Record("nvt-3", StreamRole.Sub, 1, 2, startDaysAgo: 29);
        Record("gate", StreamRole.Main, 3, 50);
        Record("gate", StreamRole.Sub, 3, 5);
        HashSet<SegmentId> before = Indexed();
        _configuration = _configuration with { SpaceLimitBytes = _index.Totals().ClosedBytes };

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, report.Deleted);
        Assert.Equal(before, Indexed());
        AssertDiskMatchesIndex();
    }

    [Fact]
    public async Task A_live_camera_still_keeps_the_newest_hour_of_its_low_quality_when_everything_else_has_gone()
    {
        Record("nvt-3", StreamRole.Sub, 1 / 24.0, 50, startDaysAgo: 29);
        SegmentId[] sub = Record("gate", StreamRole.Sub, 1, 5);
        Record("gate", StreamRole.Main, 1, 50);
        _configuration = _configuration with { SpaceLimitBytes = 10 * U };

        await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(sub.TakeLast(6).ToHashSet(), Indexed());
        AssertDiskMatchesIndex();
    }

    [Fact]
    public async Task Footage_held_by_cases_stays_whoever_it_belongs_to_however_much_space_is_needed()
    {
        SegmentId[] removedMain = Record("nvt-3", StreamRole.Main, 1, 20, startDaysAgo: 29);
        SegmentId[] removedSub = Record("nvt-3", StreamRole.Sub, 1 / 24.0, 50, startDaysAgo: 29);
        SegmentId[] gateMain = Record("gate", StreamRole.Main, 1, 50);
        SegmentId[] gateSub = Record("gate", StreamRole.Sub, 1, 5);
        // A clip holds an instant of its camera, both streams: the last minutes of nvt-3 and an instant of the gate hold two segments each.
        SegmentId[] held = [removedMain[10], removedSub[^1], gateMain[3]];
        _marks = new RetentionMarks([], LocksSentFor([.. held.Select(id => (id.CameraId, id.StartUtc.AddSeconds(1), id.StartUtc.AddSeconds(2)))]));
        _configuration = _configuration with { SpaceLimitBytes = 10 * U };

        await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(new HashSet<SegmentId> { removedMain[10], removedMain[^1], removedSub[^1] }, Of("nvt-3"));
        Assert.Contains(gateMain[3], Indexed());
        Assert.Equal(new HashSet<SegmentId>([.. gateSub.TakeLast(6), gateMain[3], gateSub[3]]), Of("gate"));
        AssertDiskMatchesIndex();
    }

    [Fact]
    public async Task A_file_that_cannot_be_deleted_keeps_its_row_and_goes_first_once_space_is_needed_again_and_a_repeat_deletes_nothing_more()
    {
        SegmentId[] removed = Record("nvt-3", StreamRole.Sub, 2 / 24.0, 50, startDaysAgo: 29);
        HashSet<SegmentId> gate = [.. Record("gate", StreamRole.Main, 3, 50), .. Record("gate", StreamRole.Sub, 3, 5)];
        long limit = _index.Totals().ClosedBytes - (removed.Length * 50 * U);
        _configuration = _configuration with { SpaceLimitBytes = limit };
        int deletes = 0;
        _store.FailWhen = operation => operation == "delete" && ++deletes == 1;
        RetentionExecutor executor = Executor();

        RetentionReport first = await executor.RunOnceAsync(CancellationToken.None);

        // One file refused: its row stays with it, and the rest of nvt-3 is gone.
        Assert.Equal(1, first.DeleteFailures);
        SegmentId refused = Assert.Single(Of("nvt-3"));
        AssertDiskMatchesIndex();
        Assert.True(_index.Totals().ClosedBytes <= limit);

        // A repeat, before and after the wait for a refused file, deletes nothing: what is kept fits.
        HashSet<SegmentId> settled = Indexed();
        Assert.Equal(0, (await executor.RunOnceAsync(CancellationToken.None)).Deleted);
        _time.Advance(new RetentionExecutorOptions().RetryFailedAfter);
        Assert.Equal(0, (await executor.RunOnceAsync(CancellationToken.None)).Deleted);
        Assert.Equal(settled, Indexed());
        AssertDiskMatchesIndex();

        // Space is needed again: the refused file of nvt-3 goes before anything of the gate.
        HashSet<SegmentId> gateNow = Of("gate");
        _configuration = _configuration with { SpaceLimitBytes = _index.Totals().ClosedBytes - (50 * U) };
        RetentionReport again = await executor.RunOnceAsync(CancellationToken.None);

        Assert.Equal(1, again.Deleted);
        Assert.DoesNotContain(refused, Indexed());
        Assert.Equal(gateNow, Of("gate"));
        Assert.Subset(gate, gateNow);
        AssertDiskMatchesIndex();
    }
}
