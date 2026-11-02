using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>
/// Event footage settings: alert footage kept in high quality (<c>retention.alert_hq_days</c>, both strategies), the share
/// event footage may hold (<c>retention.event_share</c>) and <c>retention.event_days</c>, which under the space strategy turns
/// older event footage into regular footage.
/// </summary>
public class EventFootageSpaceTests
{
    private static readonly TimeSpan Ten = TimeSpan.FromMinutes(10);

    private static RetentionPolicy Space(long limit, double alertDays = 0, int share = 50, double? eventDays = null, int highQualityShare = 50) =>
        Footage.Policy(
            Footage.Camera with
            {
                HighQualityShare = highQualityShare,
                QualitySplit = QualitySplit.Space,
                AlertHqDays = alertDays,
                EventShare = share,
                EventDays = eventDays,
            },
            limit) with
        {
            Strategy = RetentionStrategy.Space,
            CameraSharing = CameraSharing.EqualSpace,
        };

    private static long Total(RetentionSnapshot snapshot) => snapshot.Segments.Sum(segment => segment.SizeBytes);

    private static IEnumerable<RecordedEvent> EventsOn(IEnumerable<RecordedSegment> segments) => segments.Select(s => Footage.EventInside(s));

    private static IEnumerable<RecordedEvent> AlertsOn(IEnumerable<RecordedSegment> segments) => segments.Select(s => Footage.EventInside(s) with { Alert = true });

    /// <summary>
    /// The gate: two days of main footage, all of it events (alerts on the older day, detections that did not alert on the newer),
    /// and ten days of regular sub footage. The yard: a locked megabyte it cannot give up, so the last resort decides: every main
    /// stream before any sub stream, oldest first.
    /// </summary>
    private static RetentionSnapshot GateAndLockedYard(out RecordedSegment[] alerts, out RecordedSegment[] detections)
    {
        RecordedSegment[] main = [.. Footage.Recording("gate", StreamRole.Main, 2, Ten, 1000)];
        alerts = [.. main.Where(s => Footage.AgeDays(s) > 1 - 1e-9).OrderBy(s => s.Id.StartUtc)];
        detections = [.. main.Where(s => Footage.AgeDays(s) < 1 - 1e-9).OrderBy(s => s.Id.StartUtc)];
        RecordedSegment[] sub = [.. Footage.Recording("gate", StreamRole.Sub, 10, Ten, 100)];
        RecordedSegment locked = Footage.AgedDays("yard", StreamRole.Sub, 0.5, 1_200_000);
        return Footage.Snapshot([.. main, .. sub, locked], [.. AlertsOn(alerts), .. EventsOn(detections)], [Footage.LockOn(locked)]);
    }

    [Fact]
    public void A_young_main_alert_segment_survives_while_other_main_footage_remains_and_no_sub_footage_goes_for_it()
    {
        RetentionSnapshot snapshot = GateAndLockedYard(out RecordedSegment[] alerts, out RecordedSegment[] detections);
        long limit = Total(snapshot) - 100_000;

        // Off, the last resort takes the oldest main footage: the alerts.
        RetentionPlan off = Footage.Plan(snapshot, Space(limit, share: 90));
        Assert.Equal(alerts.Take(100).Select(s => s.Id), off.Deletions.Select(d => d.Segment));

        RetentionPlan plan = Footage.Plan(snapshot, Space(limit, alertDays: 7, share: 90));

        // On, the detections go instead, as event footage: they get no such protection. No sub footage goes, and no alert.
        Assert.True(plan.Summary.BytesAfter <= limit);
        Assert.Equal(detections.Take(100).Select(s => s.Id), plan.Deletions.Select(d => d.Segment));
        Assert.All(plan.Deletions, deletion => Assert.Equal(FootageClass.Event, deletion.Class));
        Assert.DoesNotContain(plan.Alerts, alert => alert.Kind == RetentionAlertKind.AlertMinimumNotMet);
    }

    [Fact]
    public void A_young_main_alert_segment_goes_once_only_alerts_are_left_in_the_main_stream_and_the_alert_says_how_far_they_reach()
    {
        RetentionSnapshot snapshot = GateAndLockedYard(out RecordedSegment[] alerts, out RecordedSegment[] detections);
        long limit = Total(snapshot) - detections.Sum(s => s.SizeBytes) - 50_000;

        RetentionPlan plan = Footage.Plan(snapshot, Space(limit, alertDays: 7, share: 90));

        // Every detection, then the oldest fifty alerts: the main stream pays, and the sub stream keeps everything.
        Assert.True(plan.Summary.BytesAfter <= limit);
        Assert.Equal([.. detections.Select(s => s.Id), .. alerts.Take(50).Select(s => s.Id)], plan.Deletions.Select(d => d.Segment));
        RetentionAlert alert = Assert.Single(plan.Alerts, alert => alert.Kind == RetentionAlertKind.AlertMinimumNotMet);
        Assert.Equal("gate", alert.CameraId);
        Assert.Equal("retention.alert_hq_days", alert.Field);
        Assert.Equal(7, alert.MinimumDays);
        Assert.Equal(Footage.AgeDays(alerts[49]), alert.EventReachDays!.Value, 6);
    }

    [Fact]
    public void Under_fixed_days_main_alert_footage_outlasts_the_high_quality_days_up_to_the_alert_days()
    {
        // Fourteen days of high quality, events ten days; alerts kept thirty days in high quality.
        RecordedSegment alertMain = Footage.AgedDays("gate", StreamRole.Main, 20);
        RecordedSegment alertSub = Footage.AgedDays("gate", StreamRole.Sub, 20);
        RecordedSegment detectionMain = Footage.AgedDays("gate", StreamRole.Main, 21);
        RecordedSegment oldAlertMain = Footage.AgedDays("gate", StreamRole.Main, 31);
        RetentionSnapshot snapshot = Footage.Snapshot(
            [alertMain, alertSub, detectionMain, oldAlertMain],
            [Footage.EventInside(alertMain) with { Alert = true }, Footage.EventInside(detectionMain), Footage.EventInside(oldAlertMain) with { Alert = true }]);
        CameraRetention days = Footage.TieredCamera with { EventDays = 10 };

        RetentionPlan off = Footage.Plan(snapshot, Footage.Policy(days));
        RetentionPlan on = Footage.Plan(snapshot, Footage.Policy(days with { AlertHqDays = 30 }));

        Assert.Equal(new HashSet<SegmentId> { alertMain.Id, detectionMain.Id, oldAlertMain.Id }, off.Deletions.Select(d => d.Segment).ToHashSet());
        Assert.Equal(new HashSet<SegmentId> { detectionMain.Id, oldAlertMain.Id }, on.Deletions.Select(d => d.Segment).ToHashSet());
        Assert.All(on.Deletions, deletion => Assert.Equal(DeletionReason.Expired, deletion.Reason));
    }

    [Fact]
    public void A_removed_cameras_alert_footage_is_not_kept_longer_and_goes_first_for_space()
    {
        // The yard was removed: a day of young main alerts, with no settings left to keep them. The gate records regular footage.
        RecordedSegment[] yard = [.. Footage.Recording("yard", StreamRole.Main, 1, Ten, 1000)];
        RecordedSegment[] gate = [.. Footage.Recording("gate", StreamRole.Main, 2, Ten, 1000)];
        RetentionSnapshot snapshot = Footage.Snapshot([.. yard, .. gate], AlertsOn(yard));
        long limit = Total(snapshot) - 50_000;

        RetentionPlan plan = Footage.Plan(snapshot, Space(limit, alertDays: 7, share: 90) with { ConfiguredCameras = new HashSet<string> { "gate" } });

        Assert.True(plan.Summary.BytesAfter <= limit);
        Assert.Equal(yard.OrderBy(s => s.Id.StartUtc).Take(50).Select(s => s.Id), plan.Deletions.Select(d => d.Segment));
        Assert.DoesNotContain(plan.Alerts, alert => alert.Kind == RetentionAlertKind.AlertMinimumNotMet);
    }

    [Fact]
    public void Locked_footage_is_never_taken_even_when_the_minimum_cannot_be_met()
    {
        RecordedSegment[] main = [.. Footage.Recording("gate", StreamRole.Main, 1, Ten, 1000)];
        RecordedSegment locked = main.MinBy(s => s.Id.StartUtc);
        RetentionSnapshot snapshot = Footage.Snapshot(main, AlertsOn(main), [Footage.LockOn(locked)]);

        RetentionPlan plan = Footage.Plan(snapshot, Space(Total(snapshot) / 2, alertDays: 7, share: 90));

        Assert.NotEmpty(plan.Deletions);
        Assert.DoesNotContain(plan.Deletions, deletion => deletion.Segment == locked.Id);
    }

    [Theory]
    [InlineData(20, 5.0)]
    [InlineData(50, 6.5)]
    public void Event_footage_holds_at_most_the_share_of_the_streams_budget_and_the_oldest_beyond_it_counts_as_regular(int share, double protectedFrom)
    {
        // Ten days of main; events fill the band from 9 to 4 days old. The budget is half the footage, five days: a share of 20 % protects
        // the newest day of events (5 to 4 days old), a share of 50 % the newest two and a half days (6.5 to 4).
        RecordedSegment[] stream = [.. Footage.Recording("gate", StreamRole.Main, 10, Ten, 1000)];
        RecordedSegment[] events = [.. stream.Where(s => Footage.AgeDays(s) is > 4 and <= 9)];
        RetentionSnapshot snapshot = Footage.Snapshot(stream, EventsOn(events));
        long limit = Total(snapshot) / 2;

        RetentionPlan plan = Footage.Plan(snapshot, Space(limit, share: share));

        Assert.True(plan.Summary.BytesAfter <= limit);
        Dictionary<SegmentId, Deletion> gone = plan.Deletions.ToDictionary(d => d.Segment);
        RecordedSegment[] unprotected = [.. events.Where(s => Footage.AgeDays(s) > protectedFrom + 0.01)];
        Assert.NotEmpty(unprotected);
        Assert.All(unprotected, s => Assert.Equal(FootageClass.Regular, gone[s.Id].Class));
        Assert.All(
            events.Where(s => Footage.AgeDays(s) < protectedFrom - 0.01 && gone.ContainsKey(s.Id)),
            s => Assert.Equal(FootageClass.Event, gone[s.Id].Class));
    }

    [Fact]
    public void The_share_wins_over_the_alert_days_and_the_alert_says_the_minimum_was_not_met()
    {
        // Every main segment is a young alert, and the share protects only a fifth of the budget.
        RecordedSegment[] main = [.. Footage.Recording("gate", StreamRole.Main, 2, Ten, 1000)];
        RecordedSegment[] sub = [.. Footage.Recording("gate", StreamRole.Sub, 2, Ten, 100)];
        RetentionSnapshot snapshot = Footage.Snapshot([.. main, .. sub], AlertsOn(main));
        long limit = Total(snapshot) * 3 / 4;

        RetentionPlan plan = Footage.Plan(snapshot, Space(limit, alertDays: 7, share: 20, highQualityShare: 90));

        Assert.True(plan.Summary.BytesAfter <= limit);
        Assert.Contains(plan.Deletions, deletion => deletion.Segment.Stream == StreamRole.Main && deletion.Class == FootageClass.Regular);
        Assert.Contains(plan.Alerts, alert => alert.Kind == RetentionAlertKind.AlertMinimumNotMet && alert.CameraId == "gate");
    }

    [Fact]
    public void Event_days_turns_older_event_footage_into_regular_footage_under_the_space_strategy()
    {
        RecordedSegment[] stream = [.. Footage.Recording("gate", StreamRole.Main, 10, Ten, 1000)];
        RecordedSegment oldest = stream.MinBy(s => s.Id.StartUtc);
        RetentionSnapshot snapshot = Footage.Snapshot(stream, [Footage.EventInside(oldest)]);

        RetentionPlan kept = Footage.Plan(snapshot, Space(Total(snapshot) - 20_000));
        RetentionPlan plan = Footage.Plan(snapshot, Space(Total(snapshot) - 20_000, eventDays: 5));

        Assert.DoesNotContain(kept.Deletions, deletion => deletion.Segment == oldest.Id);
        Assert.Equal(oldest.Id, plan.Deletions[0].Segment);
        Assert.Equal(FootageClass.Regular, plan.Deletions[0].Class);
        Assert.Equal(20, plan.Deletions.Count);
    }

    [Fact]
    public void Event_days_never_expires_anything_under_the_space_strategy()
    {
        RecordedSegment[] stream = [.. Footage.Recording("gate", StreamRole.Main, 10, Ten, 1000)];
        RetentionSnapshot snapshot = Footage.Snapshot(stream, AlertsOn(stream));

        RetentionPlan plan = Footage.Plan(snapshot, Space(Total(snapshot) * 2, eventDays: 1, alertDays: 1));

        Assert.Empty(plan.Deletions);
        Assert.Empty(plan.Alerts);
    }

    [Theory]
    [InlineData(true, 10, false)]
    [InlineData(true, 5, true)]
    [InlineData(false, 10, true)]
    public void The_twice_as_old_exception_never_takes_alert_footage_under_the_alert_days(bool alert, double alertDays, bool takenFirst)
    {
        // An event seven days old, and regular footage from three days old on: seven is more than twice three.
        RecordedSegment eventful = Footage.AgedDays("gate", StreamRole.Main, 7, 1000);
        RecordedSegment[] recent = [.. Footage.Recording("gate", StreamRole.Main, 3, Ten, 1000)];
        RetentionSnapshot snapshot = Footage.Snapshot([eventful, .. recent], [Footage.EventInside(eventful) with { Alert = alert }]);

        RetentionPlan plan = Footage.Plan(snapshot, Space(Total(snapshot) - 1500, alertDays: alertDays));

        Assert.Equal(2, plan.Deletions.Count);
        Assert.Equal(takenFirst, plan.Deletions[0].Segment == eventful.Id);
        Assert.Equal(takenFirst, plan.Deletions.Any(deletion => deletion.Segment == eventful.Id));
    }

    [Fact]
    public void Off_and_a_share_of_half_plan_exactly_as_a_policy_that_does_not_name_them_even_with_alerts_and_a_clock_ahead()
    {
        RetentionSnapshot gate = GateAndLockedYard(out _, out _);

        // Footage stamped after now, by a camera clock that runs ahead, is young by any measure.
        RecordedSegment aheadMain = Footage.AgedDays("gate", StreamRole.Main, -0.5, 1000);
        RecordedSegment aheadSub = Footage.AgedDays("gate", StreamRole.Sub, -0.5, 100);
        RetentionSnapshot snapshot = gate with
        {
            Segments = [.. gate.Segments, aheadMain, aheadSub],
            Events = [.. gate.Events, Footage.EventInside(aheadMain) with { Alert = true }],
        };
        long limit = Total(snapshot) - 100_000;
        RetentionPolicy named = Space(limit);
        RetentionPolicy unnamed = named with
        {
            Global = new CameraRetention
            {
                TotalDays = named.Global.TotalDays,
                Tiered = named.Global.Tiered,
                HighQualityDays = named.Global.HighQualityDays,
                EventDays = named.Global.EventDays,
                HighQualityShare = named.Global.HighQualityShare,
                QualitySplit = named.Global.QualitySplit,
            },
        };

        Footage.AssertSamePlan(Footage.Plan(snapshot, unnamed), Footage.Plan(snapshot, named));
        Assert.DoesNotContain(Footage.Plan(snapshot, named).Alerts, alert => alert.Kind == RetentionAlertKind.AlertMinimumNotMet);
    }

    [Fact]
    public void Under_fixed_days_the_alert_days_at_zero_and_the_share_change_nothing()
    {
        RecordedSegment[] main = [.. Footage.Recording("gate", StreamRole.Main, 3, Ten, 1000)];
        RecordedSegment[] sub = [.. Footage.Recording("gate", StreamRole.Sub, 3, Ten, 100)];
        RetentionSnapshot snapshot = Footage.Snapshot([.. main, .. sub], AlertsOn(main.Take(100)));
        long limit = Total(snapshot) / 2;
        RetentionPolicy days = Footage.Policy(Footage.TieredCamera with { HighQualityDays = 1 }, limit);

        RetentionPlan plain = Footage.Plan(snapshot, days);
        RetentionPlan named = Footage.Plan(snapshot, days with { Global = days.Global with { AlertHqDays = 0, EventShare = 10 } });
        RetentionPlan broken = Footage.Plan(snapshot, days with { Global = days.Global with { EventShare = 0 } });

        Footage.AssertSamePlan(plain, named);
        Footage.AssertSamePlan(plain, broken);
    }

    [Theory]
    [InlineData(RetentionStrategy.Space, -1, 50, "retention.alert_hq_days")]
    [InlineData(RetentionStrategy.Space, 3651, 50, "retention.alert_hq_days")]
    [InlineData(RetentionStrategy.Space, double.NaN, 50, "retention.alert_hq_days")]
    [InlineData(RetentionStrategy.Days, -1, 50, "retention.alert_hq_days")]
    [InlineData(RetentionStrategy.Days, double.NaN, 50, "retention.alert_hq_days")]
    [InlineData(RetentionStrategy.Space, 7, 9, "retention.event_share")]
    [InlineData(RetentionStrategy.Space, 7, 91, "retention.event_share")]
    public void Alert_days_or_a_share_out_of_range_is_an_invalid_policy_that_deletes_nothing(RetentionStrategy strategy, double alertDays, int share, string field)
    {
        RecordedSegment[] stream = [.. Footage.Recording("gate", StreamRole.Main, 2, Ten, 1000)];
        RetentionSnapshot snapshot = Footage.Snapshot(stream);

        RetentionPlan plan = Footage.Plan(snapshot, Space(Total(snapshot) / 2, alertDays: alertDays, share: share) with { Strategy = strategy });

        Assert.Empty(plan.Deletions);
        RetentionAlert alert = Assert.Single(plan.Alerts);
        Assert.Equal(RetentionAlertKind.PolicyInvalid, alert.Kind);
        Assert.Equal(field, alert.Field);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(3650, 90)]
    public void The_ends_of_the_ranges_are_valid(double alertDays, int share)
    {
        RetentionSnapshot snapshot = Footage.Snapshot(Footage.Recording("gate", StreamRole.Main, 2, Ten, 1000));

        RetentionPlan plan = Footage.Plan(snapshot, Space(long.MaxValue, alertDays: alertDays, share: share));

        Assert.DoesNotContain(plan.Alerts, alert => alert.Kind == RetentionAlertKind.PolicyInvalid);
    }
}
