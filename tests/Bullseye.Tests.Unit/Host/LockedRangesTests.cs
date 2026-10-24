using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Media.Retention;
using Bullseye.Media.Storage;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// Locked footage (a clip in a case): sent with the configuration, kept by retention, saved with what runs, and never a
/// reason to restart a stream. The cameras receive nothing, so the only footage is what a test writes.
/// </summary>
public sealed class LockedRangesTests : IAsyncDisposable
{
    private const long U = 1_000;
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    private readonly TempDirectory _directory = new();
    private readonly RecordedLog _log = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 14, 9, 0, 0, TimeSpan.Zero));
    private readonly FileSegmentStore _store;
    private readonly SegmentIndex _index;
    private readonly MediaCore _core;
    private readonly AppliedConfigurationFile _saved;
    private readonly PreviewStreams _previews;
    private readonly MediaControl _control;

    public LockedRangesTests()
    {
        string root = Path.Combine(_directory.Path, "recordings");
        _store = new FileSegmentStore(root);
        _index = SegmentIndex.OpenOrRebuild(Path.Combine(_directory.Path, SegmentIndex.FileName), _store, _time, out _, fill: false, verify: false);
        _core = new MediaCore(root, CoreConfiguration.Empty, _store, new RecordedLogFactory(_log), _time, static () => 0, new MediaCoreOptions { Sessions = Silent, Index = _index });
        _saved = new AppliedConfigurationFile(Path.Combine(_directory.Path, AppliedConfigurationFile.FileName), new SecretBox(new byte[32], SecretPurposes.AppliedConfiguration));
        _previews = new PreviewStreams(_core.Services, _time, _log);
        _control = new MediaControl(_core, _saved, _previews, static () => null, _log, _time, ServeStart.Clean);
        _core.Start();
        Assert.True(SpinWait.SpinUntil(() => _index.IsComplete, Soon), "the index was never reconciled");
    }

    public async ValueTask DisposeAsync()
    {
        await _previews.DisposeAsync();
        await _core.DisposeAsync();
        _index.Dispose();
        _directory.Dispose();
    }

    /// <summary>A camera that connects and sends nothing.</summary>
    private static RtspSessionRunner Silent(RtspStreamOptions options, RtspStreamCallbacks callbacks) => async cancellation =>
    {
        callbacks.Tracks(new RtspStreamTracks(VideoCodec.H264, null));
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
        return new RtspSessionEnd(RtspEndReason.Canceled, 0, "never reached");
    };

    private static Wire.DesiredConfiguration Desired(long version, long? spaceLimitBytes = null, params Wire.LockedRange[] locked)
    {
        var desired = new Wire.DesiredConfiguration
        {
            Version = version,
            SegmentSeconds = 2,
            SpaceLimitPercent = 90,
            GlobalRetention = new Wire.RetentionSettings { TotalDays = 30 },
            Cameras =
            {
                new Wire.CameraSettings
                {
                    Id = "gate",
                    Retention = new Wire.RetentionSettings { TotalDays = 30 },
                    Streams = { new Wire.StreamSettings { Role = Wire.StreamRole.Main, Address = "rtsp://192.0.2.1/gate/main", SilenceSeconds = 20, Recorded = true } },
                },
            },
        };
        if (spaceLimitBytes is { } bytes)
        {
            desired.SpaceLimitBytes = bytes;
        }

        desired.LockedRanges.AddRange(locked);
        return desired;
    }

    private static Wire.LockedRange Lock(string camera, DateTimeOffset start, TimeSpan length) => new()
    {
        CameraId = camera,
        StartUnixMs = start.ToUnixTimeMilliseconds(),
        EndUnixMs = (start + length).ToUnixTimeMilliseconds(),
    };

    /// <summary>A closed segment of ten thousand bytes that began <paramref name="daysAgo"/> days ago, a minute long, on disk and in the index.</summary>
    private SegmentId Recorded(int daysAgo, StreamRole role = StreamRole.Main)
    {
        var id = new SegmentId("gate", role, DateTimeOffset.FromUnixTimeMilliseconds(_time.GetUtcNow().AddDays(-daysAgo).ToUnixTimeMilliseconds()));
        using (ISegmentWriter writer = _store.Begin(id, new byte[10 * U]))
        {
            writer.Complete();
        }

        _index.Opened(id, 10 * U);
        _index.Grown(id, 10 * U, 60 * MediaTime.ClockRate, new KeyframeEntry(0, 1));
        _index.Closed(id);
        return id;
    }

    /// <summary>The executor as the host composes it, over this core.</summary>
    private RetentionExecutor ComposedExecutor()
    {
        var services = new ServiceCollection();
        services.AddSingleton(_core);
        services.AddSingleton(_store);
        services.AddSingleton(_index);
        services.AddSingleton<TimeProvider>(_time);
        services.AddSingleton<ILoggerFactory>(new RecordedLogFactory(_log));
        services.AddSingleton(new RetentionExecutorOptions { MinReserveBytes = 0, ReserveShare = 0 });
        services.AddSingleton<Func<string, VolumeFigures?>>(static _ => new VolumeFigures(100_000 * U, 50_000 * U));
        return MediaComposition.Retention(services.BuildServiceProvider());
    }

    private IEnumerable<SegmentId> OnDisk => _store.List().Select(segment => segment.Id);

    [Fact]
    public async Task Locked_ranges_from_the_control_plane_reach_retention()
    {
        SegmentId oldest = Recorded(4);
        SegmentId[] newer = [Recorded(3), Recorded(2), Recorded(1)];
        Wire.LockedRange locked = Lock("gate", oldest.StartUtc.AddSeconds(-1), TimeSpan.FromSeconds(30));

        await _control.ApplyAsync(Desired(1, 25 * U, locked));
        RetentionReport report = await ComposedExecutor().RunOnceAsync(CancellationToken.None);

        Assert.True(report.Deleted >= 1, "the limit forces deletion");
        Assert.Contains(oldest, OnDisk);
        Assert.Contains(oldest, _index.AllClosed().Select(segment => segment.Id));
        Assert.Equal(newer.Length + 1 - report.Deleted, OnDisk.Count());
        Assert.Contains(newer[^1], OnDisk);
    }

    [Fact]
    public async Task Without_a_lock_the_same_pass_deletes_the_oldest_segment()
    {
        SegmentId oldest = Recorded(4);
        Recorded(3);
        Recorded(2);
        Recorded(1);

        await _control.ApplyAsync(Desired(1, 25 * U));
        await ComposedExecutor().RunOnceAsync(CancellationToken.None);

        Assert.DoesNotContain(oldest, OnDisk);
    }

    [Fact]
    public async Task A_lock_sent_later_applies_to_the_next_pass()
    {
        SegmentId oldest = Recorded(4);
        Recorded(3);
        Recorded(2);
        Recorded(1);
        RetentionExecutor executor = ComposedExecutor();
        await _control.ApplyAsync(Desired(1, 100 * U));
        await executor.RunOnceAsync(CancellationToken.None);
        Assert.Contains(oldest, OnDisk);

        await _control.ApplyAsync(Desired(2, 25 * U, Lock("gate", oldest.StartUtc, TimeSpan.FromSeconds(10))));
        await executor.RunOnceAsync(CancellationToken.None);

        Assert.Contains(oldest, OnDisk);
    }

    [Fact]
    public async Task A_change_of_locks_alone_restarts_no_stream()
    {
        DateTimeOffset start = _time.GetUtcNow().AddDays(-2);
        Wire.ApplyReply first = await _control.ApplyAsync(Desired(1, null, Lock("gate", start, TimeSpan.FromMinutes(1))));
        Wire.ApplyReply second = await _control.ApplyAsync(Desired(2, null, Lock("gate", start, TimeSpan.FromMinutes(1)), Lock("gate", start.AddHours(1), TimeSpan.FromMinutes(1))));

        Assert.Equal(1, first.StreamsStarted);
        Assert.Equal((2L, 0, 0, 0), (second.AppliedVersion, second.StreamsStarted, second.StreamsStopped, second.StreamsRestarted));
        Assert.Equal(2, _core.Configuration.Locked.Count);
    }

    [Fact]
    public async Task Locks_are_kept_across_a_restart_without_the_control_plane()
    {
        DateTimeOffset start = new(2026, 10, 12, 8, 30, 0, TimeSpan.Zero);
        await _control.ApplyAsync(Desired(3, null, Lock("gate", start, TimeSpan.FromMinutes(5))));

        CoreConfiguration saved = _saved.Load()!;
        await using var restarted = new MediaCore(Path.Combine(_directory.Path, "recordings"), saved, _store, new RecordedLogFactory(_log), _time, static () => 0, new MediaCoreOptions { Sessions = Silent });

        LockedRange kept = Assert.Single(restarted.Configuration.Locked);
        Assert.Equal(new LockedRange("gate", start, start.AddMinutes(5).AddMilliseconds(-1)), kept);
    }

    [Fact]
    public async Task More_than_ten_thousand_locked_ranges_are_refused_whole()
    {
        await _control.ApplyAsync(Desired(1));
        DateTimeOffset start = _time.GetUtcNow().AddDays(-2);
        Wire.LockedRange[] tooMany = [.. Enumerable.Range(0, 10_001).Select(i => Lock("gate", start.AddMinutes(i), TimeSpan.FromSeconds(30)))];

        await Assert.ThrowsAsync<ArgumentException>(() => _control.ApplyAsync(Desired(2, null, tooMany)));

        Assert.Equal(1, _core.Configuration.Version);
        Assert.Empty(_core.Configuration.Locked);
        Wire.ApplyReply exactly = await _control.ApplyAsync(Desired(3, null, tooMany[..10_000]));
        Assert.Equal(3, exactly.AppliedVersion);
        Assert.Equal(10_000, _core.Configuration.Locked.Count);
    }

    [Fact]
    public async Task A_locked_range_that_ends_before_it_starts_is_refused_whole()
    {
        await _control.ApplyAsync(Desired(1));
        DateTimeOffset start = _time.GetUtcNow().AddDays(-2);

        await Assert.ThrowsAsync<ArgumentException>(() => _control.ApplyAsync(Desired(2, null, Lock("gate", start, TimeSpan.FromSeconds(-5)))));
        await Assert.ThrowsAsync<ArgumentException>(() => _control.ApplyAsync(Desired(2, null, Lock("gate", start, TimeSpan.Zero))));

        Assert.Equal(1, _core.Configuration.Version);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Gate")]
    [InlineData("../escape")]
    [InlineData("gate/main")]
    public async Task A_locked_range_with_a_camera_id_that_is_not_canonical_is_refused_whole(string camera)
    {
        await _control.ApplyAsync(Desired(1));

        await Assert.ThrowsAsync<ArgumentException>(() => _control.ApplyAsync(Desired(2, null, Lock(camera, _time.GetUtcNow().AddDays(-2), TimeSpan.FromSeconds(30)))));

        Assert.Equal(1, _core.Configuration.Version);
    }

    [Fact]
    public async Task A_lock_over_everything_that_could_be_deleted_deletes_nothing_raises_the_alert_and_ends_the_pass()
    {
        SegmentId[] all = [Recorded(4), Recorded(3), Recorded(2), Recorded(1)];
        Wire.LockedRange[] everything = [.. all.Select(id => Lock("gate", id.StartUtc, TimeSpan.FromSeconds(60)))];

        await _control.ApplyAsync(Desired(1, 15 * U, everything));
        RetentionReport report = await ComposedExecutor().RunOnceAsync(CancellationToken.None).WaitAsync(Soon);

        Assert.Equal(0, report.Deleted);
        Assert.Equal(all, OnDisk.OrderBy(id => id.StartUtc));
        Assert.Contains(report.Alerts, alert => alert.Kind == RetentionAlertKind.LockedExceedsLimit);
    }

    /// <summary>The segment is a minute long; a range is given as seconds from its start. The wire's end is exclusive.</summary>
    [Theory]
    [InlineData(-30, 10, true)]
    [InlineData(50, 90, true)]
    [InlineData(-30, 0, false)]
    [InlineData(-30, 1, true)]
    [InlineData(60, 90, false)]
    [InlineData(59, 90, true)]
    public async Task A_lock_that_overlaps_a_segment_at_either_end_protects_it_and_one_that_only_touches_does_not(int fromSeconds, int toSeconds, bool protects)
    {
        SegmentId oldest = Recorded(4);
        Recorded(3);
        Recorded(2);
        Recorded(1);
        Wire.LockedRange range = Lock("gate", oldest.StartUtc.AddSeconds(fromSeconds), TimeSpan.FromSeconds(toSeconds - fromSeconds));

        await _control.ApplyAsync(Desired(1, 25 * U, range));
        await ComposedExecutor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(protects, OnDisk.Contains(oldest));
    }

    [Fact]
    public async Task A_lock_keeps_both_streams_of_the_camera()
    {
        SegmentId main = Recorded(4, StreamRole.Main);
        SegmentId sub = Recorded(4, StreamRole.Sub);
        Recorded(3);
        Recorded(2);
        Recorded(1);

        await _control.ApplyAsync(Desired(1, 25 * U, Lock("gate", main.StartUtc, TimeSpan.FromSeconds(30))));
        RetentionReport report = await ComposedExecutor().RunOnceAsync(CancellationToken.None);

        Assert.True(report.Deleted >= 1);
        Assert.Contains(main, OnDisk);
        Assert.Contains(sub, OnDisk);
    }

    [Theory]
    [InlineData(Wire.CameraSharing.EqualTime)]
    [InlineData(Wire.CameraSharing.EqualSpace)]
    public async Task A_lock_holds_under_the_space_strategy_too(Wire.CameraSharing sharing)
    {
        SegmentId oldest = Recorded(4);
        Recorded(3);
        Recorded(2);
        Recorded(1);
        Wire.DesiredConfiguration desired = Desired(1, 25 * U, Lock("gate", oldest.StartUtc, TimeSpan.FromSeconds(30)));
        desired.RetentionStrategy = Wire.RetentionStrategy.Space;
        desired.CameraSharing = sharing;

        await _control.ApplyAsync(desired);
        RetentionReport report = await ComposedExecutor().RunOnceAsync(CancellationToken.None);

        Assert.True(report.Deleted >= 1, "the limit forces deletion");
        Assert.Contains(oldest, OnDisk);
    }

    [Fact]
    public void Ten_thousand_locks_are_judged_as_the_linear_scan_would_and_without_allocating_per_segment()
    {
        var random = new Random(5);
        DateTimeOffset origin = new(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
        var locks = new List<LockedRange>();
        for (int i = 0; i < 10_000; i++)
        {
            DateTimeOffset start = origin.AddSeconds(random.Next(0, 3_000_000));
            locks.Add(new LockedRange(i % 3 == 0 ? "yard" : "gate", start, start.AddSeconds(random.Next(0, 600))));
        }

        var segments = new List<IndexedSegment>();
        for (int i = 0; i < 5_000; i++)
        {
            segments.Add(new IndexedSegment(new SegmentId(i % 2 == 0 ? "gate" : "yard", StreamRole.Main, origin.AddSeconds(random.Next(0, 3_000_000))), 60 * MediaTime.ClockRate, 10, false));
        }

        var index = new RetentionExecutor.MarkIndex(new RetentionMarks([], locks));
        var results = new RetentionExecutor.Mark[segments.Count];
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < segments.Count; i++)
        {
            results[i] = index.Classify(segments[i]);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 4_096, $"{allocated} bytes were allocated to judge {segments.Count} segments");
        for (int i = 0; i < segments.Count; i++)
        {
            IndexedSegment segment = segments[i];
            DateTimeOffset end = segment.Id.StartUtc.AddTicks(segment.DurationTicks * 1000 / 9);
            bool linear = locks.Exists(range => range.CameraId == segment.Id.CameraId && range.StartUtc < end && segment.Id.StartUtc <= range.EndUtc);
            Assert.Equal(linear ? RetentionExecutor.Mark.Locked : RetentionExecutor.Mark.None, results[i]);
        }
    }

    [Fact]
    public async Task A_locked_range_with_a_time_that_is_no_time_is_refused_whole()
    {
        await _control.ApplyAsync(Desired(1));
        var absurd = new Wire.LockedRange { CameraId = "gate", StartUnixMs = long.MinValue, EndUnixMs = long.MaxValue };

        await Assert.ThrowsAsync<ArgumentException>(() => _control.ApplyAsync(Desired(2, null, absurd)));

        Assert.Equal(1, _core.Configuration.Version);
    }
}
