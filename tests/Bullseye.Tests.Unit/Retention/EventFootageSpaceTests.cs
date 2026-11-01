using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>
/// Event footage under the space strategy: the high-quality minimum (<c>retention.event_hq_min_days</c>), the share event footage may
/// hold (<c>retention.event_share</c>) and <c>retention.event_days</c>, which turns older event footage into regular footage.
/// </summary>
public class EventFootageSpaceTests
{
    private static readonly TimeSpan Ten = TimeSpan.FromMinutes(10);

    private static RetentionPolicy Space(long limit, double minimum = 0, int share = 50, double? eventDays = null, int highQualityShare = 50) =>
        Footage.Policy(
            Footage.Camera with
            {
                HighQualityShare = highQualityShare,
                QualitySplit = QualitySplit.Space,
                EventHqMinDays = minimum,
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

    /// <summary>
    /// The gate: a day of main footage, all of it events, and ten days of regular sub footage. The yard: a locked megabyte it cannot
    /// give up, so the planner falls back to the last resort, which takes every main stream before any sub stream.
    /// </summary>
    private static RetentionSnapshot GateAndLockedYard(out RecordedSegment[] main, out RecordedSegment[] sub, bool subEvents = false)
    {
        main = [.. Footage.Recording("gate", StreamRole.Main, 1, Ten, 1000)];
        sub = [.. Footage.Recording("gate", StreamRole.Sub, 10, Ten, 100)];
        RecordedSegment locked = Footage.AgedDays("yard", StreamRole.Sub, 0.5, 1_000_000);
        return Footage.Snapshot([.. main, .. sub, locked], [.. EventsOn(main), .. subEvents ? EventsOn(sub) : []], [Footage.LockOn(locked)]);
    }

    [Fact]
    public void A_young_main_event_segment_survives_while_the_camera_has_regular_sub_footage_that_can_go_instead()
    {
        RetentionSnapshot snapshot = GateAndLockedYard(out _, out _);
        long limit = Total(snapshot) - 100_000;

        // Without the minimum the last resort takes the gate's main stream first, events and all.
        RetentionPlan before = Footage.Plan(snapshot, Space(limit, share: 90));
        Assert.Contains(before.Deletions, deletion => deletion.Segment.Stream == StreamRole.Main);

        RetentionPlan plan = Footage.Plan(snapshot, Space(limit, minimum: 7, share: 90));

        Assert.True(plan.Summary.BytesAfter <= limit);
        Assert.All(plan.Deletions, deletion =>
        {
            Assert.Equal(StreamRole.Sub, deletion.Segment.Stream);
            Assert.Equal(FootageClass.Regular, deletion.Class);
        });
        Assert.DoesNotContain(plan.Alerts, alert => alert.Kind == RetentionAlertKind.EventMinimumNotMet);
    }

    [Fact]
    public void A_young_main_event_segment_goes_once_only_events_are_left_and_the_alert_says_how_far_event_footage_reaches()
    {
        RetentionSnapshot snapshot = GateAndLockedYard(out RecordedSegment[] main, out RecordedSegment[] sub);

        // An event covers both streams, so the sub footage of the last day is event footage too: the regular sub footage is the
        // older nine days. Ask for that and fifty main segments more.
        long subRegular = sub.Where(s => Footage.AgeDays(s) > 1 - 1e-9).Sum(s => s.SizeBytes);
        long limit = Total(snapshot) - subRegular - 50_000;

        RetentionPlan plan = Footage.Plan(snapshot, Space(limit, minimum: 7, share: 90));

        Assert.True(plan.Summary.BytesAfter <= limit);
        Deletion[] gone = [.. plan.Deletions.Where(d => d.Segment.Stream == StreamRole.Main)];
        Assert.Equal(50, gone.Length);

        // The oldest main footage, as event footage, and only after the regular sub footage.
        Assert.Equal(main.OrderBy(s => s.Id.StartUtc).Take(50).Select(s => s.Id), gone.Select(d => d.Segment));
        Assert.All(gone, deletion => Assert.Equal(FootageClass.Event, deletion.Class));
        int firstMain = plan.Deletions.ToList().FindIndex(d => d.Segment.Stream == StreamRole.Main);
        Assert.All(plan.Deletions.Take(firstMain), deletion => Assert.Equal(StreamRole.Sub, deletion.Segment.Stream));

        RetentionAlert alert = Assert.Single(plan.Alerts, alert => alert.Kind == RetentionAlertKind.EventMinimumNotMet);
        Assert.Equal("gate", alert.CameraId);
        Assert.Equal("retention.event_hq_min_days", alert.Field);
        Assert.Equal(7, alert.MinimumDays);
        RecordedSegment newestGone = main.OrderBy(s => s.Id.StartUtc).ElementAt(49);
        Assert.Equal(Footage.AgeDays(newestGone), alert.EventReachDays!.Value, 6);
    }

    [Fact]
    public void Sub_event_footage_is_not_regular_footage_so_it_does_not_hold_back_the_young_main_events()
    {
        RetentionSnapshot snapshot = GateAndLockedYard(out _, out _, subEvents: true);

        RetentionPlan plan = Footage.Plan(snapshot, Space(Total(snapshot) - 100_000, minimum: 7, share: 90));

        // With no regular footage on the camera, the last resort's order stands: main before sub.
        Assert.All(plan.Deletions, deletion => Assert.Equal(StreamRole.Main, deletion.Segment.Stream));
        Assert.Contains(plan.Alerts, alert => alert.Kind == RetentionAlertKind.EventMinimumNotMet && alert.CameraId == "gate");
    }

    [Fact]
    public void The_minimum_holds_on_the_camera_it_belongs_to_and_does_not_take_another_cameras_regular_footage()
    {
        // The yard: a day of young main events and nothing regular. The gate: half a day of regular main footage, younger than the
        // yard's oldest. The lot: a locked megabyte, so the last resort decides.
        RecordedSegment[] yard = [.. Footage.Recording("yard", StreamRole.Main, 1, Ten, 1000)];
        RecordedSegment[] gate = [.. Footage.Recording("gate", StreamRole.Main, 0.5, Ten, 1000)];
        RecordedSegment locked = Footage.AgedDays("lot", StreamRole.Sub, 0.5, 1_000_000);
        RetentionSnapshot snapshot = Footage.Snapshot([.. yard, .. gate, locked], EventsOn(yard), [Footage.LockOn(locked)]);
        long limit = Total(snapshot) - 50_000;

        RetentionPlan without = Footage.Plan(snapshot, Space(limit, share: 90));
        RetentionPlan plan = Footage.Plan(snapshot, Space(limit, minimum: 7, share: 90));

        // The yard has no regular footage that could go instead, so the minimum changes nothing: the same plan, and the alert.
        Assert.Equal(without.Deletions, plan.Deletions);
        Assert.Equal(50, plan.Deletions.Count);
        Assert.All(plan.Deletions, deletion => Assert.Equal("yard", deletion.Segment.CameraId));
        Assert.Contains(plan.Alerts, alert => alert.Kind == RetentionAlertKind.EventMinimumNotMet && alert.CameraId == "yard");
        Assert.DoesNotContain(plan.Alerts, alert => alert.Kind == RetentionAlertKind.EventMinimumNotMet && alert.CameraId == "gate");
    }

    [Fact]
    public void A_camera_the_window_does_not_show_whole_keeps_its_young_main_events_whatever_the_window_holds()
    {
        // The window holds only the gate's young main events; its sub stream was not read to the end, so regular footage may lie outside.
        RecordedSegment[] main = [.. Footage.Recording("gate", StreamRole.Main, 1, Ten, 1000)];
        RetentionSnapshot window = Footage.Snapshot(main, EventsOn(main)) with
        {
            Streams =
            [
                new StreamFigure("gate", StreamRole.Main) { UsedBytes = 144_000, Bytes24h = 144_000, Span24h = TimeSpan.FromDays(1), NewestEndUtc = Footage.Now },
                new StreamFigure("gate", StreamRole.Sub) { UsedBytes = 500_000, Bytes24h = 50_000, Span24h = TimeSpan.FromDays(1), NewestEndUtc = Footage.Now },
            ],
            OutsideBytes = 500_000,
        };
        long limit = Total(window) + 500_000 - 50_000;

        RetentionPlan shown = Footage.Plan(window, Space(limit, minimum: 7, share: 90));
        RetentionPlan partly = Footage.Plan(window with { PartlyShownCameras = new HashSet<string> { "gate" } }, Space(limit, minimum: 7, share: 90));

        Assert.Contains(shown.Deletions, deletion => deletion.Segment.Stream == StreamRole.Main);
        Assert.Empty(partly.Deletions);
        Assert.DoesNotContain(partly.Alerts, alert => alert.Kind == RetentionAlertKind.EventMinimumNotMet);
    }

    [Fact]
    public void Locked_footage_is_never_taken_even_when_the_minimum_cannot_be_met()
    {
        RecordedSegment[] main = [.. Footage.Recording("gate", StreamRole.Main, 1, Ten, 1000)];
        RecordedSegment locked = main.MinBy(s => s.Id.StartUtc);
        RetentionSnapshot snapshot = Footage.Snapshot(main, EventsOn(main), [Footage.LockOn(locked)]);

        RetentionPlan plan = Footage.Plan(snapshot, Space(Total(snapshot) / 2, minimum: 7, share: 90));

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
    public void The_share_wins_over_the_minimum_and_the_alert_says_the_minimum_was_not_met()
    {
        // Every main segment is an event under the minimum, and the share protects only a fifth of the budget.
        RecordedSegment[] main = [.. Footage.Recording("gate", StreamRole.Main, 2, Ten, 1000)];
        RecordedSegment[] sub = [.. Footage.Recording("gate", StreamRole.Sub, 2, Ten, 100)];
        RetentionSnapshot snapshot = Footage.Snapshot([.. main, .. sub], EventsOn(main));
        long limit = Total(snapshot) * 3 / 4;

        RetentionPlan plan = Footage.Plan(snapshot, Space(limit, minimum: 7, share: 20, highQualityShare: 90));

        Assert.True(plan.Summary.BytesAfter <= limit);
        Assert.Contains(plan.Deletions, deletion => deletion.Segment.Stream == StreamRole.Main && deletion.Class == FootageClass.Regular);
        Assert.Contains(plan.Alerts, alert => alert.Kind == RetentionAlertKind.EventMinimumNotMet && alert.CameraId == "gate");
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
        RetentionSnapshot snapshot = Footage.Snapshot(stream, EventsOn(stream));

        RetentionPlan plan = Footage.Plan(snapshot, Space(Total(snapshot) * 2, eventDays: 1, minimum: 1));

        Assert.Empty(plan.Deletions);
        Assert.Empty(plan.Alerts);
    }

    [Fact]
    public void The_twice_as_old_exception_never_takes_event_footage_under_the_minimum()
    {
        // An event seven days old, and regular footage from three days old on: seven is more than twice three.
        RecordedSegment eventful = Footage.AgedDays("gate", StreamRole.Main, 7, 1000);
        RecordedSegment[] recent = [.. Footage.Recording("gate", StreamRole.Main, 3, Ten, 1000)];
        RetentionSnapshot snapshot = Footage.Snapshot([eventful, .. recent], [Footage.EventInside(eventful)]);
        long limit = Total(snapshot) - 1500;

        RetentionPlan under = Footage.Plan(snapshot, Space(limit, minimum: 10));
        RetentionPlan past = Footage.Plan(snapshot, Space(limit, minimum: 5));

        Assert.DoesNotContain(under.Deletions, deletion => deletion.Segment == eventful.Id);
        Assert.Equal(2, under.Deletions.Count);
        Assert.Equal(eventful.Id, past.Deletions[0].Segment);
    }

    [Fact]
    public void A_minimum_of_zero_and_a_share_of_half_plan_exactly_as_a_policy_that_does_not_name_them()
    {
        RetentionSnapshot snapshot = GateAndLockedYard(out _, out _);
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
    }

    [Fact]
    public void Under_fixed_days_the_minimum_and_the_share_are_not_read()
    {
        RecordedSegment[] main = [.. Footage.Recording("gate", StreamRole.Main, 3, Ten, 1000)];
        RecordedSegment[] sub = [.. Footage.Recording("gate", StreamRole.Sub, 3, Ten, 100)];
        RetentionSnapshot snapshot = Footage.Snapshot([.. main, .. sub], EventsOn(main.Take(100)));
        long limit = Total(snapshot) / 2;
        RetentionPolicy days = Footage.Policy(Footage.Camera, limit);

        RetentionPlan plain = Footage.Plan(snapshot, days);
        RetentionPlan named = Footage.Plan(snapshot, days with { Global = Footage.Camera with { EventHqMinDays = 30, EventShare = 10 } });
        RetentionPlan broken = Footage.Plan(snapshot, days with { Global = Footage.Camera with { EventHqMinDays = double.NaN, EventShare = 0 } });

        Footage.AssertSamePlan(plain, named);
        Footage.AssertSamePlan(plain, broken);
    }

    [Theory]
    [InlineData(-1, 50, "retention.event_hq_min_days")]
    [InlineData(3651, 50, "retention.event_hq_min_days")]
    [InlineData(double.NaN, 50, "retention.event_hq_min_days")]
    [InlineData(7, 9, "retention.event_share")]
    [InlineData(7, 91, "retention.event_share")]
    public void An_event_minimum_or_share_out_of_range_under_the_space_strategy_is_an_invalid_policy_that_deletes_nothing(double minimum, int share, string field)
    {
        RecordedSegment[] stream = [.. Footage.Recording("gate", StreamRole.Main, 2, Ten, 1000)];
        RetentionSnapshot snapshot = Footage.Snapshot(stream);

        RetentionPlan plan = Footage.Plan(snapshot, Space(Total(snapshot) / 2, minimum: minimum, share: share));

        Assert.Empty(plan.Deletions);
        RetentionAlert alert = Assert.Single(plan.Alerts);
        Assert.Equal(RetentionAlertKind.PolicyInvalid, alert.Kind);
        Assert.Equal(field, alert.Field);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(3650, 90)]
    public void The_ends_of_the_ranges_are_valid(double minimum, int share)
    {
        RetentionSnapshot snapshot = Footage.Snapshot(Footage.Recording("gate", StreamRole.Main, 2, Ten, 1000));

        RetentionPlan plan = Footage.Plan(snapshot, Space(long.MaxValue, minimum: minimum, share: share));

        Assert.DoesNotContain(plan.Alerts, alert => alert.Kind == RetentionAlertKind.PolicyInvalid);
    }
}
