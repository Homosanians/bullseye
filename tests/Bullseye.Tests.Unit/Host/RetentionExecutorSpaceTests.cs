using System.Diagnostics.Metrics;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Retention;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Mp4;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// The retention executor under the space strategy, against a real index and a store in memory.
/// Footage is in segments of ten minutes, so a day is 144 of them; sizes are in units of a thousand bytes.
/// </summary>
public sealed class RetentionExecutorSpaceTests : IDisposable
{
    private const long U = 1_000;
    private static readonly DateTimeOffset Now = new(2026, 10, 13, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Ten = TimeSpan.FromMinutes(10);

    private readonly TempDirectory _directory = new();
    private readonly FaultInjectingSegmentStore _store = new();
    private readonly ManualTimeProvider _time = new(Now);
    private readonly RecordedLog _log = new();
    private readonly Meter _meter = new("Bullseye.Media");
    private SegmentIndex _index;
    private CoreConfiguration _configuration;
    private readonly VolumeFigures? _volume = new(1_000_000 * U, 900_000 * U);
    private RetentionMarks _marks = RetentionMarks.None;

    public RetentionExecutorSpaceTests()
    {
        _index = SegmentIndex.OpenOrRebuild(IndexPath, _store.Inner, _time, out _);
        _configuration = CoreConfiguration.Empty with
        {
            Version = 1,
            SpaceLimitBytes = 1_000 * U,
            RetentionStrategy = RetentionStrategy.Space,
            GlobalRetention = SpaceSplit,
            Cameras = [Camera("gate"), Camera("yard")],
        };
    }

    /// <summary>The retention these tests pin: figures which are those of the split by space.</summary>
    private static readonly CameraRetention SpaceSplit = CoreConfiguration.DefaultRetention with { QualitySplit = QualitySplit.Space };

    private string IndexPath => Path.Combine(_directory.Path, SegmentIndex.FileName);

    public void Dispose()
    {
        _meter.Dispose();
        _index.Dispose();
        _directory.Dispose();
    }

    private static CoreCamera Camera(string id, bool recorded = true, CameraRetention? retention = null) =>
        new(id, null, null, [new CoreStream(StreamRole.Main, new Uri("rtsp://192.0.2.1/main"), TimeSpan.FromSeconds(20), recorded), new CoreStream(StreamRole.Sub, new Uri("rtsp://192.0.2.1/sub"), TimeSpan.FromSeconds(20), recorded)], retention ?? SpaceSplit);

    private RetentionExecutor Executor() => new(
        _index,
        _store,
        work =>
        {
            work();
            return true;
        },
        () => _configuration,
        () => _volume,
        _time,
        _log,
        new RetentionExecutorOptions { MinReserveBytes = 0, ReserveShare = 0 },
        () => 0,
        () => _marks,
        _meter);

    /// <summary>Unbroken footage of one stream: <paramref name="days"/> of ten-minute segments of <paramref name="units"/> each, the newest ending now.</summary>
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

    private long Bytes(string camera, StreamRole stream) => _index.AllClosed().Where(s => s.Id.CameraId == camera && s.Id.Stream == stream).Sum(s => s.SizeBytes);

    private IEnumerable<SegmentId> Remaining(string camera, StreamRole stream) => _index.AllClosed().Where(s => s.Id.CameraId == camera && s.Id.Stream == stream).Select(s => s.Id).OrderBy(id => id.StartUtc);

    [Fact]
    public async Task A_stream_over_its_budget_gives_up_its_oldest_footage_on_disk_and_in_the_index_when_the_limit_is_passed()
    {
        // A camera writes 7 200 units a day to its main stream and 720 to its sub stream; four days of it is 31 680 units.
        SegmentId[] main = Record("gate", StreamRole.Main, 4, 50);
        SegmentId[] sub = Record("gate", StreamRole.Sub, 4, 5);
        _configuration = _configuration with { SpaceLimitBytes = 20_000 * U, Cameras = [Camera("gate")] };

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        // The sub stream holds 2 880 units of its 14 000: it keeps everything. The main stream holds 28 800 of its 6 000 and gives up.
        Assert.Equal(sub, Remaining("gate", StreamRole.Sub));
        Assert.True(_index.Totals().ClosedBytes <= 20_000 * U);
        Assert.Equal(main.Skip(main.Length - Remaining("gate", StreamRole.Main).Count()), Remaining("gate", StreamRole.Main));
        Assert.Equal(report.Deleted, main.Length - Remaining("gate", StreamRole.Main).Count());
        Assert.Equal(RetentionStrategy.Space, report.Strategy);
        Assert.All(_store.Inner.Segments.Select(s => s.Id), id => Assert.Contains(id, _index.AllClosed().Select(s => s.Id)));
    }

    [Fact]
    public async Task Nothing_goes_while_what_is_kept_fits_the_limit_even_when_a_stream_holds_more_than_its_budget()
    {
        Record("gate", StreamRole.Main, 4, 50);
        Record("gate", StreamRole.Sub, 4, 5);
        _configuration = _configuration with { SpaceLimitBytes = 40_000 * U, Cameras = [Camera("gate")] };

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, report.Deleted);
        StreamBudget main = report.Streams.Single(budget => budget.Stream == StreamRole.Main);
        Assert.True(main.UsedBytes > main.BudgetBytes);
    }

    [Fact]
    public async Task The_days_of_the_fixed_strategy_are_not_applied_under_the_automatic_one()
    {
        // Sixty days old, with thirty asked for under days: under space only the disk and the cap decide.
        Record("gate", StreamRole.Main, 1, 5, startDaysAgo: 59);
        Record("gate", StreamRole.Main, 1, 5);
        _configuration = _configuration with { SpaceLimitBytes = 100_000 * U, Cameras = [Camera("gate")] };

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, report.Deleted);
        Assert.Equal(288, _index.Totals().Segments);
    }

    [Fact]
    public async Task Footage_older_than_the_cap_goes_whatever_the_space_and_the_rest_stays()
    {
        Record("gate", StreamRole.Main, 1, 5, startDaysAgo: 19);
        SegmentId[] young = Record("gate", StreamRole.Main, 1, 5);
        CameraRetention capped = SpaceSplit with { MaxDays = 10 };
        _configuration = _configuration with { SpaceLimitBytes = 100_000 * U, GlobalRetention = capped, Cameras = [Camera("gate", retention: capped)] };

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(144, report.Deleted);
        Assert.Equal(young, Remaining("gate", StreamRole.Main));
        Assert.Equal(young.Select(id => id), _store.Inner.Segments.Select(s => s.Id).OrderBy(id => id.StartUtc));
    }

    [Fact]
    public async Task A_removed_camera_gives_up_its_oldest_footage_first_and_the_camera_that_records_keeps_its_own()
    {
        // The yard was deleted from the box; its footage is older than the gate's.
        SegmentId[] yard = [.. Record("yard", StreamRole.Main, 2, 20, startDaysAgo: 3), .. Record("yard", StreamRole.Sub, 2, 2, startDaysAgo: 3)];
        SegmentId[] gate = [.. Record("gate", StreamRole.Main, 3, 50), .. Record("gate", StreamRole.Sub, 3, 5)];
        long limit = _index.Totals().ClosedBytes - 5_000 * U;
        _configuration = _configuration with { SpaceLimitBytes = limit, Cameras = [Camera("gate")] };

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.True(report.Deleted > 0);
        Assert.Equal(gate.Length, _index.AllClosed().Count(segment => segment.Id.CameraId == "gate"));
        Assert.InRange(_index.AllClosed().Count(segment => segment.Id.CameraId == "yard"), 1, yard.Length - 1);
        Assert.True(_index.Totals().ClosedBytes <= limit);
    }

    [Fact]
    public async Task A_camera_that_is_switched_off_keeps_its_footage_while_the_camera_that_records_gives_up_its_own()
    {
        SegmentId[] off = [.. Record("yard", StreamRole.Main, 2, 20), .. Record("yard", StreamRole.Sub, 2, 2)];
        Record("gate", StreamRole.Main, 3, 50);
        Record("gate", StreamRole.Sub, 3, 5);
        long limit = _index.Totals().ClosedBytes - 5_000 * U;
        _configuration = _configuration with { SpaceLimitBytes = limit, Cameras = [Camera("gate"), Camera("yard", recorded: false)] };

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.True(report.Deleted > 0);
        Assert.Equal(off.Length, _index.AllClosed().Count(segment => segment.Id.CameraId == "yard"));
        Assert.True(_index.Totals().ClosedBytes <= limit);
    }

    [Fact]
    public async Task An_events_only_camera_right_after_a_start_before_its_events_are_known_is_measured_per_calendar_day()
    {
        // The porch is in Events only: an hour it holds for and a ten-minute clip every six hours. Until the kept events arrive after a start
        // the executor turns its hold off; its rate is still its bytes over the calendar days, not over the hours its clips cover.
        CameraRetention eventsOnly = SpaceSplit with { EventsOnlyHold = TimeSpan.FromHours(1), EventsOnlySince = Now - TimeSpan.FromDays(30) };
        Record("porch", StreamRole.Main, 1.0 / 24, 1);
        for (int i = 1; i <= 39; i++)
        {
            Record("porch", StreamRole.Main, 10.0 / (24 * 60), 1, startDaysAgo: i * 0.25);
        }

        Record("gate", StreamRole.Main, 10, 1);
        _marks = new RetentionMarks([], []) { EventsKnown = false };
        _configuration = _configuration with { SpaceLimitBytes = 1_000_000 * U, Cameras = [Camera("gate"), Camera("porch", retention: eventsOnly)] };

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        IndexedSegment[] window = [.. _index.AllClosed().Where(s => s.Id.CameraId == "porch" && s.Id.StartUtc > Now - TimeSpan.FromDays(7))];
        double perDay = window.Sum(s => s.SizeBytes) / (Now - window.Min(s => s.Id.StartUtc)).TotalDays;
        Assert.Equal(perDay, report.Streams.Single(b => b.CameraId == "porch" && b.Stream == StreamRole.Main).BytesPerDay!.Value, perDay * 0.02);
    }

    [Fact]
    public async Task A_week_of_rows_is_added_up_only_when_the_held_rates_are_measured_again_once_an_hour()
    {
        // The rates are held for an hour (measured over a week), so a pass a minute must not add up a week of rows of
        // every stream: the first pass measures the four streams, the passes within the hour none, the first pass after it all four.
        Record("gate", StreamRole.Main, 2, 1);
        Record("gate", StreamRole.Sub, 2, 1);
        Record("yard", StreamRole.Main, 2, 1);
        Record("yard", StreamRole.Sub, 2, 1);
        _configuration = _configuration with { SpaceLimitBytes = 1_000_000 * U };
        RetentionExecutor executor = Executor();

        int before = _index.StreamWindowReads;
        await executor.RunOnceAsync(CancellationToken.None);
        int first = _index.StreamWindowReads - before;
        _time.Advance(TimeSpan.FromMinutes(1));
        await executor.RunOnceAsync(CancellationToken.None);
        _time.Advance(TimeSpan.FromMinutes(30));
        await executor.RunOnceAsync(CancellationToken.None);
        int within = _index.StreamWindowReads - before - first;
        _time.Advance(TimeSpan.FromMinutes(30));
        await executor.RunOnceAsync(CancellationToken.None);
        int after = _index.StreamWindowReads - before - first - within;

        Assert.Equal(4, first);
        Assert.Equal(0, within);
        Assert.Equal(4, after);
    }

    [Fact]
    public async Task When_the_newest_hour_of_a_sub_stream_holds_the_disk_the_main_stream_gives_up_the_rest_even_within_its_budget()
    {
        // The sub stream is 50 minutes old, so all of it is kept; it holds 7 500 of a limit of 10 000. The main stream is within
        // its budget of ninety percent, and still must give up 4 700 units for the limit to hold: the last resort, main before sub.
        CameraRetention ninety = SpaceSplit with { HighQualityShare = 90 };
        SegmentId[] main = Record("gate", StreamRole.Main, 1, 50);
        Record("gate", StreamRole.Sub, 50.0 / (24 * 60), 1_500);
        _configuration = _configuration with { SpaceLimitBytes = 10_000 * U, GlobalRetention = ninety, Cameras = [Camera("gate", retention: ninety)] };

        int readsBefore = _index.StreamUsageReads;

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(5, Remaining("gate", StreamRole.Sub).Count());
        Assert.True(_index.Totals().ClosedBytes <= 10_000 * U, $"{_index.Totals().ClosedBytes} kept; {report.Deleted} deleted in {report.Rounds} rounds");
        Assert.Equal(main.Skip(main.Length - Remaining("gate", StreamRole.Main).Count()), Remaining("gate", StreamRole.Main));

        // Several rounds, one read of the streams: what each round deletes is taken off in memory.
        Assert.True(report.Rounds >= 2, $"{report.Rounds} rounds");
        Assert.Equal(1, _index.StreamUsageReads - readsBefore);
        Assert.Equal(_index.Totals().ClosedBytes, report.Streams.Sum(stream => stream.UsedBytes));
        Assert.Equal(Remaining("gate", StreamRole.Main).First().StartUtc, report.Streams.Single(stream => stream.Stream == StreamRole.Main).OldestUtc);
    }

    [Fact]
    public async Task The_last_resort_takes_the_main_stream_of_a_switched_off_camera_before_its_older_sub_footage()
    {
        // The yard is switched off and holds 31 680 units against a limit of 20 000: the gate is squeezed to what must stay, and
        // still 11 000 must go. Main before sub, whatever the age: the yard's sub footage is older, and stays.
        Record("gate", StreamRole.Main, 0.1, 50);
        Record("gate", StreamRole.Sub, 0.1, 5);
        SegmentId[] yardMain = Record("yard", StreamRole.Main, 2, 100);
        SegmentId[] yardSub = Record("yard", StreamRole.Sub, 2, 10, startDaysAgo: 3);
        _configuration = _configuration with { SpaceLimitBytes = 20_000 * U, Cameras = [Camera("gate"), Camera("yard", recorded: false)] };

        await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(yardSub, Remaining("yard", StreamRole.Sub));
        Assert.True(Remaining("yard", StreamRole.Main).Count() < yardMain.Length);
        Assert.True(_index.Totals().ClosedBytes <= 20_000 * U + (200 * U), $"{_index.Totals().ClosedBytes} kept");
    }

    [Fact]
    public async Task Nothing_is_deleted_for_space_while_the_index_does_not_account_for_everything()
    {
        Record("gate", StreamRole.Main, 4, 50);
        _configuration = _configuration with { SpaceLimitBytes = 1_000 * U, Cameras = [Camera("gate")] };
        _index.Dispose();
        _index = SegmentIndex.OpenOrRebuild(IndexPath, _store.Inner, _time, out _, fill: false);

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.False(_index.IsComplete);
        Assert.Equal(0, report.Deleted);
        Assert.True(report.SpaceSkipped);
    }

    [Fact]
    public async Task The_report_gives_every_stream_its_budget_its_estimate_and_its_oldest_footage()
    {
        Record("gate", StreamRole.Main, 2, 50);
        Record("gate", StreamRole.Sub, 2, 5);
        _configuration = _configuration with { SpaceLimitBytes = 100_000 * U, Cameras = [Camera("gate")] };

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal([StreamRole.Main, StreamRole.Sub], report.Streams.Select(budget => budget.Stream));
        StreamBudget main = report.Streams[0];
        Assert.Equal(30_000 * U, main.BudgetBytes);
        Assert.Equal(7_200 * U, main.BytesPerDay!.Value, 1.0);
        Assert.Equal(30_000.0 / 7_200, main.EstimatedDays!.Value, 3);
        Assert.Equal(_index.Extent("gate").Single(extent => extent.Stream == StreamRole.Main).Oldest, main.OldestUtc);
    }

    [Fact]
    public async Task Short_history_is_said_under_a_day_and_stays_said_until_the_history_passes_a_day_and_a_half()
    {
        // The sub stream writes 720 units a day, and gets 70 percent of the camera's space.
        Record("gate", StreamRole.Main, 2, 50);
        Record("gate", StreamRole.Sub, 2, 5);
        using RetentionExecutor executor = Executor();

        async Task<IReadOnlyList<string>> PassAtAsync(long limitUnits)
        {
            _configuration = _configuration with { SpaceLimitBytes = limitUnits * U, Cameras = [Camera("gate")] };
            return (await executor.RunOnceAsync(CancellationToken.None)).ShortHistoryCameras;
        }

        // 0.7 × 70 000 / 720: some 68 days.
        Assert.Empty(await PassAtAsync(70_000));

        // 0.7 × 900 / 720: three quarters of a day.
        Assert.Equal(["gate"], await PassAtAsync(900));

        // 0.7 × 1 400 / 720: a day and a third, above the day and below the day and a half: still said.
        Assert.Equal(["gate"], await PassAtAsync(1_400));

        // 0.7 × 1 700 / 720: a day and two thirds.
        Assert.Empty(await PassAtAsync(1_700));

        // And below a day and a half it is not said again until it falls under a day.
        Assert.Empty(await PassAtAsync(1_400));
    }

    [Fact]
    public async Task The_fixed_days_strategy_reports_the_streams_rates_but_no_budgets_and_no_short_history()
    {
        // Changed on purpose: fixed days reported no figures at all; the settings page now needs the rates to show
        // what event footage costs under either strategy.
        SegmentId[] main = Record("gate", StreamRole.Main, 2, 50);
        _marks = new RetentionMarks([new RecordedEvent("gate", main[^36].StartUtc, main[^1].StartUtc + Ten, Counted: true, TimeSpan.Zero, TimeSpan.Zero)], []);
        _configuration = _configuration with { RetentionStrategy = RetentionStrategy.Days, SpaceLimitBytes = 100_000 * U, Cameras = [Camera("gate")] };

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(RetentionStrategy.Days, report.Strategy);
        StreamBudget stream = Assert.Single(report.Streams);
        Assert.Equal(("gate", StreamRole.Main, 0L, main.Length * 50 * U), (stream.CameraId, stream.Stream, stream.BudgetBytes, stream.UsedBytes));
        Assert.Null(stream.EstimatedDays);
        Assert.Equal(144 * 50 * U, stream.BytesPerDay!.Value, 50.0 * U);

        // Two days of footage, six hours of it event footage: an eighth of the rate, measured over all of the footage and not its last day.
        Assert.Equal(stream.BytesPerDay.Value / 8, stream.EventBytesPerDay!.Value, stream.BytesPerDay.Value / 100);
        Assert.Empty(report.ShortHistoryCameras);
    }

    [Fact]
    public async Task A_share_outside_ten_to_ninety_deletes_nothing_and_says_the_policy_is_invalid()
    {
        Record("gate", StreamRole.Main, 4, 50);
        CameraRetention broken = SpaceSplit with { HighQualityShare = 5 };
        _configuration = _configuration with { SpaceLimitBytes = 1_000 * U, GlobalRetention = broken, Cameras = [Camera("gate", retention: broken)] };

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, report.Deleted);
        Assert.Contains(report.Alerts, alert => alert is { Kind: RetentionAlertKind.PolicyInvalid, Field: "retention.high_quality_share" });
    }

    [Theory]
    [InlineData(EventFootageMode.Off)]
    [InlineData(EventFootageMode.Days)]
    [InlineData(EventFootageMode.Share)]
    public async Task Protected_main_event_footage_goes_last_of_its_stream_and_no_sub_footage_goes_for_it(EventFootageMode mode)
    {
        // Each camera gets half the limit, 10 000 units, nine tenths of it for main. The gate: a day of main event footage (7 200 units),
        // then half a day of regular main (3 600), and four days of sub (576). The yard: a locked sub segment over its budget. Off, the
        // event footage is the oldest and goes first; kept for seven days, or within 90 % of the main budget, the regular main goes instead.
        CameraRetention retention = SpaceSplit with { HighQualityShare = 90, EventMode = mode, EventHighQualityDays = 7, EventLowQualityDays = 7, EventSpacePercent = 90 };
        SegmentId[] events = Record("gate", StreamRole.Main, 1, 50, startDaysAgo: 0.5);
        SegmentId[] regular = Record("gate", StreamRole.Main, 0.5, 50);
        SegmentId[] gateSub = Record("gate", StreamRole.Sub, 4, 1);
        SegmentId[] yardLocked = Record("yard", StreamRole.Sub, 10.0 / (24 * 60), 11_000);
        _marks = new RetentionMarks(
            [new RecordedEvent("gate", events[0].StartUtc, events[^1].StartUtc + Ten, Counted: true, TimeSpan.Zero, TimeSpan.Zero)],
            [new LockedRange("yard", yardLocked[0].StartUtc, yardLocked[0].StartUtc.AddSeconds(1))]);
        _configuration = _configuration with
        {
            SpaceLimitBytes = 20_000 * U,
            GlobalRetention = retention,
            CameraSharing = CameraSharing.EqualSpace,
            Cameras = [Camera("gate", retention: retention), Camera("yard", retention: retention)],
        };

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.True(_index.Totals().ClosedBytes <= 20_000 * U, $"{_index.Totals().ClosedBytes / U} kept");
        Assert.Equal(gateSub, Remaining("gate", StreamRole.Sub));
        Assert.Equal(yardLocked, Remaining("yard", StreamRole.Sub));
        SegmentId[] main = [.. Remaining("gate", StreamRole.Main)];
        if (mode == EventFootageMode.Days)
        {
            Assert.Equal(events, main.Where(events.Contains));
            Assert.True(main.Count(regular.Contains) < regular.Length);
            Assert.DoesNotContain(report.Alerts, alert => alert.Kind == RetentionAlertKind.EventTargetNotMet);
        }
        else if (mode == EventFootageMode.Share)
        {
            // The share is 90 % of the main budget, which the reserve keeps under the limit: the newest event footage within it stays,
            // the oldest beyond it went first as regular footage, and regular footage went too.
            SegmentId[] left = [.. main.Where(events.Contains)];
            Assert.NotEmpty(left);
            Assert.Equal(events[^left.Length..], left);
            Assert.True(main.Count(regular.Contains) < regular.Length);
            Assert.DoesNotContain(report.Alerts, alert => alert.Kind == RetentionAlertKind.EventTargetNotMet);
        }
        else
        {
            Assert.True(main.Count(events.Contains) < events.Length);
            Assert.Equal(regular, main.Where(regular.Contains));
        }
    }

    [Fact]
    public async Task The_report_says_how_much_of_each_streams_rate_is_event_footage_whatever_the_mode()
    {
        SegmentId[] main = Record("gate", StreamRole.Main, 1, 50);
        Record("gate", StreamRole.Sub, 1, 5);
        _marks = new RetentionMarks([new RecordedEvent("gate", main[0].StartUtc, main[35].StartUtc + Ten, Counted: true, TimeSpan.Zero, TimeSpan.Zero)], []);
        _configuration = _configuration with { SpaceLimitBytes = 100_000 * U, Cameras = [Camera("gate")] };

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        // A quarter of the day's footage, in both streams, is an event's, with the mode off.
        Assert.All(report.Streams, budget => Assert.Equal(budget.BytesPerDay!.Value / 4, budget.EventBytesPerDay!.Value, budget.BytesPerDay.Value / 100));
        Assert.Equal(2, report.Streams.Count);
    }

    [Fact]
    public async Task The_report_gives_the_oldest_continuous_footage_apart_from_older_event_and_locked_footage()
    {
        // A locked hour twelve days old, an hour of events ten days old, and three days of continuous footage that begins with an event.
        SegmentId[] locked = Record("gate", StreamRole.Main, 1.0 / 24, 50, startDaysAgo: 12);
        SegmentId[] events = Record("gate", StreamRole.Main, 1.0 / 24, 50, startDaysAgo: 10);
        SegmentId[] continuous = Record("gate", StreamRole.Main, 3, 50);
        _marks = new RetentionMarks(
            [new RecordedEvent("gate", events[0].StartUtc, events[^1].StartUtc + Ten, Counted: true, TimeSpan.Zero, TimeSpan.Zero), new RecordedEvent("gate", continuous[0].StartUtc, continuous[2].StartUtc.AddMinutes(9), Counted: true, TimeSpan.Zero, TimeSpan.Zero)],
            [new LockedRange("gate", locked[0].StartUtc, locked[^1].StartUtc + Ten)]);
        _configuration = _configuration with { SpaceLimitBytes = 100_000 * U, Cameras = [Camera("gate", retention: SpaceSplit with { EventMode = EventFootageMode.Share })] };

        StreamBudget main = Of(await Executor().RunOnceAsync(CancellationToken.None), StreamRole.Main);

        Assert.Equal(locked[0].StartUtc, main.OldestUtc);
        Assert.Equal(continuous[3].StartUtc, main.ContinuousOldestUtc);
    }

    [Fact]
    public async Task A_stream_with_event_footage_only_reports_no_continuous_footage()
    {
        SegmentId[] main = Record("gate", StreamRole.Main, 1, 50);
        _marks = new RetentionMarks([new RecordedEvent("gate", main[0].StartUtc, main[^1].StartUtc + Ten, Counted: true, TimeSpan.Zero, TimeSpan.Zero)], []);
        _configuration = _configuration with { SpaceLimitBytes = 100_000 * U, Cameras = [Camera("gate", retention: SpaceSplit with { EventMode = EventFootageMode.Share })] };

        Assert.Null(Of(await Executor().RunOnceAsync(CancellationToken.None), StreamRole.Main).ContinuousOldestUtc);
    }

    [Fact]
    public async Task A_last_day_without_events_does_not_empty_the_event_rate_which_is_measured_over_the_week()
    {
        // Seven days of footage, a day of it events, none of them in the last two days.
        SegmentId[] main = Record("gate", StreamRole.Main, 7, 50);
        _marks = new RetentionMarks([new RecordedEvent("gate", main[^432].StartUtc, main[^289].StartUtc + Ten, Counted: true, TimeSpan.Zero, TimeSpan.Zero)], []);
        _configuration = _configuration with { SpaceLimitBytes = 100_000 * U, Cameras = [Camera("gate")] };

        StreamBudget budget = Of(await Executor().RunOnceAsync(CancellationToken.None), StreamRole.Main);

        Assert.Equal(144.0 * 50 * U / 7, budget.EventBytesPerDay!.Value, 50.0 * U);
    }

    [Fact]
    public async Task Continuous_footage_already_deleted_does_not_raise_the_event_rate()
    {
        // The last two days are whole; of the five before, only an hour of events a day is left.
        var events = new List<RecordedEvent>();
        for (int day = 2; day < 7; day++)
        {
            SegmentId[] clip = Record("gate", StreamRole.Main, 1.0 / 24, 50, startDaysAgo: day + 0.9);
            events.Add(new RecordedEvent("gate", clip[0].StartUtc, clip[^1].StartUtc + Ten, Counted: true, TimeSpan.Zero, TimeSpan.Zero));
        }

        SegmentId[] whole = Record("gate", StreamRole.Main, 2, 50);
        events.Add(new RecordedEvent("gate", whole[0].StartUtc, whole[5].StartUtc + Ten, Counted: true, TimeSpan.Zero, TimeSpan.Zero));
        events.Add(new RecordedEvent("gate", whole[144].StartUtc, whole[149].StartUtc + Ten, Counted: true, TimeSpan.Zero, TimeSpan.Zero));
        _marks = new RetentionMarks(events, []);
        _configuration = _configuration with { SpaceLimitBytes = 100_000 * U, Cameras = [Camera("gate", retention: SpaceSplit with { EventMode = EventFootageMode.Share })] };

        StreamBudget budget = Of(await Executor().RunOnceAsync(CancellationToken.None), StreamRole.Main);

        // An hour a day: six segments.
        Assert.Equal(6.0 * 50 * U, budget.EventBytesPerDay!.Value, 20.0 * U);
    }

    [Fact]
    public async Task With_the_event_mode_off_event_footage_is_continuous_footage_and_counts_as_the_oldest()
    {
        SegmentId[] main = Record("gate", StreamRole.Main, 3, 50);
        _marks = new RetentionMarks([new RecordedEvent("gate", main[0].StartUtc, main[^10].StartUtc + Ten, Counted: true, TimeSpan.Zero, TimeSpan.Zero)], []);
        CameraRetention off = SpaceSplit with { EventMode = EventFootageMode.Off };
        _configuration = _configuration with { SpaceLimitBytes = 100_000 * U, GlobalRetention = off, Cameras = [Camera("gate", retention: off)] };

        Assert.Equal(main[0].StartUtc, Of(await Executor().RunOnceAsync(CancellationToken.None), StreamRole.Main).ContinuousOldestUtc);
    }

    [Fact]
    public async Task Days_a_camera_was_down_do_not_lower_its_event_rate()
    {
        // Eight days ago to seven, then down until two days ago: a quarter of what it writes while it records is events.
        Record("gate", StreamRole.Main, 1, 50, startDaysAgo: 8);
        SegmentId[] recent = Record("gate", StreamRole.Main, 2, 50);
        _marks = new RetentionMarks([new RecordedEvent("gate", recent[^72].StartUtc, recent[^1].StartUtc + Ten, Counted: true, TimeSpan.Zero, TimeSpan.Zero)], []);
        Record("gate", StreamRole.Main, 1.0 / 24, 50, startDaysAgo: 6.9);
        _configuration = _configuration with { SpaceLimitBytes = 100_000 * U, Cameras = [Camera("gate")] };

        StreamBudget budget = Of(await Executor().RunOnceAsync(CancellationToken.None), StreamRole.Main);

        Assert.Equal(budget.BytesPerDay!.Value / 4, budget.EventBytesPerDay!.Value, budget.BytesPerDay.Value / 50);
    }

    [Fact]
    public async Task Events_recorded_after_the_held_rate_was_measured_do_not_raise_the_event_rate()
    {
        // The rate is held for an hour: the events of that hour count once it is measured again.
        SegmentId[] main = Record("gate", StreamRole.Main, 5.0 / 24, 50);
        _marks = new RetentionMarks([new RecordedEvent("gate", main[0].StartUtc, main[2].StartUtc + Ten, Counted: true, TimeSpan.Zero, TimeSpan.Zero)], []);
        _configuration = _configuration with { SpaceLimitBytes = 100_000 * U, Cameras = [Camera("gate")] };
        RetentionExecutor executor = Executor();
        double measured = Of(await executor.RunOnceAsync(CancellationToken.None), StreamRole.Main).EventBytesPerDay!.Value;

        _time.Advance(TimeSpan.FromMinutes(30));
        SegmentId[] later = Record("gate", StreamRole.Main, 0.5 / 24, 50, startDaysAgo: -0.5 / 24);
        _marks = new RetentionMarks([.. _marks.Events, new RecordedEvent("gate", later[0].StartUtc, later[^1].StartUtc + Ten, Counted: true, TimeSpan.Zero, TimeSpan.Zero)], []);

        Assert.Equal(measured, Of(await executor.RunOnceAsync(CancellationToken.None), StreamRole.Main).EventBytesPerDay!.Value, 1.0);
    }

    /// <summary>
    /// Two days of the gate, main at 50 units and sub at 5 a segment, the newest <paramref name="eventSegments"/> of it (a day by
    /// default) an event's; the limit leaves room for all. Returns the report of one pass with the gate's retention.
    /// </summary>
    private async Task<RetentionReport> EventFootagePassAsync(CameraRetention retention, RetentionStrategy strategy = RetentionStrategy.Space, int eventSegments = 144)
    {
        SegmentId[] main = Record("gate", StreamRole.Main, 2, 50);
        Record("gate", StreamRole.Sub, 2, 5);
        _marks = new RetentionMarks([new RecordedEvent("gate", main[^eventSegments].StartUtc, main[^1].StartUtc + Ten, Counted: true, TimeSpan.Zero, TimeSpan.Zero)], []);
        _configuration = _configuration with { RetentionStrategy = strategy, SpaceLimitBytes = 100_000 * U, GlobalRetention = retention, Cameras = [Camera("gate", retention: retention)] };
        return await Executor().RunOnceAsync(CancellationToken.None);
    }

    private static StreamBudget Of(RetentionReport report, StreamRole stream) => Assert.Single(report.Streams, budget => budget.Stream == stream);

    [Theory]
    [InlineData(RetentionStrategy.Space)]
    [InlineData(RetentionStrategy.Days)]
    public async Task With_the_event_mode_off_the_report_says_no_stream_keeps_event_footage(RetentionStrategy strategy)
    {
        RetentionReport report = await EventFootagePassAsync(SpaceSplit, strategy);

        Assert.All(report.Streams, budget => Assert.Null(budget.EventUsedBytes));
        Assert.All(report.Streams, budget => Assert.Null(budget.EventOldestUtc));
    }

    [Theory]
    [InlineData(RetentionStrategy.Space)]
    [InlineData(RetentionStrategy.Days)]
    public async Task In_fixed_days_the_report_says_how_much_event_footage_each_stream_keeps_within_its_days_and_from_when(RetentionStrategy strategy)
    {
        // The newest day and a half is an event's. Main keeps its event footage a day, sub two: the newest 144 main segments, and all
        // 216 sub ones.
        RetentionReport report = await EventFootagePassAsync(SpaceSplit with { EventMode = EventFootageMode.Days, EventHighQualityDays = 1, EventLowQualityDays = 2 }, strategy, eventSegments: 216);

        Assert.Equal(144 * 50 * U, Of(report, StreamRole.Main).EventUsedBytes);
        Assert.Equal(Now - (Ten * 144), Of(report, StreamRole.Main).EventOldestUtc);
        Assert.Equal(216 * 5 * U, Of(report, StreamRole.Sub).EventUsedBytes);
        Assert.Equal(Now - (Ten * 216), Of(report, StreamRole.Sub).EventOldestUtc);
    }

    [Theory]
    [InlineData(EventFootageQuality.High, StreamRole.Main, StreamRole.Sub)]
    [InlineData(EventFootageQuality.Low, StreamRole.Sub, StreamRole.Main)]
    public async Task A_stream_the_event_quality_leaves_out_keeps_no_event_footage(EventFootageQuality quality, StreamRole kept, StreamRole left)
    {
        RetentionReport report = await EventFootagePassAsync(SpaceSplit with { EventMode = EventFootageMode.Days, EventQuality = quality, EventHighQualityDays = 3, EventLowQualityDays = 3 });

        Assert.Equal(144 * (kept == StreamRole.Main ? 50 : 5) * U, Of(report, kept).EventUsedBytes);
        Assert.Null(Of(report, left).EventUsedBytes);
    }

    [Fact]
    public async Task In_fixed_days_with_no_event_yet_a_covered_stream_keeps_none()
    {
        Record("gate", StreamRole.Main, 1, 50);
        CameraRetention retention = SpaceSplit with { EventMode = EventFootageMode.Days, EventHighQualityDays = 3, EventLowQualityDays = 3 };
        _configuration = _configuration with { SpaceLimitBytes = 100_000 * U, GlobalRetention = retention, Cameras = [Camera("gate", retention: retention)] };

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, Of(report, StreamRole.Main).EventUsedBytes);
        Assert.Null(Of(report, StreamRole.Main).EventOldestUtc);
    }

    [Fact]
    public async Task In_a_share_under_fixed_days_each_stream_keeps_the_newest_event_footage_within_its_part_of_what_it_holds()
    {
        // A tenth of what each stream holds: 1 440 of main's 14 400 units, the newest 28 segments (29 would be 1 450); 144 of sub's 1 440.
        RetentionReport report = await EventFootagePassAsync(SpaceSplit with { EventMode = EventFootageMode.Share, EventSpacePercent = 10 }, RetentionStrategy.Days);

        Assert.Equal(28 * 50 * U, Of(report, StreamRole.Main).EventUsedBytes);
        Assert.Equal(Now - (Ten * 28), Of(report, StreamRole.Main).EventOldestUtc);
        Assert.Equal(28 * 5 * U, Of(report, StreamRole.Sub).EventUsedBytes);
    }

    [Fact]
    public async Task In_a_share_under_the_space_strategy_each_stream_keeps_the_newest_event_footage_within_its_part_of_its_budget()
    {
        CameraRetention retention = SpaceSplit with { EventMode = EventFootageMode.Share, EventSpacePercent = 10 };
        RetentionReport report = await EventFootagePassAsync(retention);

        StreamBudget main = Of(report, StreamRole.Main);
        StreamBudget sub = Of(report, StreamRole.Sub);
        (long mainCap, long subCap) = EventFootageRules.ShareCaps(retention, main.BudgetBytes, sub.BudgetBytes);
        foreach ((StreamBudget budget, long cap, long segment) in new[] { (main, mainCap, 50 * U), (sub, subCap, 5 * U) })
        {
            // Whole segments, the newest first, as many as the cap holds; or the whole day of them when it holds more.
            long expected = Math.Min(144 * segment, cap / segment * segment);
            Assert.Equal(expected, budget.EventUsedBytes);
            Assert.Equal(Now - (Ten * (expected / segment)), budget.EventOldestUtc);
        }
    }

    [Fact]
    public async Task An_events_only_camera_loses_its_regular_footage_past_the_hold_window_without_an_age_cap_or_pressure()
    {
        // The space strategy keeps everything until space is needed; Events only still cuts what no event keeps at the hold window.
        CameraRetention eventsOnly = SpaceSplit with { EventsOnlyHold = TimeSpan.FromMinutes(10), EventsOnlySince = DateTimeOffset.UnixEpoch };
        _configuration = _configuration with { SpaceLimitBytes = 1_000_000 * U, Cameras = [Camera("gate", retention: eventsOnly), Camera("yard")] };
        SegmentId[] gate = Record("gate", StreamRole.Sub, 1, 1);
        SegmentId[] yard = Record("yard", StreamRole.Sub, 1, 1);
        _marks = new RetentionMarks([new RecordedEvent("gate", gate[10].StartUtc.AddMinutes(1), gate[10].StartUtc.AddMinutes(2), Counted: true, TimeSpan.Zero, TimeSpan.Zero)], []);

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        // The newest gate segment ends now, within the hold; the event's segment stays; the yard records Always.
        Assert.Equal(gate.Length - 2, report.Deleted);
        Assert.Equal([gate[10], gate[^1]], Remaining("gate", StreamRole.Sub));
        Assert.Equal(yard, Remaining("yard", StreamRole.Sub));
    }

    /// <summary>The segments whose end is younger than <paramref name="age"/>: what a cap of that age keeps (the planner's expiry is at the cap, inclusive).</summary>
    private static IEnumerable<SegmentId> YoungerThan(IEnumerable<SegmentId> ids, TimeSpan age) => ids.Where(id => Now - (id.StartUtc + Ten) < age);

    [Fact]
    public async Task A_regular_hq_cap_deletes_through_the_executor_without_max_days()
    {
        // The gate keeps regular HQ up to 12 h, with no age limit: under the space strategy nothing else would ever expire.
        CameraRetention gate = SpaceSplit with { RegularHighQualityCap = TimeSpan.FromHours(12) };
        SegmentId[] main = Record("gate", StreamRole.Main, 2, 5);
        SegmentId[] sub = Record("gate", StreamRole.Sub, 2, 1);
        SegmentId[] yard = Record("yard", StreamRole.Main, 2, 5);

        // A case clip over a 20 h old gate main segment.
        SegmentId clip = main.Single(id => Now - (id.StartUtc + Ten) == TimeSpan.FromHours(20));
        _marks = new RetentionMarks([], [new LockedRange("gate", clip.StartUtc.AddSeconds(1), clip.StartUtc.AddSeconds(2))]);
        _configuration = _configuration with { SpaceLimitBytes = 100_000 * U, Cameras = [Camera("gate", retention: gate), Camera("yard")] };
        RetentionExecutor executor = Executor();

        RetentionReport report = await executor.RunOnceAsync(CancellationToken.None);

        SegmentId[] kept = [.. YoungerThan(main, TimeSpan.FromHours(12)).Append(clip).OrderBy(id => id.StartUtc)];
        Assert.Equal(kept, Remaining("gate", StreamRole.Main));
        Assert.Equal(main.Length - kept.Length, report.Deleted);
        Assert.Equal(sub, Remaining("gate", StreamRole.Sub));
        Assert.Equal(yard, Remaining("yard", StreamRole.Main));
        Assert.Equal(
            _index.AllClosed().Select(s => s.Id).OrderBy(id => id.ToString(), StringComparer.Ordinal),
            _store.Inner.Segments.Select(s => s.Id).OrderBy(id => id.ToString(), StringComparer.Ordinal));

        // Again at once: nothing more has aged out, so nothing more goes.
        Assert.Equal(0, (await executor.RunOnceAsync(CancellationToken.None)).Deleted);
        Assert.Equal(kept, Remaining("gate", StreamRole.Main));
    }

    [Fact]
    public async Task Event_hq_footage_outlives_a_regular_hq_cap_in_the_executor()
    {
        CameraRetention gate = SpaceSplit with { RegularHighQualityCap = TimeSpan.FromHours(12), EventMode = EventFootageMode.Share };
        SegmentId[] main = Record("gate", StreamRole.Main, 2, 5);
        SegmentId[] sub = Record("gate", StreamRole.Sub, 2, 1);
        SegmentId evented = main.Single(id => Now - (id.StartUtc + Ten) == TimeSpan.FromHours(20));
        _marks = new RetentionMarks([new RecordedEvent("gate", evented.StartUtc.AddMinutes(1), evented.StartUtc.AddMinutes(2), Counted: true, TimeSpan.Zero, TimeSpan.Zero)], []);
        _configuration = _configuration with { SpaceLimitBytes = 100_000 * U, Cameras = [Camera("gate", retention: gate), Camera("yard")] };

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        // The event's segment lives its event cell (no age under the space strategy); the regular HQ around it goes at 12 h.
        SegmentId[] kept = [.. YoungerThan(main, TimeSpan.FromHours(12)).Append(evented).OrderBy(id => id.StartUtc)];
        Assert.Equal(kept, Remaining("gate", StreamRole.Main));
        Assert.Equal(main.Length - kept.Length, report.Deleted);
        Assert.Equal(sub, Remaining("gate", StreamRole.Sub));
    }

    [Fact]
    public async Task A_segment_being_written_survives_a_cap()
    {
        // As RetentionExecutorTests.A_segment_that_is_being_written_is_not_deleted_and_keeps_its_row: the store still writes the
        // file, and its row says it is 30 h old, past every cap of 1 h.
        TimeSpan hour = TimeSpan.FromHours(1);
        CameraRetention gate = SpaceSplit with { RegularHighQualityCap = hour, RegularLowQualityCap = hour, EventHighQualityCap = hour, EventLowQualityCap = hour };
        _configuration = _configuration with { SpaceLimitBytes = 100_000 * U, Cameras = [Camera("gate", retention: gate)] };
        var id = new SegmentId("gate", StreamRole.Main, DateTimeOffset.FromUnixTimeMilliseconds((Now - TimeSpan.FromHours(30)).ToUnixTimeMilliseconds()));
        using ISegmentWriter writer = _store.Inner.Begin(id, new byte[10 * U]);
        _index.Opened(id, 10 * U);
        _index.Grown(id, 10 * U, (long)(60 * MediaTime.ClockRate), new KeyframeEntry(0, 1));
        _index.Closed(id);

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal((0, 1), (report.Deleted, report.DeleteFailures));
        Assert.Equal([id], _store.Inner.Segments.Select(s => s.Id));
        Assert.Equal([id], _index.AllClosed().Select(s => s.Id));
        Assert.DoesNotContain("delete", _store.Operations);
    }

    [Fact]
    public async Task A_regular_lq_cap_under_fixed_days_deletes_through_the_executor()
    {
        // Deviation 1: the caps are read under the days strategy too, so a day of footage can be cut to 12 h.
        CameraRetention gate = SpaceSplit with { TotalDays = 1, RegularLowQualityCap = TimeSpan.FromHours(12) };
        SegmentId[] sub = Record("gate", StreamRole.Sub, 20 / 24.0, 1);
        SegmentId[] main = Record("gate", StreamRole.Main, 20 / 24.0, 5);
        _configuration = _configuration with { RetentionStrategy = RetentionStrategy.Days, SpaceLimitBytes = 100_000 * U, GlobalRetention = gate, Cameras = [Camera("gate", retention: gate)] };

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        SegmentId[] kept = [.. YoungerThan(sub, TimeSpan.FromHours(12))];
        Assert.Equal(kept, Remaining("gate", StreamRole.Sub));
        Assert.Equal(main, Remaining("gate", StreamRole.Main));
        Assert.Equal(sub.Length - kept.Length, report.Deleted);
    }

    [Theory]
    [InlineData(RetentionStrategy.Space)]
    [InlineData(RetentionStrategy.Days)]
    public async Task The_executor_deletes_by_caps_exactly_what_the_planner_plans_on_the_whole_footage(RetentionStrategy strategy)
    {
        // Every cap, events in share mode on both streams, a case clip, and another camera with none: with room for everything, the
        // executor's windows must delete what one plan of all the footage expires, and nothing it keeps.
        CameraRetention gate = SpaceSplit with
        {
            TotalDays = 2,
            EventMode = EventFootageMode.Share,
            RegularHighQualityCap = TimeSpan.FromHours(6),
            RegularLowQualityCap = TimeSpan.FromHours(30),
            EventHighQualityCap = TimeSpan.FromHours(20),
            EventLowQualityCap = TimeSpan.FromHours(40),
        };
        CameraRetention yard = SpaceSplit with { TotalDays = 2 };
        SegmentId[] main = Record("gate", StreamRole.Main, 3, 5);
        Record("gate", StreamRole.Sub, 3, 1);
        Record("yard", StreamRole.Main, 3, 5);
        Record("yard", StreamRole.Sub, 3, 1);
        RecordedEvent[] events =
        [
            new("gate", main[100].StartUtc, main[110].StartUtc, Counted: true, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)),
            new("gate", main[300].StartUtc, main[320].StartUtc, Counted: true, TimeSpan.Zero, TimeSpan.Zero),
            new("yard", main[200].StartUtc, main[205].StartUtc, Counted: true, TimeSpan.Zero, TimeSpan.Zero),
        ];
        LockedRange[] locks = [new("gate", main[50].StartUtc, main[52].StartUtc)];
        _marks = new RetentionMarks(events, locks);
        _configuration = _configuration with
        {
            RetentionStrategy = strategy,
            SpaceLimitBytes = 100_000 * U,
            GlobalRetention = yard,
            Cameras = [Camera("gate", retention: gate), Camera("yard", retention: yard)],
        };
        IndexedSegment[] before = [.. _index.AllClosed()];
        RetentionPlan plan = RetentionPlanner.Plan(
            new RetentionSnapshot
            {
                Segments = [.. before.Select(s => new Bullseye.Media.Retention.RecordedSegment(s.Id, TimeSpan.FromTicks(s.DurationTicks * 1000 / 9), s.SizeBytes))],
                Events = events,
                Locked = locks,
                FilesystemCapacityBytes = null,
            },
            new RetentionPolicy
            {
                Global = yard,
                Cameras = new Dictionary<string, CameraRetention>(StringComparer.Ordinal) { ["gate"] = gate, ["yard"] = yard },
                SpaceLimitBytes = long.MaxValue,
                Strategy = strategy,
            },
            Now);
        Assert.All(plan.Deletions, d => Assert.Equal(DeletionReason.Expired, d.Reason));
        Assert.NotEmpty(plan.Deletions);

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        SegmentId[] gone = [.. before.Select(s => s.Id).Except(_index.AllClosed().Select(s => s.Id)).OrderBy(id => id.ToString(), StringComparer.Ordinal)];
        Assert.Equal(plan.Deletions.Select(d => d.Segment).OrderBy(id => id.ToString(), StringComparer.Ordinal), gone);
        Assert.Equal(gone.Length, report.Deleted);
    }
}
