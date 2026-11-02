using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>What goes when space does not matter: targets per stream, event footage, locked footage.</summary>
public class ExpiryTests
{
    private static readonly TimeSpan Tick = TimeSpan.FromTicks(1);

    private static Deletion Expired(RecordedSegment segment, FootageClass footage = FootageClass.Regular) =>
        new(segment.Id, segment.SizeBytes, footage, DeletionReason.Expired);

    [Fact]
    public void An_empty_snapshot_gives_an_empty_plan()
    {
        RetentionPlan plan = Footage.Plan(Footage.Snapshot([]));

        Assert.Empty(plan.Deletions);
        Assert.Empty(plan.Alerts);
        Assert.Equal(0, plan.Summary.BytesBefore);
        Assert.Equal(0, plan.Summary.BytesAfter);
    }

    [Fact]
    public void Footage_is_kept_while_younger_than_the_total_age_and_goes_at_exactly_that_age()
    {
        RecordedSegment youngMain = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromDays(30) - Tick, 700);
        RecordedSegment youngSub = Footage.Aged("gate", StreamRole.Sub, TimeSpan.FromDays(30) - Tick, 70);
        RecordedSegment oldMain = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromDays(30), 500);
        RecordedSegment oldSub = Footage.Aged("gate", StreamRole.Sub, TimeSpan.FromDays(30), 50);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([youngMain, youngSub, oldMain, oldSub]));

        Assert.Equal([Expired(oldMain), Expired(oldSub)], plan.Deletions);
        Assert.Equal(1320, plan.Summary.BytesBefore);
        Assert.Equal(770, plan.Summary.BytesAfter);
        Assert.Null(plan.Summary.CutoffAgeDays);
        Assert.Null(plan.Summary.EventCutoffAgeDays);
    }

    [Fact]
    public void With_the_high_low_feature_on_main_goes_after_the_high_quality_days_and_sub_stays_for_the_total_age()
    {
        RecordedSegment youngMain = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromDays(14) - Tick);
        RecordedSegment oldMain = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromDays(14));
        RecordedSegment sub = Footage.Aged("gate", StreamRole.Sub, TimeSpan.FromDays(29));

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([youngMain, oldMain, sub]), Footage.Policy(Footage.KeepingEvents(Footage.TieredCamera)));

        Assert.Equal([Expired(oldMain)], plan.Deletions);
    }

    [Fact]
    public void A_camera_with_an_override_uses_it_whole_and_the_others_use_the_global_values()
    {
        RecordedSegment gate = Footage.AgedDays("gate", StreamRole.Sub, 8);
        RecordedSegment yard = Footage.AgedDays("yard", StreamRole.Sub, 8);
        RetentionPolicy policy = Footage.Policy(null, long.MaxValue, ("yard", Footage.Camera with { TotalDays = 7 }));

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([gate, yard]), policy);

        Assert.Equal([Expired(yard)], plan.Deletions);
    }

    [Fact]
    public void Expired_segments_are_listed_by_camera_then_main_before_sub_then_oldest_first()
    {
        RecordedSegment[] segments =
        [
            Footage.AgedDays("yard", StreamRole.Main, 40),
            Footage.AgedDays("gate", StreamRole.Sub, 50),
            Footage.AgedDays("gate", StreamRole.Sub, 60),
            Footage.AgedDays("gate", StreamRole.Main, 40),
        ];

        RetentionPlan plan = Footage.Plan(Footage.Snapshot(segments));

        Assert.Equal([Expired(segments[3]), Expired(segments[2]), Expired(segments[1]), Expired(segments[0])], plan.Deletions);
    }

    [Fact]
    public void Event_footage_is_kept_in_both_streams_until_the_event_age_whatever_the_high_low_feature_says()
    {
        CameraRetention camera = Footage.KeepingEvents(Footage.TieredCamera, 60);
        RecordedSegment eventMain = Footage.AgedDays("gate", StreamRole.Main, 45);
        RecordedSegment eventSub = Footage.AgedDays("gate", StreamRole.Sub, 45);
        RecordedSegment plainMain = Footage.AgedDays("gate", StreamRole.Main, 20);
        RecordedSegment plainSub = Footage.AgedDays("gate", StreamRole.Sub, 44);
        RecordedSegment pastMain = Footage.AgedDays("gate", StreamRole.Main, 60);
        RecordedSegment pastSub = Footage.AgedDays("gate", StreamRole.Sub, 60);
        RecordedEvent[] events = [Footage.EventInside(eventMain), Footage.EventInside(pastMain)];

        RetentionPlan plan = Footage.Plan(
            Footage.Snapshot([eventMain, eventSub, plainMain, plainSub, pastMain, pastSub], events),
            Footage.Policy(camera));

        Assert.Equal(
            [Expired(pastMain, FootageClass.Event), Expired(plainMain), Expired(pastSub, FootageClass.Event), Expired(plainSub)],
            plan.Deletions);
    }

    [Fact]
    public void Event_days_equal_to_the_total_age_keep_event_footage_for_the_total_age_in_both_streams()
    {
        RecordedSegment eventMain = Footage.AgedDays("gate", StreamRole.Main, 29);
        RecordedSegment plainMain = Footage.AgedDays("gate", StreamRole.Main, 28);
        RecordedSegment pastMain = Footage.AgedDays("gate", StreamRole.Main, 30);
        RecordedEvent[] events = [Footage.EventInside(eventMain), Footage.EventInside(pastMain)];

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([eventMain, plainMain, pastMain], events), Footage.Policy(Footage.KeepingEvents(Footage.TieredCamera)));

        Assert.Equal([Expired(pastMain, FootageClass.Event), Expired(plainMain)], plan.Deletions);
    }

    [Fact]
    public void An_event_age_shorter_than_the_total_age_does_not_shorten_the_life_of_a_segment()
    {
        CameraRetention camera = Footage.KeepingEvents(Footage.TieredCamera, 7);
        RecordedSegment eventSub = Footage.AgedDays("gate", StreamRole.Sub, 20);
        RecordedSegment eventMain = Footage.AgedDays("gate", StreamRole.Main, 10);
        RecordedSegment pastMain = Footage.AgedDays("gate", StreamRole.Main, 14);
        RecordedEvent[] events = [Footage.EventInside(eventSub), Footage.EventInside(eventMain), Footage.EventInside(pastMain)];

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([eventSub, eventMain, pastMain], events), Footage.Policy(camera));

        Assert.Equal([Expired(pastMain, FootageClass.Event)], plan.Deletions);
    }

    [Fact]
    public void An_event_that_does_not_count_or_belongs_to_another_camera_protects_nothing()
    {
        RecordedSegment gate = Footage.AgedDays("gate", StreamRole.Main, 20);
        RecordedSegment yard = Footage.AgedDays("yard", StreamRole.Main, 20);
        RecordedEvent[] events = [Footage.EventInside(gate, counted: false), Footage.EventInside(gate) with { CameraId = "porch" }];

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([gate, yard], events), Footage.Policy(Footage.KeepingEvents(Footage.TieredCamera)));

        Assert.Equal([Expired(gate), Expired(yard)], plan.Deletions);
    }

    [Fact]
    public void A_segment_that_overlaps_the_protected_range_by_one_tick_is_event_footage_as_a_whole()
    {
        // Three main segments back to back, 20 days old, on a camera that keeps main for 14 days.
        DateTimeOffset start = Footage.Now.AddDays(-20);
        RecordedSegment before = Footage.Segment("gate", StreamRole.Main, start);
        RecordedSegment middle = Footage.Segment("gate", StreamRole.Main, start + Footage.Minute);
        RecordedSegment after = Footage.Segment("gate", StreamRole.Main, start + (2 * Footage.Minute));

        // The range reaches one tick back into the first segment and ends on the last instant before the third.
        DateTimeOffset eventStart = middle.Id.StartUtc + Footage.PreRoll - Tick;
        DateTimeOffset eventEnd = after.Id.StartUtc - Footage.PostRoll - Tick;
        var inside = new RecordedEvent("gate", eventStart, eventEnd, true, Footage.PreRoll, Footage.PostRoll);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([before, middle, after], [inside]), Footage.Policy(Footage.KeepingEvents(Footage.TieredCamera)));

        Assert.Equal([Expired(after)], plan.Deletions);
    }

    [Fact]
    public void Pre_roll_and_post_roll_alone_make_a_segment_event_footage_up_to_the_last_instant_of_the_range()
    {
        // Main is kept 14 days and these are 20 days old. The event itself lies between the two kept segments.
        DateTimeOffset start = Footage.Now.AddDays(-20);
        RecordedSegment preRolled = Footage.Segment("gate", StreamRole.Main, start);
        RecordedSegment postRolled = Footage.Segment("gate", StreamRole.Main, start + (3 * Footage.Minute));
        RecordedSegment beyond = Footage.Segment("gate", StreamRole.Main, start + (4 * Footage.Minute) + TimeSpan.FromTicks(1));
        var between = new RecordedEvent(
            "gate",
            start + Footage.Minute + Footage.PreRoll - Tick,
            start + (3 * Footage.Minute) - Footage.PostRoll,
            true,
            Footage.PreRoll,
            Footage.PostRoll);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([preRolled, postRolled, beyond], [between]), Footage.Policy(Footage.KeepingEvents(Footage.TieredCamera)));

        Assert.Equal([Expired(beyond)], plan.Deletions);
    }

    [Fact]
    public void A_range_that_starts_exactly_where_a_segment_ends_does_not_touch_it()
    {
        RecordedSegment segment = Footage.AgedDays("gate", StreamRole.Main, 20);
        DateTimeOffset segmentEnd = segment.Id.StartUtc + segment.Duration;
        var later = new RecordedEvent("gate", segmentEnd + Footage.PreRoll, segmentEnd.AddMinutes(1), true, Footage.PreRoll, Footage.PostRoll);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([segment], [later]), Footage.Policy(Footage.KeepingEvents(Footage.TieredCamera)));

        Assert.Equal([Expired(segment)], plan.Deletions);
    }

    [Fact]
    public void An_event_still_in_progress_protects_from_its_start_minus_pre_roll_up_to_now()
    {
        // Main is kept 14 days. The event began 20 days ago and has not ended.
        DateTimeOffset eventStart = Footage.Now.AddDays(-20);
        RecordedSegment before = Footage.Segment("gate", StreamRole.Main, eventStart - Footage.PreRoll - Footage.Minute);
        RecordedSegment preRoll = Footage.Segment("gate", StreamRole.Main, eventStart - Footage.PreRoll - Footage.Minute + Tick);
        RecordedSegment during = Footage.AgedDays("gate", StreamRole.Main, 15);
        var running = new RecordedEvent("gate", eventStart, null, true, Footage.PreRoll, Footage.PostRoll);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([before, preRoll, during], [running]), Footage.Policy(Footage.KeepingEvents(Footage.TieredCamera)));

        Assert.Equal([Expired(before)], plan.Deletions);
    }

    [Fact]
    public void An_event_still_in_progress_has_no_upper_end_and_covers_a_segment_stamped_after_now()
    {
        // "Now" is 16 days back, so the segment lies a day after it. The event is open, so it still covers the segment.
        DateTimeOffset now = Footage.Now.AddDays(-16);
        RecordedSegment afterNow = Footage.AgedDays("gate", StreamRole.Main, 15);
        var running = new RecordedEvent("gate", Footage.Now.AddDays(-20), null, true, Footage.PreRoll, Footage.PostRoll);
        RetentionSnapshot snapshot = Footage.Snapshot([afterNow], [running]);
        RetentionPolicy tight = Footage.Policy(Footage.KeepingEvents(Footage.TieredCamera), limit: 1);

        RetentionPlan plan = Footage.Plan(snapshot, tight, now);

        Assert.Equal([new Deletion(afterNow.Id, afterNow.SizeBytes, FootageClass.Event, DeletionReason.SpacePressure)], plan.Deletions);
    }

    [Fact]
    public void Locked_footage_is_never_deleted_however_old_in_either_stream()
    {
        RecordedSegment lockedMain = Footage.AgedDays("gate", StreamRole.Main, 400);
        RecordedSegment lockedSub = Footage.AgedDays("gate", StreamRole.Sub, 400);
        RecordedSegment otherCamera = Footage.AgedDays("yard", StreamRole.Sub, 400);
        RecordedSegment neighbour = Footage.Segment("gate", StreamRole.Sub, lockedSub.Id.StartUtc + Footage.Minute);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([lockedMain, lockedSub, otherCamera, neighbour], locked: [Footage.LockOn(lockedMain)]));

        Assert.Equal([Expired(neighbour), Expired(otherCamera)], plan.Deletions);
    }

    [Fact]
    public void A_lock_wins_over_an_expired_event()
    {
        RecordedSegment segment = Footage.AgedDays("gate", StreamRole.Main, 400);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([segment], [Footage.EventInside(segment)], [Footage.LockOn(segment)]));

        Assert.Empty(plan.Deletions);
    }

    [Fact]
    public void A_segment_dated_after_now_is_kept()
    {
        RecordedSegment future = Footage.Segment("gate", StreamRole.Main, Footage.Now.AddDays(3));

        Assert.Empty(Footage.Plan(Footage.Snapshot([future])).Deletions);
    }

    /// <summary>
    /// The boundary rule, pinned: a range is closed, a segment covers [start, end). A range whose last instant
    /// is the first instant of the segment overlaps it; a range that begins at the end of the segment does not.
    /// </summary>
    [Theory]
    [InlineData(-600_000_000L, 0L, true)]
    [InlineData(-600_000_000L, -1L, false)]
    [InlineData(600_000_000L, 1_200_000_000L, false)]
    [InlineData(599_999_999L, 1_200_000_000L, true)]
    [InlineData(0L, 0L, true)]
    [InlineData(600_000_000L, 600_000_000L, false)]
    public void A_lock_protects_a_segment_it_shares_an_instant_with_and_no_other(long fromTicks, long toTicks, bool protects)
    {
        // A one-minute segment, long expired. The lock is given in ticks from the start of the segment.
        RecordedSegment segment = Footage.AgedDays("gate", StreamRole.Main, 400);
        var range = new LockedRange("gate", segment.Id.StartUtc.AddTicks(fromTicks), segment.Id.StartUtc.AddTicks(toTicks));

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([segment], locked: [range]));

        Assert.Equal(protects ? [] : [Expired(segment)], plan.Deletions);
    }

    [Theory]
    [InlineData(-600_000_000L, 0L, true)]
    [InlineData(-600_000_000L, -1L, false)]
    [InlineData(600_000_000L, 1_200_000_000L, false)]
    [InlineData(599_999_999L, 1_200_000_000L, true)]
    [InlineData(0L, 0L, true)]
    [InlineData(600_000_000L, 600_000_000L, false)]
    public void An_event_range_covers_a_segment_it_shares_an_instant_with_and_no_other(long fromTicks, long toTicks, bool covers)
    {
        // Main is kept 14 days and the segment is 20 days old. The event has no pre-roll or post-roll, so the range is the event.
        RecordedSegment segment = Footage.AgedDays("gate", StreamRole.Main, 20);
        var exact = new RecordedEvent("gate", segment.Id.StartUtc.AddTicks(fromTicks), segment.Id.StartUtc.AddTicks(toTicks), true, TimeSpan.Zero, TimeSpan.Zero);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([segment], [exact]), Footage.Policy(Footage.KeepingEvents(Footage.TieredCamera)));

        Assert.Equal(covers ? [] : [Expired(segment)], plan.Deletions);
    }

    [Fact]
    public void A_segment_of_no_length_is_the_instant_at_its_start_for_locks_and_events()
    {
        var instant = new RecordedSegment(new SegmentId("gate", StreamRole.Main, Footage.Now.AddDays(-400)), TimeSpan.Zero, 100);
        DateTimeOffset at = instant.Id.StartUtc;

        RetentionPlan onIt = Footage.Plan(Footage.Snapshot([instant], locked: [new LockedRange("gate", at, at)]));
        RetentionPlan before = Footage.Plan(Footage.Snapshot([instant], locked: [new LockedRange("gate", at.AddMinutes(-1), at.AddTicks(-1))]));
        RetentionPlan after = Footage.Plan(Footage.Snapshot([instant], locked: [new LockedRange("gate", at.AddTicks(1), at.AddMinutes(1))]));

        Assert.Empty(onIt.Deletions);
        Assert.Equal([Expired(instant)], before.Deletions);
        Assert.Equal([Expired(instant)], after.Deletions);
    }

    [Fact]
    public void A_target_in_fractional_days_is_rounded_to_the_nearest_tick_not_cut_short()
    {
        // 2.3 days is 1,987,200,000,000 ticks; the floating-point product is a hair below and must not lose a tick.
        const long Target = 1_987_200_000_000;
        RecordedSegment young = Footage.Aged("gate", StreamRole.Sub, TimeSpan.FromTicks(Target - 1));
        RecordedSegment old = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromTicks(Target));

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([young, old]), Footage.Policy(Footage.Camera with { TotalDays = 2.3 }));

        Assert.Equal([Expired(old)], plan.Deletions);
    }
}
