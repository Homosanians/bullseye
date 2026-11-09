using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// The Events only recording mode in the executor: regular footage of such a camera goes once it is older than the hold window, footage a
/// kept event's range overlaps stays, and nothing is cut at the hold while the event footage the control plane keeps is not known.
/// </summary>
public sealed partial class RetentionExecutorTests
{
    private static readonly TimeSpan HoldWindow = TimeSpan.FromMinutes(10);

    /// <summary>Events only since long before any footage of these tests.</summary>
    private static readonly CameraRetention EventsOnlyRetention = CoreConfiguration.DefaultRetention with { EventsOnlyHold = HoldWindow, EventsOnlySince = DateTimeOffset.UnixEpoch };

    private static CoreCamera RecordingCamera(string id, CameraRetention retention) =>
        new(id, null, null, [new CoreStream(StreamRole.Main, new Uri("rtsp://192.0.2.1/main"), TimeSpan.FromSeconds(20), true), new CoreStream(StreamRole.Sub, new Uri("rtsp://192.0.2.1/sub"), TimeSpan.FromSeconds(20), true)], retention);

    private static RecordedEvent Kept(SegmentId segment) =>
        new(segment.CameraId, segment.StartUtc.AddSeconds(5), segment.StartUtc.AddSeconds(6), Counted: true, TimeSpan.Zero, TimeSpan.Zero);

    private SegmentId RecordedMinutesAgo(double minutes, string camera = "gate", StreamRole stream = StreamRole.Sub) =>
        Recorded(minutes / (24 * 60), units: 1, camera, stream);

    [Fact]
    public async Task An_events_only_camera_loses_its_regular_footage_past_the_hold_window_and_keeps_its_event_footage()
    {
        // The gate records Events only, by its own override; the yard records Always.
        _configuration = _configuration with { Cameras = [RecordingCamera("gate", EventsOnlyRetention), RecordingCamera("yard", CoreConfiguration.DefaultRetention)] };
        SegmentId regular = RecordedMinutesAgo(120);
        SegmentId evented = RecordedMinutesAgo(60, stream: StreamRole.Main);
        SegmentId young = RecordedMinutesAgo(5);
        SegmentId always = RecordedMinutesAgo(120, camera: "yard");
        _marks = new RetentionMarks([Kept(evented)], []);

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(1, report.Deleted);
        Assert.DoesNotContain(regular, OnDisk);
        Assert.DoesNotContain(regular, Rows);
        Assert.Equal(new HashSet<SegmentId> { evented, young, always }, OnDisk.ToHashSet());
    }

    [Fact]
    public async Task A_camera_switched_to_events_only_keeps_its_seven_days_of_regular_footage_and_only_new_footage_is_cut()
    {
        // The camera switched now; footage recorded since, and past the hold window by the next passes, goes.
        _configuration = _configuration with { Cameras = [RecordingCamera("gate", EventsOnlyRetention with { EventsOnlySince = Now })] };
        SegmentId[] week = [.. Enumerable.Range(0, 14).Select(i => Recorded(daysAgo: 7 - (i * 0.5), units: 1))];
        SegmentId straddling = RecordedMinutesAgo(0.5);
        SegmentId recordedSince = RecordedMinutesAgo(-1);
        SegmentId newest = RecordedMinutesAgo(-25);
        RetentionExecutor executor = Executor();

        RetentionReport first = await executor.RunOnceAsync(CancellationToken.None);
        _time.Advance(TimeSpan.FromMinutes(30));
        RetentionReport second = await executor.RunOnceAsync(CancellationToken.None);

        Assert.Equal((0, 1), (first.Deleted, second.Deleted));
        Assert.DoesNotContain(recordedSince, OnDisk);
        Assert.Equal(new HashSet<SegmentId>([.. week, straddling, newest]), OnDisk.ToHashSet());
    }

    [Fact]
    public async Task A_camera_removed_while_the_global_retention_holds_loses_nothing_early()
    {
        // Its kept events are no longer sent: a hold would cut its event footage too. Its footage ages by its days, as any removed camera's.
        _configuration = _configuration with { GlobalRetention = EventsOnlyRetention, Cameras = [RecordingCamera("yard", CoreConfiguration.DefaultRetention)] };
        SegmentId regular = RecordedMinutesAgo(120);
        SegmentId evented = RecordedMinutesAgo(60);
        SegmentId past = Recorded(daysAgo: 31);

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(1, report.Deleted);
        Assert.Equal(new HashSet<SegmentId> { regular, evented }, OnDisk.ToHashSet());
        Assert.DoesNotContain(past, OnDisk);
    }

    [Fact]
    public async Task A_late_event_within_the_hold_window_keeps_its_footage()
    {
        _configuration = _configuration with { Cameras = [RecordingCamera("gate", EventsOnlyRetention)] };
        SegmentId segment = RecordedMinutesAgo(8);
        RetentionExecutor executor = Executor();

        RetentionReport first = await executor.RunOnceAsync(CancellationToken.None);

        // Server analysis keeps an event in it two minutes later, before the hold has passed; the next passes keep it.
        _time.Advance(TimeSpan.FromMinutes(1));
        _marks = new RetentionMarks([Kept(segment)], []);
        _time.Advance(TimeSpan.FromMinutes(10));
        RetentionReport second = await executor.RunOnceAsync(CancellationToken.None);

        Assert.Equal((0, 0), (first.Deleted, second.Deleted));
        Assert.Equal([segment], OnDisk);
    }

    [Fact]
    public async Task Nothing_is_cut_at_the_hold_window_while_the_kept_events_are_not_known()
    {
        _configuration = _configuration with { Cameras = [RecordingCamera("gate", EventsOnlyRetention)] };
        SegmentId held = RecordedMinutesAgo(120);
        SegmentId past = Recorded(daysAgo: 31);
        _marks = new RetentionMarks([], []) { EventsKnown = false };

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        // Footage past its days still goes; the hold waits for the set.
        Assert.Equal(1, report.Deleted);
        Assert.Equal([held], OnDisk);
    }

    [Fact]
    public async Task Switching_an_events_only_camera_back_to_always_deletes_only_what_was_already_due()
    {
        _configuration = _configuration with { Cameras = [RecordingCamera("gate", EventsOnlyRetention)] };
        SegmentId held = RecordedMinutesAgo(120);
        SegmentId past = Recorded(daysAgo: 31);

        _configuration = _configuration with { Cameras = [RecordingCamera("gate", CoreConfiguration.DefaultRetention)] };
        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(1, report.Deleted);
        Assert.DoesNotContain(past, OnDisk);
        Assert.Equal([held], OnDisk);
    }
}
