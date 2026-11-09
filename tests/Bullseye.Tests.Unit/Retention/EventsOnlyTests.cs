using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>
/// The Events only recording mode (<c>recording.mode</c>): continuous recording whose regular footage, footage no kept event's padded range
/// overlaps, is held only for <c>events.hold_window</c>; the footage of kept events is kept as retention says, whatever the event mode.
/// </summary>
public class EventsOnlyTests
{
    private static readonly TimeSpan Hold = TimeSpan.FromMinutes(10);

    /// <summary>Events only since long before any footage of these tests.</summary>
    private static readonly CameraRetention EventsOnly = Footage.Camera with { EventsOnlyHold = Hold, EventsOnlySince = DateTimeOffset.MinValue };

    /// <summary>The gate camera with its own retention, as the control plane sends a camera in Events only; the global retention is Always.</summary>
    private static RetentionPolicy Gate(CameraRetention gate) => Footage.Policy(Footage.Camera, long.MaxValue, ("gate", gate));

    private static bool Deleted(RetentionPlan plan, RecordedSegment segment) => plan.Deletions.Any(deletion => deletion.Segment == segment.Id);

    [Fact]
    public void Segments_overlapping_the_padded_event_survive_and_the_rest_expire_after_the_hold_window()
    {
        // An event 20 to 30 s into a minute, padded by 5 s before and 10 s after: the segments just before and after it are not touched.
        RecordedSegment eventful = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromHours(2));
        RecordedSegment before = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromHours(2) + Footage.Minute);
        RecordedSegment after = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromHours(2) - Footage.Minute);
        RecordedSegment young = Footage.Aged("gate", StreamRole.Main, Hold - TimeSpan.FromSeconds(1));
        RecordedSegment due = Footage.Aged("gate", StreamRole.Sub, Hold);
        RetentionSnapshot snapshot = Footage.Snapshot([eventful, before, after, young, due], [Footage.EventInside(eventful)]);

        RetentionPlan plan = Footage.Plan(snapshot, Gate(EventsOnly));

        Assert.False(Deleted(plan, eventful));
        Assert.False(Deleted(plan, young));
        Assert.Equal(new HashSet<SegmentId> { before.Id, after.Id, due.Id }, plan.Deletions.Select(deletion => deletion.Segment).ToHashSet());
        Assert.All(plan.Deletions, deletion => Assert.Equal((DeletionReason.Expired, FootageClass.Regular), (deletion.Reason, deletion.Class)));
    }

    [Fact]
    public void The_pre_roll_and_post_roll_of_the_event_reach_into_the_neighbouring_segments()
    {
        // An event that starts 2 s into a segment, with 5 s of pre-roll, reaches back into the segment before it.
        RecordedSegment eventful = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromHours(2));
        RecordedSegment before = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromHours(2) + Footage.Minute);
        var early = new RecordedEvent("gate", eventful.Id.StartUtc.AddSeconds(2), eventful.Id.StartUtc.AddSeconds(4), true, Footage.PreRoll, Footage.PostRoll);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([eventful, before], [early]), Gate(EventsOnly));

        Assert.Empty(plan.Deletions);
    }

    [Fact]
    public void A_per_camera_override_beats_the_global_value()
    {
        RecordedSegment gate = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromHours(1));
        RecordedSegment yard = Footage.Aged("yard", StreamRole.Main, TimeSpan.FromHours(1));
        RecordedSegment porch = Footage.Aged("porch", StreamRole.Main, TimeSpan.FromHours(1));
        RetentionSnapshot snapshot = Footage.Snapshot([gate, yard, porch]);

        // The control plane resolves the layers and sends each camera its own. Globally Always with only the yard in Events only; then
        // globally Events only with the porch's own Always, and the gate an hour and a half.
        RetentionPlan yardOnly = Footage.Plan(snapshot, Footage.Policy(Footage.Camera, long.MaxValue, ("yard", EventsOnly), ("gate", Footage.Camera), ("porch", Footage.Camera)));
        RetentionPlan allButPorch = Footage.Plan(snapshot, Footage.Policy(
            Footage.Camera, long.MaxValue, ("yard", EventsOnly), ("porch", Footage.Camera), ("gate", EventsOnly with { EventsOnlyHold = TimeSpan.FromMinutes(90) })));

        Assert.Equal([yard.Id], yardOnly.Deletions.Select(deletion => deletion.Segment));
        Assert.Equal([yard.Id], allButPorch.Deletions.Select(deletion => deletion.Segment));
    }

    [Fact]
    public void Footage_recorded_before_the_switch_keeps_its_retention_and_only_footage_from_the_switch_on_is_cut()
    {
        // Seven days of regular footage, then the switch an hour ago: nothing of the seven days goes, the hour's footage past the hold does.
        RecordedSegment[] week = [.. Enumerable.Range(1, 7).Select(days => Footage.AgedDays("gate", StreamRole.Main, days))];
        RecordedSegment straddling = Footage.Segment("gate", StreamRole.Main, Footage.Now - TimeSpan.FromHours(1) - TimeSpan.FromSeconds(30));
        RecordedSegment since = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromMinutes(30));
        RecordedSegment young = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromMinutes(5));
        RetentionSnapshot snapshot = Footage.Snapshot([.. week, straddling, since, young]);

        RetentionPlan plan = Footage.Plan(snapshot, Gate(EventsOnly with { EventsOnlySince = Footage.Now - TimeSpan.FromHours(1) }));

        Assert.Equal([since.Id], plan.Deletions.Select(deletion => deletion.Segment));
    }

    [Fact]
    public void A_hold_without_a_switch_time_cuts_nothing()
    {
        RecordedSegment segment = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromHours(3));

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([segment]), Gate(EventsOnly with { EventsOnlySince = null }));

        Assert.Empty(plan.Deletions);
    }

    [Fact]
    public void A_camera_not_in_the_configuration_never_takes_a_hold_from_the_global_retention()
    {
        // A removed (or refused) camera has no kept set: a hold on the global retention would cut its event footage too.
        RecordedSegment removed = Footage.Aged("shed", StreamRole.Main, TimeSpan.FromHours(3));
        RecordedSegment gate = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromHours(3));

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([removed, gate]), Footage.Policy(EventsOnly, long.MaxValue, ("gate", Footage.Camera)));

        Assert.Empty(plan.Deletions);
    }

    [Fact]
    public void A_late_event_within_the_hold_window_keeps_its_footage()
    {
        // Server analysis finds something in footage nine minutes old: by the next pass, past the hold, the event is there and keeps it.
        RecordedSegment segment = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromMinutes(9));
        RetentionSnapshot before = Footage.Snapshot([segment]);
        RetentionSnapshot after = Footage.Snapshot([segment], [Footage.EventInside(segment)]);

        RetentionPlan early = Footage.Plan(before, Gate(EventsOnly));
        RetentionPlan later = Footage.Plan(after, Gate(EventsOnly), Footage.Now + TimeSpan.FromMinutes(5));

        Assert.Empty(early.Deletions);
        Assert.Empty(later.Deletions);
    }

    [Fact]
    public void Event_footage_is_kept_for_the_regular_days_when_the_event_mode_is_off()
    {
        RecordedSegment kept = Footage.AgedDays("gate", StreamRole.Main, 29);
        RecordedSegment due = Footage.AgedDays("gate", StreamRole.Sub, 30);
        RetentionSnapshot snapshot = Footage.Snapshot([kept, due], [Footage.EventInside(kept), Footage.EventInside(due)]);

        RetentionPlan plan = Footage.Plan(snapshot, Gate(EventsOnly with { EventMode = EventFootageMode.Off }));

        Assert.Equal([due.Id], plan.Deletions.Select(deletion => deletion.Segment));
    }

    [Fact]
    public void Event_footage_is_kept_for_its_event_days_in_the_days_mode()
    {
        RecordedSegment segment = Footage.AgedDays("gate", StreamRole.Main, 50);
        RetentionSnapshot snapshot = Footage.Snapshot([segment], [Footage.EventInside(segment)]);

        RetentionPlan plan = Footage.Plan(snapshot, Gate(Footage.KeepingEvents(EventsOnly, days: 60)));

        Assert.Empty(plan.Deletions);
    }

    [Fact]
    public void Locked_footage_is_never_cut_at_the_hold_window()
    {
        RecordedSegment segment = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromHours(3));

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([segment], locked: [Footage.LockOn(segment)]), Gate(EventsOnly));

        Assert.Empty(plan.Deletions);
    }

    [Fact]
    public void The_hold_window_applies_under_the_space_strategy_too()
    {
        RecordedSegment segment = Footage.Aged("gate", StreamRole.Sub, TimeSpan.FromHours(1));
        RetentionPolicy space = Gate(EventsOnly) with { Strategy = RetentionStrategy.Space };

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([segment]), space);

        Deletion gone = Assert.Single(plan.Deletions);
        Assert.Equal((segment.Id, DeletionReason.Expired), (gone.Segment, gone.Reason));
    }

    [Fact]
    public void Always_and_never_cameras_are_planned_as_before()
    {
        // No hold: the same plan as the camera had before Events only existed, for an Always camera and a Never one (whose old footage ages out).
        RecordedSegment young = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromHours(1));
        RecordedSegment old = Footage.AgedDays("gate", StreamRole.Sub, 31);
        RetentionSnapshot snapshot = Footage.Snapshot([young, old]);

        RetentionPlan plan = Footage.Plan(snapshot, Footage.Policy(Footage.Camera));

        Assert.Equal([old.Id], plan.Deletions.Select(deletion => deletion.Segment));
        Assert.Null(Footage.Camera.EventsOnlyHold);
    }

    [Fact]
    public void Switching_back_to_always_deletes_nothing_beyond_what_was_already_due()
    {
        // Under Events only these would go at the next pass; switched back to Always first, only what is past its days goes.
        RecordedSegment held = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromHours(5));
        RecordedSegment past = Footage.AgedDays("gate", StreamRole.Main, 30);
        RetentionSnapshot snapshot = Footage.Snapshot([held, past]);

        RetentionPlan eventsOnly = Footage.Plan(snapshot, Gate(EventsOnly));
        RetentionPlan always = Footage.Plan(snapshot, Gate(EventsOnly with { EventsOnlyHold = null }));

        Assert.Equal(2, eventsOnly.Deletions.Count);
        Assert.Equal([past.Id], always.Deletions.Select(deletion => deletion.Segment));
    }

    [Fact]
    public void A_hold_of_zero_cuts_regular_footage_at_the_next_pass()
    {
        RecordedSegment segment = Footage.Aged("gate", StreamRole.Main, TimeSpan.Zero);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([segment]), Gate(EventsOnly with { EventsOnlyHold = TimeSpan.Zero }));

        Assert.Single(plan.Deletions);
    }

    [Fact]
    public void A_negative_hold_is_an_invalid_policy_that_deletes_nothing()
    {
        RecordedSegment segment = Footage.AgedDays("gate", StreamRole.Main, 40);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([segment]), Gate(EventsOnly with { EventsOnlyHold = TimeSpan.FromSeconds(-1) }));

        Assert.Empty(plan.Deletions);
        Assert.Equal("cameras[gate].events.hold_window", Assert.Single(plan.Alerts, alert => alert.Kind == RetentionAlertKind.PolicyInvalid).Field);
    }
}
