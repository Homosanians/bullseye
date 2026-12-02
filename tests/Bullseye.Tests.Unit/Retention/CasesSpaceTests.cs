using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>
/// The space held by cases (the space cases reserve must be visible, in total and
/// what nothing else keeps): the bytes of the footage cases lock, and the
/// part only cases keep, which regular and event retention would already have deleted. The second is what the plan of the same
/// footage without the locks deletes among the locked segments. Every size differs, so no figure stands in for another.
/// </summary>
public class CasesSpaceTests
{
    [Fact]
    public void Locked_footage_past_its_days_is_kept_only_by_the_case_and_younger_locked_footage_is_not()
    {
        RecordedSegment old = Footage.AgedDays("gate", StreamRole.Main, 40, size: 700);
        RecordedSegment young = Footage.AgedDays("gate", StreamRole.Main, 5, size: 300);
        RecordedSegment loose = Footage.AgedDays("gate", StreamRole.Main, 41, size: 50);
        RetentionSnapshot snapshot = Footage.Snapshot([old, young, loose], locked: [Footage.LockOn(old), Footage.LockOn(young)]);

        RetentionPlan plan = Footage.Plan(snapshot);

        Assert.Equal(1000, plan.Summary.LockedBytes);
        Assert.Equal(700, RetentionPlanner.CasesOnlyBytes(snapshot, Footage.Policy(), Footage.Now));
    }

    [Fact]
    public void Under_space_pressure_the_part_only_cases_keep_is_what_the_plan_without_them_deletes()
    {
        // Ten days of one segment a day, 100 bytes each, but the oldest locked one is 130 and the two-day one 170: 1100 bytes, a limit of 600.
        List<RecordedSegment> segments = [.. Enumerable.Range(1, 10).Select(days => Footage.AgedDays("gate", StreamRole.Sub, days - 0.5, size: days switch { 10 => 130, 2 => 170, _ => 100 }))];
        RecordedSegment oldest = segments[9];
        RecordedSegment recent = segments[1];
        RetentionSnapshot snapshot = Footage.Snapshot(segments, locked: [Footage.LockOn(oldest), Footage.LockOn(recent)]);
        RetentionPolicy policy = Footage.Policy(limit: 600);

        RetentionPlan plan = Footage.Plan(snapshot, policy);

        // With the case, the oldest stays and five others go; without it, the oldest would go first and only four more.
        Assert.DoesNotContain(plan.Deletions, deletion => deletion.Segment == oldest.Id);
        Assert.Equal(300, plan.Summary.LockedBytes);
        Assert.Equal(130, RetentionPlanner.CasesOnlyBytes(snapshot, policy, Footage.Now));
    }

    [Fact]
    public void Locked_footage_that_event_retention_keeps_anyway_is_not_kept_only_by_the_case()
    {
        RecordedSegment segment = Footage.AgedDays("gate", StreamRole.Main, 40, size: 900);
        RetentionSnapshot snapshot = Footage.Snapshot([segment], [Footage.EventInside(segment)], [Footage.LockOn(segment)]);
        RetentionPolicy policy = Footage.Policy(Footage.KeepingEvents(Footage.Camera, days: 60));

        Assert.Equal(900, Footage.Plan(snapshot, policy).Summary.LockedBytes);
        Assert.Equal(0, RetentionPlanner.CasesOnlyBytes(snapshot, policy, Footage.Now));
    }

    [Fact]
    public void A_segment_two_cases_lock_counts_once()
    {
        RecordedSegment segment = Footage.AgedDays("gate", StreamRole.Main, 40, size: 450);
        var second = new LockedRange("gate", segment.Id.StartUtc.AddSeconds(10), segment.Id.StartUtc.AddSeconds(40));
        RetentionSnapshot snapshot = Footage.Snapshot([segment], locked: [Footage.LockOn(segment), second]);

        Assert.Equal(450, Footage.Plan(snapshot).Summary.LockedBytes);
        Assert.Equal(450, RetentionPlanner.CasesOnlyBytes(snapshot, Footage.Policy(), Footage.Now));
    }

    [Fact]
    public void A_camera_held_back_by_a_bad_lock_row_keeps_its_footage_for_that_and_not_for_its_cases()
    {
        RecordedSegment segment = Footage.AgedDays("gate", StreamRole.Main, 40, size: 610);
        var backwards = new LockedRange("gate", segment.Id.StartUtc.AddSeconds(5), segment.Id.StartUtc);
        RetentionSnapshot snapshot = Footage.Snapshot([segment], locked: [Footage.LockOn(segment), backwards]);

        Assert.Equal(0, RetentionPlanner.CasesOnlyBytes(snapshot, Footage.Policy(), Footage.Now));
    }

    [Fact]
    public void No_case_holds_nothing_and_the_figures_change_nothing_the_plan_deletes()
    {
        RecordedSegment old = Footage.AgedDays("gate", StreamRole.Main, 40, size: 700);
        RecordedSegment other = Footage.AgedDays("yard", StreamRole.Sub, 35, size: 320);
        RetentionSnapshot free = Footage.Snapshot([old, other]);
        RetentionSnapshot locked = Footage.Snapshot([old, other], locked: [Footage.LockOn(old)]);

        Assert.Equal((0L, 0L), (Footage.Plan(free).Summary.LockedBytes, RetentionPlanner.CasesOnlyBytes(free, Footage.Policy(), Footage.Now)));
        RetentionPlan before = Footage.Plan(locked);
        _ = RetentionPlanner.CasesOnlyBytes(locked, Footage.Policy(), Footage.Now);
        Footage.AssertSamePlan(before, Footage.Plan(locked));
        Assert.Equal([other.Id], before.Deletions.Select(deletion => deletion.Segment));
    }

    [Fact]
    public void The_locked_bytes_of_rows_are_counted_by_the_planners_own_overlap_rule()
    {
        // A lock that ends on the first instant of a segment locks it; one that starts at its end does not (ExpiryTests pins the rule).
        RecordedSegment segment = Footage.AgedDays("gate", StreamRole.Main, 3, size: 270);
        RecordedSegment next = Footage.Segment("gate", StreamRole.Main, segment.Id.StartUtc + Footage.Minute, size: 90);
        LockedRange edge = new("gate", segment.Id.StartUtc.AddMinutes(-1), segment.Id.StartUtc);

        Assert.Equal(270, RetentionPlanner.LockedBytes([segment, next], [edge]));
    }
}
