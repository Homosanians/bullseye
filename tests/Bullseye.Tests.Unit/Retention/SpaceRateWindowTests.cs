using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>
/// The window the space strategy measures its rates over: a week, not a day, so that a camera whose last day was
/// quieter than the footage it holds gets the share its kept days need, and the cameras keep the same days.
/// </summary>
public class SpaceRateWindowTests
{
    private static readonly TimeSpan Ten = TimeSpan.FromMinutes(10);

    private static RetentionPolicy Space(long limit, IReadOnlySet<string>? recording = null) =>
        Footage.Policy(Footage.Camera with { HighQualityShare = 30, QualitySplit = QualitySplit.Space }, limit) with
        {
            Strategy = RetentionStrategy.Space,
            RecordingCameras = recording,
        };

    /// <summary>Ten days of one stream at <paramref name="size"/> bytes per ten minutes, its last day at <paramref name="lastDay"/>.</summary>
    private static RecordedSegment[] Stream(string camera, StreamRole stream, long size, long lastDay) =>
        [
            .. Footage.Recording(camera, stream, 10, Ten, size)
                .Select(segment => Footage.AgeDays(segment) < 1 ? segment with { SizeBytes = lastDay } : segment),
        ];

    private static long Total(IEnumerable<RecordedSegment> segments) => segments.Sum(segment => segment.SizeBytes);

    /// <summary>How many days of footage of the stream are left after the plan: the age of its oldest segment left, from its start.</summary>
    private static double DaysLeft(RetentionSnapshot snapshot, RetentionPlan plan, string camera, StreamRole stream) =>
        (Footage.Now - Footage.Left(snapshot, plan).Where(s => s.Id.CameraId == camera && s.Id.Stream == stream).Min(s => s.Id.StartUtc)).TotalDays;

    private static StreamBudget Budget(RetentionPlan plan, string camera, StreamRole stream) =>
        plan.Summary.Streams.Single(b => b.CameraId == camera && b.Stream == stream);

    /// <summary>Three days of main and ten of sub, back to back, at 1,000 and 100 bytes per ten minutes.</summary>
    private static RecordedSegment[] ThreeDaysOfMain(string camera) =>
        [.. Footage.Recording(camera, StreamRole.Main, 3, Ten, 1000), .. Footage.Recording(camera, StreamRole.Sub, 10, Ten, 100)];

    /// <summary>A ten-minute main segment of <paramref name="camera"/> that ended <paramref name="days"/> ago.</summary>
    private static RecordedSegment OldMain(string camera, double days) =>
        new(new SegmentId(camera, StreamRole.Main, Footage.Now - TimeSpan.FromDays(days) - Ten), Ten, 1000);

    [Fact]
    public void An_old_locked_clip_and_old_kept_events_do_not_shrink_a_cameras_rate()
    {
        // The gate and the yard write alike and keep three days of main. The gate also keeps a locked clip from six and a half days ago
        // and event clips from four, five and six days ago (share mode keeps events longer than regular footage). Its rate is what it
        // writes, not its three days of bytes spread from that clip to now: the two get the same budgets.
        RecordedSegment locked = OldMain("gate", 6.5);
        RecordedSegment[] events = [OldMain("gate", 4), OldMain("gate", 5), OldMain("gate", 6)];
        RecordedSegment[] all = [.. ThreeDaysOfMain("gate"), .. ThreeDaysOfMain("yard"), locked, .. events];
        RetentionSnapshot snapshot = Footage.Snapshot(all, events: events.Select(clip => Footage.EventInside(clip)), locked: [Footage.LockOn(locked)]);
        RetentionPolicy policy = Space(Total(all) / 2) with
        {
            Global = Footage.Camera with { HighQualityShare = 30, QualitySplit = QualitySplit.Time, EventMode = EventFootageMode.Share },
        };

        RetentionPlan plan = Footage.Plan(snapshot, policy);

        foreach (StreamRole stream in (StreamRole[])[StreamRole.Main, StreamRole.Sub])
        {
            double gate = Budget(plan, "gate", stream).BudgetBytes;
            double yard = Budget(plan, "yard", stream).BudgetBytes;
            Assert.True(Math.Abs(gate - yard) <= yard * 0.02, $"{stream}: the gate's budget is {gate:0} and the yard's {yard:0}.");
        }
    }

    [Fact]
    public void A_camera_that_was_down_three_days_of_the_week_gets_the_budget_of_one_that_was_up()
    {
        // The gate was down from five days ago to two days ago; the yard, which writes alike, was up all week. Time the gate did not record
        // is not time it wrote nothing at its rate: its rate is what it writes while it records, and its budget the yard's.
        static bool Down(RecordedSegment segment) => Footage.AgeDays(segment) is > 2 and < 5;
        RecordedSegment[] gate = [.. Footage.Recording("gate", StreamRole.Main, 10, Ten, 1000).Concat(Footage.Recording("gate", StreamRole.Sub, 10, Ten, 100)).Where(s => !Down(s))];
        RecordedSegment[] yard = [.. Footage.Recording("yard", StreamRole.Main, 10, Ten, 1000), .. Footage.Recording("yard", StreamRole.Sub, 10, Ten, 100)];
        RetentionSnapshot snapshot = Footage.Snapshot([.. gate, .. yard]);

        RetentionPlan plan = Footage.Plan(snapshot, Space(Total(snapshot.Segments) / 2));

        foreach (StreamRole stream in (StreamRole[])[StreamRole.Main, StreamRole.Sub])
        {
            double down = Budget(plan, "gate", stream).BudgetBytes;
            double up = Budget(plan, "yard", stream).BudgetBytes;
            Assert.True(Math.Abs(down - up) <= up * 0.02, $"{stream}: the camera that was down has {down:0} and the one that was up {up:0}.");
        }
    }

    [Fact]
    public void An_events_only_stream_is_measured_per_calendar_day_not_per_hour_it_recorded()
    {
        // The porch is in Events only: an hour of footage it holds for, and a ten-minute event clip every six hours. What it keeps a day is
        // its clips' bytes over the days, not their bitrate: measured over the hours it covered it would be handed many times its need.
        RecordedSegment[] porch =
        [
            .. Footage.Recording("porch", StreamRole.Main, 1.0 / 24, Ten, 1000),
            .. Enumerable.Range(1, 39).Select(i => OldMain("porch", i * 0.25)),
        ];
        RecordedSegment[] clips = [.. porch.Where(s => Footage.AgeDays(s) > 0.1)];
        RetentionSnapshot snapshot = Footage.Snapshot([.. porch, .. Footage.Recording("gate", StreamRole.Main, 10, Ten, 1000)], events: clips.Select(clip => Footage.EventInside(clip)));
        RetentionPolicy policy = Space(Total(snapshot.Segments) * 2) with
        {
            Cameras = new Dictionary<string, CameraRetention>(StringComparer.Ordinal)
            {
                ["porch"] = Footage.Camera with { HighQualityShare = 30, QualitySplit = QualitySplit.Space, EventsOnlyHold = TimeSpan.FromHours(1), EventsOnlySince = DateTimeOffset.MinValue },
            },
        };

        RetentionPlan plan = Footage.Plan(snapshot, policy);

        // Per calendar day: the window's bytes over the days from its first clip to now.
        RecordedSegment[] window = [.. porch.Where(s => Footage.AgeDays(s) < 7)];
        double week = window.Sum(s => s.SizeBytes) / (Footage.Now - window.Min(s => s.Id.StartUtc)).TotalDays;
        Assert.Equal(week, Budget(plan, "porch", StreamRole.Main).BytesPerDay!.Value, week * 0.02);
    }

    /// <summary>An Events only porch (an hour it holds for, a ten-minute clip every six hours, each in an event) beside a gate that always records.</summary>
    private static (RetentionSnapshot Snapshot, RecordedSegment[] Porch) PorchAndGate()
    {
        RecordedSegment[] porch =
        [
            .. Footage.Recording("porch", StreamRole.Main, 1.0 / 24, Ten, 1000),
            .. Enumerable.Range(1, 39).Select(i => OldMain("porch", i * 0.25)),
        ];
        RecordedSegment[] clips = [.. porch.Where(s => Footage.AgeDays(s) > 0.1)];
        return (Footage.Snapshot([.. porch, .. Footage.Recording("gate", StreamRole.Main, 10, Ten, 1000)], events: clips.Select(clip => Footage.EventInside(clip))), porch);
    }

    private static RetentionPolicy WithPorch(RetentionPolicy policy, CameraRetention porch) =>
        policy with { Cameras = new Dictionary<string, CameraRetention>(StringComparer.Ordinal) { ["porch"] = porch } };

    [Fact]
    public void An_events_only_camera_before_its_events_are_known_after_a_start_is_still_measured_per_calendar_day()
    {
        // Until the kept events reach the media core after a start, the executor turns every camera's hold off, so that it cuts no event
        // footage; the camera's switch time to Events only stays. The porch is still in Events only: measured over the hours its clips
        // cover it would want many times its share, and with the disk at its limit the gate's footage would go for it.
        (RetentionSnapshot snapshot, RecordedSegment[] porch) = PorchAndGate();
        CameraRetention eventsOnly = Footage.Camera with { HighQualityShare = 30, QualitySplit = QualitySplit.Space, EventsOnlyHold = TimeSpan.FromHours(1), EventsOnlySince = DateTimeOffset.MinValue };
        RetentionPolicy atLimit = Space(Total(snapshot.Segments) * 9 / 10);

        RetentionPlan known = Footage.Plan(snapshot, WithPorch(atLimit, eventsOnly));
        RetentionPlan starting = Footage.Plan(snapshot, WithPorch(atLimit, eventsOnly with { EventsOnlyHold = null }));

        RecordedSegment[] window = [.. porch.Where(s => Footage.AgeDays(s) < 7)];
        double perDay = window.Sum(s => s.SizeBytes) / (Footage.Now - window.Min(s => s.Id.StartUtc)).TotalDays;
        Assert.Equal(perDay, Budget(starting, "porch", StreamRole.Main).BytesPerDay!.Value, perDay * 0.02);
        Assert.Equal(Budget(known, "gate", StreamRole.Main).BudgetBytes, Budget(starting, "gate", StreamRole.Main).BudgetBytes);
        Assert.Equal(
            known.Deletions.Where(d => d.Segment.CameraId == "gate").Select(d => d.Segment),
            starting.Deletions.Where(d => d.Segment.CameraId == "gate").Select(d => d.Segment));
    }

    [Fact]
    public void A_camera_switched_to_events_only_mid_week_is_measured_from_the_switch()
    {
        // The porch recorded always until two days ago, then switched to Events only. What it keeps a day now is its clips since the switch
        // over the days since: the five days of continuous footage before it would hand it a continuous share for the rest of the week.
        DateTimeOffset since = Footage.Now - TimeSpan.FromDays(2);
        RecordedSegment[] porch =
        [
            .. Footage.Recording("porch", StreamRole.Main, 10, Ten, 1000).Where(s => s.Id.StartUtc < since),
            .. Footage.Recording("porch", StreamRole.Main, 1.0 / 24, Ten, 1000),
            .. Enumerable.Range(1, 7).Select(i => OldMain("porch", i * 0.25)),
        ];
        RecordedSegment[] clips = [.. porch.Where(s => s.Id.StartUtc >= since && Footage.AgeDays(s) > 0.1)];
        RetentionSnapshot snapshot = Footage.Snapshot([.. porch, .. Footage.Recording("gate", StreamRole.Main, 10, Ten, 1000)], events: clips.Select(clip => Footage.EventInside(clip)));
        RetentionPolicy policy = WithPorch(
            Space(Total(snapshot.Segments) * 2),
            Footage.Camera with { HighQualityShare = 30, QualitySplit = QualitySplit.Space, EventsOnlyHold = TimeSpan.FromHours(1), EventsOnlySince = since });

        RetentionPlan plan = Footage.Plan(snapshot, policy);

        RecordedSegment[] after = [.. porch.Where(s => s.Id.StartUtc + s.Duration > since)];
        double perDay = after.Sum(s => s.SizeBytes) / (Footage.Now - after.Min(s => s.Id.StartUtc)).TotalDays;
        Assert.Equal(perDay, Budget(plan, "porch", StreamRole.Main).BytesPerDay!.Value, perDay * 0.02);
    }

    [Fact]
    public void Two_cameras_whose_last_day_differs_from_their_week_keep_the_same_days()
    {
        // The gate writes the same every day; the yard wrote as much for nine days and half of it yesterday (a quiet day, a VBR
        // camera at night). Measured over a day the yard's rate is half the gate's, its share too small for the footage it holds, and
        // it keeps about three days to the gate's five; measured over the week the two keep about four days each.
        RecordedSegment[] gate = Footage.Recording("gate", StreamRole.Main, 10, Ten, 1000).ToArray();
        RecordedSegment[] yard = Stream("yard", StreamRole.Main, 1000, 500);
        RetentionSnapshot snapshot = Footage.Snapshot([.. gate, .. yard]);
        long limit = Total(snapshot.Segments) * 4 / 10;

        RetentionPlan plan = Footage.Plan(snapshot, Space(limit));

        double gateDays = DaysLeft(snapshot, plan, "gate", StreamRole.Main);
        double yardDays = DaysLeft(snapshot, plan, "yard", StreamRole.Main);
        Assert.True(Math.Abs(gateDays - yardDays) < 0.5, $"The gate keeps {gateDays:0.00} days and the yard {yardDays:0.00}.");
        Assert.InRange(gateDays, 3.5, 4.5);
        Assert.True(plan.Summary.BytesAfter <= limit);
    }

    [Fact]
    public void A_main_stream_that_keeps_less_than_the_week_is_measured_over_its_own_span_not_its_sub_streams()
    {
        // The gate keeps three days of main and ten of sub. The main stream's three days of bytes are over its own three days: over the
        // sub stream's week its rate would be under half of what it writes, and its days, the high quality row's, more than twice too many.
        RecordedSegment[] gate = [.. Footage.Recording("gate", StreamRole.Main, 3, Ten, 1000), .. Footage.Recording("gate", StreamRole.Sub, 10, Ten, 100)];
        RetentionSnapshot snapshot = Footage.Snapshot(gate);

        RetentionPlan plan = Footage.Plan(snapshot, Space(Total(gate) * 2));

        StreamBudget main = plan.Summary.Streams.Single(b => b.CameraId == "gate" && b.Stream == StreamRole.Main);
        StreamBudget sub = plan.Summary.Streams.Single(b => b.CameraId == "gate" && b.Stream == StreamRole.Sub);
        Assert.Equal(144_000, main.BytesPerDay!.Value, 144_000 * 0.01);
        Assert.Equal(14_400, sub.BytesPerDay!.Value, 14_400 * 0.01);
        Assert.Equal(main.BudgetBytes / 144_000.0, main.EstimatedDays!.Value, 0.05);
    }

    [Fact]
    public void A_camera_set_to_record_that_wrote_nothing_in_a_day_keeps_its_footage_though_its_week_has_some()
    {
        // The yard stopped two days ago but is still set to record. It is settled, as it was when the rate was measured over a day: it keeps
        // what it holds, and is not handed a falling share of the week that would take its footage hour by hour while it is down.
        TimeSpan down = TimeSpan.FromDays(2);
        RecordedSegment[] yard =
        [
            .. Footage.Recording("yard", StreamRole.Main, 8, Ten, 1000)
                .Concat(Footage.Recording("yard", StreamRole.Sub, 8, Ten, 100))
                .Select(segment => segment with { Id = segment.Id with { StartUtc = segment.Id.StartUtc - down } }),
        ];
        RecordedSegment[] gate = [.. Footage.Recording("gate", StreamRole.Main, 10, Ten, 1000), .. Footage.Recording("gate", StreamRole.Sub, 10, Ten, 100)];
        RetentionSnapshot snapshot = Footage.Snapshot([.. yard, .. gate]);
        long limit = Total(snapshot.Segments) - 300_000;

        RetentionPlan plan = Footage.Plan(snapshot, Space(limit));

        Assert.NotEmpty(plan.Deletions);
        Assert.DoesNotContain(plan.Deletions, deletion => deletion.Segment.CameraId == "yard");
        Assert.All(plan.Summary.Streams.Where(budget => budget.CameraId == "yard"), budget => Assert.True(budget.Settled));
        Assert.True(plan.Summary.BytesAfter <= limit);
    }

    [Fact]
    public void Measuring_over_a_week_instead_of_a_day_deletes_nothing_on_a_disk_with_room()
    {
        // Nothing is deleted for a budget while what is kept fits the limit, whatever the rates say: the figures of a day and the figures
        // of a week, which give the cameras different shares, both delete nothing.
        RecordedSegment[] all = [.. Stream("gate", StreamRole.Main, 1000, 1000), .. Stream("yard", StreamRole.Main, 1000, 200), .. Stream("yard", StreamRole.Sub, 100, 20)];
        RetentionSnapshot whole = Footage.Snapshot(all);
        RetentionPolicy policy = Space(Total(all) + 1000);

        StreamFigure[] Figures(TimeSpan window) =>
        [
            .. all.GroupBy(s => (s.Id.CameraId, s.Id.Stream)).Select(group => new StreamFigure(group.Key.CameraId, group.Key.Stream)
            {
                UsedBytes = group.Sum(s => s.SizeBytes),
                BytesWindow = group.Where(s => Footage.Now - (s.Id.StartUtc + s.Duration) < window).Sum(s => s.SizeBytes),
                SpanWindow = window,
                CoveredWindow = group.Where(s => Footage.Now - (s.Id.StartUtc + s.Duration) < window).Aggregate(TimeSpan.Zero, (sum, s) => sum + s.Duration),
                OldestUtc = group.Min(s => s.Id.StartUtc),
                NewestEndUtc = group.Max(s => s.Id.StartUtc + s.Duration),
            }),
        ];

        RetentionPlan day = Footage.Plan(whole with { Streams = Figures(TimeSpan.FromDays(1)) }, policy);
        RetentionPlan week = Footage.Plan(whole with { Streams = Figures(TimeSpan.FromDays(7)) }, policy);

        Assert.Empty(day.Deletions);
        Assert.Empty(week.Deletions);
        Assert.NotEqual(
            day.Summary.Streams.Single(b => b.CameraId == "yard" && b.Stream == StreamRole.Main).BudgetBytes,
            week.Summary.Streams.Single(b => b.CameraId == "yard" && b.Stream == StreamRole.Main).BudgetBytes);
    }

    [Fact]
    public void An_uneven_week_keeps_locked_footage_and_the_newest_hour_of_sub_and_deletes_by_id_once()
    {
        RecordedSegment[] gate = [.. Stream("gate", StreamRole.Main, 1000, 1000), .. Stream("gate", StreamRole.Sub, 100, 100)];
        RecordedSegment[] yard = [.. Stream("yard", StreamRole.Main, 1000, 100), .. Stream("yard", StreamRole.Sub, 100, 10)];
        RecordedSegment lockedOldest = yard.Where(s => s.Id.Stream == StreamRole.Main).MinBy(s => s.Id.StartUtc)!;
        RetentionSnapshot snapshot = Footage.Snapshot([.. gate, .. yard], locked: [Footage.LockOn(lockedOldest)]);
        long limit = Total(snapshot.Segments) / 5;

        RetentionPlan plan = Footage.Plan(snapshot, Space(limit));

        var gone = plan.Deletions.Select(d => d.Segment).ToHashSet();
        Assert.NotEmpty(gone);
        Assert.DoesNotContain(lockedOldest.Id, gone);
        foreach (string camera in (string[])["gate", "yard"])
        {
            Assert.DoesNotContain(
                snapshot.Segments.Where(s => s.Id.CameraId == camera && s.Id.Stream == StreamRole.Sub && Footage.AgeDays(s) < 1.0 / 24),
                s => gone.Contains(s.Id));
        }

        // Each deletion names one segment of the snapshot, once; the plan over what is left deletes nothing more.
        Assert.Equal(plan.Deletions.Count, gone.Count);
        Assert.All(gone, id => Assert.Contains(snapshot.Segments, s => s.Id == id));
        RetentionSnapshot after = snapshot with { Segments = Footage.Left(snapshot, plan) };
        Assert.True(plan.Summary.BytesAfter <= limit);
        Assert.Empty(Footage.Plan(after, Space(limit)).Deletions);
    }
}
