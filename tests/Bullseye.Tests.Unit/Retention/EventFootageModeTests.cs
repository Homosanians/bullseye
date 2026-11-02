using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>
/// Event footage modes: off, fixed days per stream or a share of the space, with the quality that says which streams'
/// event footage is kept, under both strategies.
/// </summary>
public class EventFootageModeTests
{
    private static readonly TimeSpan Ten = TimeSpan.FromMinutes(10);

    private static CameraRetention Mode(
        EventFootageMode mode,
        EventFootageQuality quality = EventFootageQuality.Split,
        double hqDays = 30,
        double lqDays = 30,
        int percent = 20,
        bool own = false,
        int hqShare = 30,
        CameraRetention? camera = null) =>
        (camera ?? Footage.Camera) with
        {
            EventMode = mode,
            EventQuality = quality,
            EventHighQualityDays = hqDays,
            EventLowQualityDays = lqDays,
            EventSpacePercent = percent,
            EventQualityOwn = own,
            EventHighQualityShare = hqShare,
        };

    private static RetentionPolicy Days(CameraRetention camera, long limit = long.MaxValue) => Footage.Policy(camera, limit);

    /// <summary>The space strategy with one camera's space halved between its streams.</summary>
    private static RetentionPolicy Space(CameraRetention camera, long limit) =>
        Footage.Policy(camera with { HighQualityShare = 50, QualitySplit = QualitySplit.Space }, limit) with
        {
            Strategy = RetentionStrategy.Space,
            CameraSharing = CameraSharing.EqualSpace,
        };

    private static long Total(RetentionSnapshot snapshot) => snapshot.Segments.Sum(segment => segment.SizeBytes);

    private static IEnumerable<RecordedEvent> EventsOn(IEnumerable<RecordedSegment> segments) => segments.Select(s => Footage.EventInside(s));

    private static Deletion? Of(RetentionPlan plan, RecordedSegment segment) =>
        plan.Deletions.Cast<Deletion?>().FirstOrDefault(deletion => deletion!.Value.Segment == segment.Id);

    // ---------- Fixed days ----------

    [Fact]
    public void Off_under_fixed_days_lets_event_footage_expire_with_its_stream_as_regular_footage()
    {
        RecordedSegment main = Footage.AgedDays("gate", StreamRole.Main, 20);
        RecordedSegment sub = Footage.AgedDays("gate", StreamRole.Sub, 20);
        RetentionSnapshot snapshot = Footage.Snapshot([main, sub], EventsOn([main, sub]));

        RetentionPlan off = Footage.Plan(snapshot, Days(Footage.TieredCamera));
        RetentionPlan days = Footage.Plan(snapshot, Days(Mode(EventFootageMode.Days, camera: Footage.TieredCamera)));

        // Main is kept 14 days, as all main footage of the camera is; with the mode on, its event days keep it.
        Deletion gone = Assert.Single(off.Deletions);
        Assert.Equal(main.Id, gone.Segment);
        Assert.Equal(FootageClass.Regular, gone.Class);
        Assert.Equal(DeletionReason.Expired, gone.Reason);
        Assert.Empty(days.Deletions);
    }

    [Theory]
    [InlineData(StreamRole.Main, 50, false)]
    [InlineData(StreamRole.Main, 61, true)]
    [InlineData(StreamRole.Sub, 20, false)]
    [InlineData(StreamRole.Sub, 31, true)]
    public void Days_keeps_each_streams_event_footage_up_to_its_own_days_and_never_shorter_than_its_regular_days(StreamRole stream, double age, bool expired)
    {
        // Main event footage 60 days, sub 10: below the sub stream's 30 regular days, which still hold.
        RecordedSegment segment = Footage.AgedDays("gate", stream, age);
        RetentionSnapshot snapshot = Footage.Snapshot([segment], EventsOn([segment]));

        RetentionPlan plan = Footage.Plan(snapshot, Days(Mode(EventFootageMode.Days, hqDays: 60, lqDays: 10, camera: Footage.TieredCamera)));

        Assert.Equal(expired, plan.Deletions.Any(deletion => deletion.Segment == segment.Id && deletion.Reason == DeletionReason.Expired));
    }

    [Theory]
    [InlineData(EventFootageQuality.High, StreamRole.Main, false)]
    [InlineData(EventFootageQuality.High, StreamRole.Sub, true)]
    [InlineData(EventFootageQuality.Low, StreamRole.Main, true)]
    [InlineData(EventFootageQuality.Low, StreamRole.Sub, false)]
    [InlineData(EventFootageQuality.Split, StreamRole.Main, false)]
    [InlineData(EventFootageQuality.Split, StreamRole.Sub, false)]
    public void Under_fixed_days_the_quality_keeps_only_its_streams_event_footage_and_the_other_ages_as_regular(EventFootageQuality quality, StreamRole stream, bool expired)
    {
        RecordedSegment segment = Footage.AgedDays("gate", stream, 40);
        RetentionSnapshot snapshot = Footage.Snapshot([segment], EventsOn([segment]));

        RetentionPlan plan = Footage.Plan(snapshot, Days(Mode(EventFootageMode.Days, quality, hqDays: 60, lqDays: 60)));

        Assert.Equal(expired, plan.Deletions.Any(deletion => deletion.Segment == segment.Id));
    }

    [Fact]
    public void Under_fixed_days_protected_event_footage_goes_for_space_after_all_regular_footage_and_says_by_how_much()
    {
        RecordedSegment eventful = Footage.AgedDays("gate", StreamRole.Main, 5);
        RecordedSegment older = Footage.AgedDays("gate", StreamRole.Main, 2);
        RecordedSegment newer = Footage.AgedDays("yard", StreamRole.Sub, 1);
        RecordedSegment locked = Footage.AgedDays("yard", StreamRole.Main, 0.5);
        RetentionSnapshot snapshot = Footage.Snapshot([eventful, older, newer, locked], EventsOn([eventful]), [Footage.LockOn(locked)]);
        CameraRetention days = Mode(EventFootageMode.Days);

        // Off, the oldest goes first: the event footage, as regular footage, and nothing is said.
        RetentionPlan off = Footage.Plan(snapshot, Days(Footage.Camera, Total(snapshot) - 100));
        Assert.Equal(eventful.Id, Assert.Single(off.Deletions).Segment);
        Assert.Equal(FootageClass.Regular, off.Deletions[0].Class);
        Assert.DoesNotContain(off.Alerts, alert => alert.Kind == RetentionAlertKind.EventTargetNotMet);

        // On, both cameras' regular footage goes first, younger as it is, and the event footage stays.
        RetentionPlan two = Footage.Plan(snapshot, Days(days, Total(snapshot) - 200));
        Assert.Equal([older.Id, newer.Id], two.Deletions.Select(d => d.Segment));
        Assert.DoesNotContain(two.Alerts, alert => alert.Kind == RetentionAlertKind.EventTargetNotMet);

        // Once nothing else is left, it goes too, and the alert says how far the stream's event footage still reaches.
        RetentionPlan all = Footage.Plan(snapshot, Days(days, Total(snapshot) - 300));
        Deletion last = all.Deletions[^1];
        Assert.Equal(eventful.Id, last.Segment);
        Assert.Equal(FootageClass.Event, last.Class);
        RetentionAlert alert = Assert.Single(all.Alerts, alert => alert.Kind == RetentionAlertKind.EventTargetNotMet);
        Assert.Equal("gate", alert.CameraId);
        Assert.Equal(StreamRole.Main, alert.Stream);
        Assert.Equal("retention.event_hq_days", alert.Field);
        Assert.Equal(30, alert.MinimumDays);
        Assert.Equal(5, alert.EventReachDays!.Value, 6);
    }

    [Fact]
    public void Under_fixed_days_event_footage_older_than_its_days_goes_for_space_as_regular_footage()
    {
        // Ten days of event footage kept 30 days, but protected only for 5: the older half is regular footage.
        RecordedSegment old = Footage.AgedDays("gate", StreamRole.Main, 8);
        RecordedSegment young = Footage.AgedDays("gate", StreamRole.Main, 3);
        RecordedSegment regular = Footage.AgedDays("gate", StreamRole.Main, 1);
        RetentionSnapshot snapshot = Footage.Snapshot([old, young, regular], EventsOn([old, young]));

        RetentionPlan plan = Footage.Plan(snapshot, Days(Mode(EventFootageMode.Days, hqDays: 5, lqDays: 5), Total(snapshot) - 200));

        Assert.Equal([old.Id, regular.Id], plan.Deletions.Select(d => d.Segment));
        Assert.All(plan.Deletions, deletion => Assert.Equal(FootageClass.Regular, deletion.Class));
    }

    [Theory]
    [InlineData(20, 2)]
    [InlineData(40, 0)]
    public void A_share_under_fixed_days_protects_the_newest_event_footage_up_to_its_share_of_the_stream(int percent, int eventsTaken)
    {
        // A thousand bytes of main footage: events on the four oldest days, regular on the six newest.
        RecordedSegment[] days = [.. Enumerable.Range(1, 10).Select(age => Footage.AgedDays("gate", StreamRole.Main, age))];
        RecordedSegment[] events = [.. days.Where(s => Footage.AgeDays(s) > 6.5)];
        RetentionSnapshot snapshot = Footage.Snapshot(days, EventsOn(events));

        // 20 % holds two hundred bytes: the two newest events; the two oldest are regular footage and go first. 40 % holds all four.
        RetentionPlan plan = Footage.Plan(snapshot, Days(Mode(EventFootageMode.Share, percent: percent), Total(snapshot) - 300));

        Assert.Equal(3, plan.Deletions.Count);
        Assert.All(plan.Deletions, deletion => Assert.Equal(FootageClass.Regular, deletion.Class));
        Assert.Equal(eventsTaken, plan.Deletions.Count(deletion => events.Any(e => e.Id == deletion.Segment)));
    }

    [Fact]
    public void A_share_never_keeps_footage_past_its_regular_days_under_fixed_days()
    {
        RecordedSegment segment = Footage.AgedDays("gate", StreamRole.Main, 31);
        RetentionSnapshot snapshot = Footage.Snapshot([segment], EventsOn([segment]));

        RetentionPlan plan = Footage.Plan(snapshot, Days(Mode(EventFootageMode.Share, percent: 90)));

        Assert.Equal(DeletionReason.Expired, Assert.Single(plan.Deletions).Reason);
    }

    // ---------- Automatic retention ----------

    [Fact]
    public void Off_under_automatic_retention_takes_event_footage_oldest_first_as_any_other()
    {
        RecordedSegment[] stream = [.. Footage.Recording("gate", StreamRole.Main, 10, Ten, 1000)];
        RecordedSegment oldest = stream.MinBy(s => s.Id.StartUtc);
        RetentionSnapshot snapshot = Footage.Snapshot(stream, EventsOn([oldest]));
        long limit = Total(snapshot) - 20_000;

        RetentionPlan off = Footage.Plan(snapshot, Space(Footage.Camera, limit));
        RetentionPlan days = Footage.Plan(snapshot, Space(Mode(EventFootageMode.Days), limit));

        Assert.Equal(oldest.Id, off.Deletions[0].Segment);
        Assert.Equal(FootageClass.Regular, off.Deletions[0].Class);
        Assert.Equal(20, off.Deletions.Count);
        Assert.Null(Of(days, oldest));
        Assert.Equal(20, days.Deletions.Count);
    }

    [Fact]
    public void Days_under_automatic_retention_turn_event_footage_older_than_the_days_into_regular_footage_and_expire_nothing()
    {
        RecordedSegment[] stream = [.. Footage.Recording("gate", StreamRole.Main, 10, Ten, 1000)];
        RetentionSnapshot snapshot = Footage.Snapshot(stream, EventsOn(stream));

        RetentionPlan roomy = Footage.Plan(snapshot, Space(Mode(EventFootageMode.Days, hqDays: 1, lqDays: 1), Total(snapshot) * 2));
        RetentionPlan plan = Footage.Plan(snapshot, Space(Mode(EventFootageMode.Days, hqDays: 5, lqDays: 5), Total(snapshot) - 20_000));

        Assert.Empty(roomy.Deletions);
        Assert.Equal(20, plan.Deletions.Count);
        Assert.All(plan.Deletions, deletion => Assert.Equal(FootageClass.Regular, deletion.Class));
        Assert.DoesNotContain(plan.Alerts, alert => alert.Kind == RetentionAlertKind.EventTargetNotMet);
    }

    [Fact]
    public void Days_under_automatic_retention_let_young_event_footage_go_only_when_its_stream_has_nothing_else_and_the_alert_says_so()
    {
        RecordedSegment[] stream = [.. Footage.Recording("gate", StreamRole.Main, 10, Ten, 1000)];
        RetentionSnapshot snapshot = Footage.Snapshot(stream, EventsOn(stream));

        RetentionPlan plan = Footage.Plan(snapshot, Space(Mode(EventFootageMode.Days), Total(snapshot) - 20_000));

        Assert.Equal(20, plan.Deletions.Count);
        Assert.All(plan.Deletions, deletion => Assert.Equal(FootageClass.Event, deletion.Class));
        RetentionAlert alert = Assert.Single(plan.Alerts, alert => alert.Kind == RetentionAlertKind.EventTargetNotMet);
        Assert.Equal(StreamRole.Main, alert.Stream);
        Assert.Equal(30, alert.MinimumDays);
        Assert.InRange(alert.EventReachDays!.Value, 9.8, 10);
    }

    /// <summary>
    /// The gate: two days of main footage, all of it events, and ten days of regular sub footage. The yard: a locked megabyte it cannot
    /// give up, so the last resort decides: every main stream before any sub stream, oldest first.
    /// </summary>
    private static RetentionSnapshot GateAndLockedYard(out RecordedSegment[] main)
    {
        main = [.. Footage.Recording("gate", StreamRole.Main, 2, Ten, 1000).OrderBy(s => s.Id.StartUtc)];
        RecordedSegment[] sub = [.. Footage.Recording("gate", StreamRole.Sub, 10, Ten, 100)];
        RecordedSegment locked = Footage.AgedDays("yard", StreamRole.Sub, 0.5, 1_200_000);
        return Footage.Snapshot([.. main, .. sub, locked], EventsOn(main), [Footage.LockOn(locked)]);
    }

    [Theory]
    [InlineData(EventFootageMode.Days, "retention.event_hq_days")]
    [InlineData(EventFootageMode.Share, "retention.event_space_percent")]
    public void Protected_main_event_footage_is_paid_for_from_the_main_stream_never_the_sub_stream(EventFootageMode mode, string field)
    {
        RetentionSnapshot snapshot = GateAndLockedYard(out RecordedSegment[] main);
        long limit = Total(snapshot) - 100_000;

        RetentionPlan plan = Footage.Plan(snapshot, Space(Mode(mode, percent: 90), limit));

        Assert.True(plan.Summary.BytesAfter <= limit);
        Assert.All(plan.Deletions, deletion => Assert.Equal(StreamRole.Main, deletion.Segment.Stream));
        Assert.Equal(main.Take(plan.Deletions.Count).Select(s => s.Id), plan.Deletions.Select(d => d.Segment));
        RetentionAlert alert = Assert.Single(plan.Alerts, alert => alert.Kind == RetentionAlertKind.EventTargetNotMet);
        Assert.Equal(field, alert.Field);
        Assert.Equal(mode == EventFootageMode.Days ? 30 : null, alert.MinimumDays);
    }

    [Theory]
    [InlineData(EventFootageQuality.High, FootageClass.Regular)]
    [InlineData(EventFootageQuality.Low, FootageClass.Event)]
    [InlineData(EventFootageQuality.Split, FootageClass.Event)]
    public void Under_automatic_retention_the_quality_keeps_only_its_streams_event_footage(EventFootageQuality quality, FootageClass subClass)
    {
        RecordedSegment[] sub = [.. Footage.Recording("gate", StreamRole.Sub, 3, Ten, 100)];
        RetentionSnapshot snapshot = Footage.Snapshot(sub, EventsOn(sub));

        RetentionPlan plan = Footage.Plan(snapshot, Space(Mode(EventFootageMode.Days, quality), Total(snapshot) - 2_000));

        Assert.Equal(20, plan.Deletions.Count);
        Assert.All(plan.Deletions, deletion => Assert.Equal(subClass, deletion.Class));
        Assert.Equal(subClass == FootageClass.Event, plan.Alerts.Any(alert => alert.Kind == RetentionAlertKind.EventTargetNotMet));
    }

    [Theory]
    [InlineData(90, false)]
    [InlineData(20, true)]
    public void A_share_under_automatic_retention_keeps_the_newest_event_footage_within_it_after_regular_footage(int percent, bool eventsFirst)
    {
        // Events on the five oldest days, regular footage on the five newest: half the stream each.
        RecordedSegment[] stream = [.. Footage.Recording("gate", StreamRole.Main, 10, Ten, 1000).OrderBy(s => s.Id.StartUtc)];
        RecordedSegment[] events = [.. stream.Where(s => Footage.AgeDays(s) > 5)];
        RetentionSnapshot snapshot = Footage.Snapshot(stream, EventsOn(events));

        // 90 % of the budget holds all the events, which go after the regular footage; 20 % holds the newest of them only.
        RetentionPlan plan = Footage.Plan(snapshot, Space(Mode(EventFootageMode.Share, percent: percent), Total(snapshot) - 20_000));

        Assert.Equal(20, plan.Deletions.Count);
        Assert.All(plan.Deletions, deletion => Assert.Equal(FootageClass.Regular, deletion.Class));
        Assert.Equal(eventsFirst, plan.Deletions.All(deletion => events.Any(e => e.Id == deletion.Segment)));
        Assert.Equal(!eventsFirst, plan.Deletions.All(deletion => events.All(e => e.Id != deletion.Segment)));
    }

    [Fact]
    public void A_removed_cameras_protected_event_footage_goes_first_for_space()
    {
        RecordedSegment[] gone = [.. Footage.Recording("gone", StreamRole.Main, 2, Ten, 1000)];
        RecordedSegment[] gate = [.. Footage.Recording("gate", StreamRole.Main, 5, Ten, 1000)];
        RetentionSnapshot snapshot = Footage.Snapshot([.. gone, .. gate], EventsOn(gone));
        long limit = Total(snapshot) - 10_000;
        RetentionPolicy policy = Space(Mode(EventFootageMode.Days), limit) with { ConfiguredCameras = new HashSet<string> { "gate" } };

        RetentionPlan plan = Footage.Plan(snapshot, policy);

        Assert.Equal(10, plan.Deletions.Count);
        Assert.All(plan.Deletions, deletion => Assert.Equal("gone", deletion.Segment.CameraId));
        Assert.All(plan.Deletions, deletion => Assert.Equal(FootageClass.Regular, deletion.Class));
        Assert.DoesNotContain(plan.Alerts, alert => alert.Kind == RetentionAlertKind.EventTargetNotMet);
    }

    // ---------- Either strategy ----------

    public static TheoryData<EventFootageMode, RetentionStrategy> EveryModeAndStrategy() => new()
    {
        { EventFootageMode.Off, RetentionStrategy.Days },
        { EventFootageMode.Days, RetentionStrategy.Days },
        { EventFootageMode.Share, RetentionStrategy.Days },
        { EventFootageMode.Off, RetentionStrategy.Space },
        { EventFootageMode.Days, RetentionStrategy.Space },
        { EventFootageMode.Share, RetentionStrategy.Space },
    };

    [Theory]
    [MemberData(nameof(EveryModeAndStrategy))]
    public void Locked_event_footage_is_never_taken_in_any_mode(EventFootageMode mode, RetentionStrategy strategy)
    {
        RecordedSegment[] stream = [.. Footage.Recording("gate", StreamRole.Main, 2, Ten, 1000).OrderBy(s => s.Id.StartUtc)];
        RecordedSegment oldest = stream[0];
        RetentionSnapshot snapshot = Footage.Snapshot(stream, EventsOn(stream), [Footage.LockOn(oldest)]);
        CameraRetention camera = Mode(mode);
        long limit = Total(snapshot) / 2;
        RetentionPolicy policy = strategy == RetentionStrategy.Space ? Space(camera, limit) : Days(camera, limit);

        RetentionPlan plan = Footage.Plan(snapshot, policy);

        Assert.NotEmpty(plan.Deletions);
        Assert.Null(Of(plan, oldest));
        Assert.True(plan.Summary.BytesAfter <= limit);
    }

    [Theory]
    [MemberData(nameof(EveryModeAndStrategy))]
    public void Every_mode_keeps_to_the_limit(EventFootageMode mode, RetentionStrategy strategy)
    {
        RecordedSegment[] main = [.. Footage.Recording("gate", StreamRole.Main, 3, Ten, 1000)];
        RecordedSegment[] sub = [.. Footage.Recording("gate", StreamRole.Sub, 3, Ten, 100)];
        RetentionSnapshot snapshot = Footage.Snapshot([.. main, .. sub], EventsOn(main.Where((_, i) => i % 3 == 0).Concat(sub.Where((_, i) => i % 2 == 0))));
        CameraRetention camera = Mode(mode, hqDays: 2, lqDays: 1, percent: 30);
        long limit = Total(snapshot) / 3;

        RetentionPlan plan = Footage.Plan(snapshot, strategy == RetentionStrategy.Space ? Space(camera, limit) : Days(camera, limit));

        Assert.True(plan.Summary.BytesAfter <= limit);
        Assert.DoesNotContain(plan.Alerts, alert => alert.Kind == RetentionAlertKind.LimitNotMet);
    }

    [Fact]
    public void Off_with_stale_values_of_the_other_modes_plans_exactly_as_a_policy_that_does_not_name_them()
    {
        RetentionSnapshot snapshot = GateAndLockedYard(out _);
        long limit = Total(snapshot) - 100_000;
        RetentionPolicy unnamed = Space(Footage.Camera, limit);
        RetentionPolicy stale = Space(Mode(EventFootageMode.Off, (EventFootageQuality)7, hqDays: double.NaN, lqDays: -1, percent: 0, own: true, hqShare: 0), limit);

        Footage.AssertSamePlan(Footage.Plan(snapshot, unnamed), Footage.Plan(snapshot, stale));
        Footage.AssertSamePlan(Footage.Plan(snapshot, unnamed with { Strategy = RetentionStrategy.Days }), Footage.Plan(snapshot, stale with { Strategy = RetentionStrategy.Days }));
    }

    public static TheoryData<RetentionStrategy, CameraRetention, string> InvalidValues()
    {
        var data = new TheoryData<RetentionStrategy, CameraRetention, string>();
        foreach (RetentionStrategy strategy in (RetentionStrategy[])[RetentionStrategy.Days, RetentionStrategy.Space])
        {
            data.Add(strategy, Mode((EventFootageMode)9), "retention.event_mode");
            data.Add(strategy, Mode(EventFootageMode.Days, (EventFootageQuality)9), "retention.event_quality");
            data.Add(strategy, Mode(EventFootageMode.Days, hqDays: 0), "retention.event_hq_days");
            data.Add(strategy, Mode(EventFootageMode.Days, hqDays: 3651), "retention.event_hq_days");
            data.Add(strategy, Mode(EventFootageMode.Days, hqDays: double.NaN), "retention.event_hq_days");
            data.Add(strategy, Mode(EventFootageMode.Days, lqDays: 0.5), "retention.event_lq_days");
            data.Add(strategy, Mode(EventFootageMode.Share, percent: 0), "retention.event_space_percent");
            data.Add(strategy, Mode(EventFootageMode.Share, percent: 91), "retention.event_space_percent");
            data.Add(strategy, Mode(EventFootageMode.Share, own: true, hqShare: 9), "retention.event_hq_share");
            data.Add(strategy, Mode(EventFootageMode.Share, own: true, hqShare: 91), "retention.event_hq_share");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(InvalidValues))]
    public void A_value_its_mode_reads_out_of_range_is_an_invalid_policy_that_deletes_nothing(RetentionStrategy strategy, CameraRetention camera, string field)
    {
        RetentionSnapshot snapshot = Footage.Snapshot(Footage.Recording("gate", StreamRole.Main, 2, Ten, 1000));
        long limit = Total(snapshot) / 2;

        RetentionPlan plan = Footage.Plan(snapshot, strategy == RetentionStrategy.Space ? Space(camera, limit) : Days(camera, limit));

        Assert.Empty(plan.Deletions);
        RetentionAlert alert = Assert.Single(plan.Alerts);
        Assert.Equal(RetentionAlertKind.PolicyInvalid, alert.Kind);
        Assert.Equal(field, alert.Field);
    }

    [Theory]
    [InlineData(EventFootageMode.Days, 1, 3650, 1, false, 10)]
    [InlineData(EventFootageMode.Share, 1, 1, 90, true, 90)]
    [InlineData(EventFootageMode.Share, 0, 0, 1, true, 10)]
    [InlineData(EventFootageMode.Share, 0, 0, 1, false, 0)]
    public void The_ends_of_the_ranges_are_valid_and_a_value_its_mode_does_not_read_is_never_checked(
        EventFootageMode mode, double hqDays, double lqDays, int percent, bool own, int hqShare)
    {
        RetentionSnapshot snapshot = Footage.Snapshot(Footage.Recording("gate", StreamRole.Main, 2, Ten, 1000));

        RetentionPlan plan = Footage.Plan(snapshot, Days(Mode(mode, hqDays: hqDays, lqDays: lqDays, percent: percent, own: own, hqShare: hqShare)));

        Assert.DoesNotContain(plan.Alerts, alert => alert.Kind == RetentionAlertKind.PolicyInvalid);
    }

    // ---------- The share's caps ----------

    [Theory]
    [InlineData(EventFootageQuality.Split, false, 200, 100)]
    [InlineData(EventFootageQuality.Split, true, 210, 90)]
    [InlineData(EventFootageQuality.High, false, 300, 0)]
    [InlineData(EventFootageQuality.Low, true, 0, 300)]
    public void The_share_is_of_the_cameras_space_split_as_its_footage_or_its_own_share_or_given_to_one_stream(
        EventFootageQuality quality, bool own, long main, long sub)
    {
        // 20 % of a camera whose main stream has 1000 bytes of space and its sub stream 500.
        CameraRetention camera = Mode(EventFootageMode.Share, quality, percent: 20, own: own, hqShare: 70);

        Assert.Equal((main, sub), EventFootageRules.ShareCaps(camera, 1000, 500));
    }

    [Theory]
    [InlineData(EventFootageMode.Off)]
    [InlineData(EventFootageMode.Days)]
    public void Only_the_share_mode_has_caps(EventFootageMode mode) =>
        Assert.Equal((0L, 0L), EventFootageRules.ShareCaps(Mode(mode), 1000, 500));
}
