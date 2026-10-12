using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>Quality tiers and event classes: what expires on schedule, with room to spare on the volume.</summary>
public class ScheduledExpiryTests
{
    private static readonly long Day = TimeSpan.TicksPerDay;
    private static readonly long Second = TimeSpan.TicksPerSecond;

    private static TimeSpan Age(int days, long extraTicks = 0) => TimeSpan.FromTicks((days * Day) + extraTicks);

    [Fact]
    public void An_empty_snapshot_gives_an_empty_plan()
    {
        RetentionPlan plan = Footage.Plan(RetentionSnapshot.Empty);

        Assert.Empty(plan.Deletions);
        Assert.Equal(0, plan.Summary.BytesFreed);
        Assert.False(plan.Summary.TargetMissed);
        Assert.Empty(plan.Summary.Alerts);
    }

    [Theory]
    [InlineData(StreamRole.Main, 14, -1, false)] // one tick short of N days
    [InlineData(StreamRole.Main, 14, 0, true)] // exactly N days
    [InlineData(StreamRole.Main, 14, 1, true)]
    [InlineData(StreamRole.Sub, 14, 0, false)] // main is gone, sub stays
    [InlineData(StreamRole.Sub, 30, -1, false)] // one tick short of M days
    [InlineData(StreamRole.Sub, 30, 0, true)] // exactly M days
    [InlineData(StreamRole.Sub, 400, 0, true)]
    public void A_segment_no_event_protects_expires_with_its_tier(StreamRole stream, int days, long extraTicks, bool expired)
    {
        RecordedSegment segment = Footage.Aged("gate", stream, Age(days, extraTicks));

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([segment]));

        Deletion[] expected = expired ? [new Deletion(segment.Id, DeletionRule.ExpiredTier)] : [];
        Assert.Equal(expected, plan.Deletions);
    }

    [Theory]
    // type, stream, age in days, extra ticks, expected rule (null = kept)
    [InlineData("person", StreamRole.Main, 20, 0, null)] // past N, held by the 90-day class
    [InlineData("person", StreamRole.Sub, 40, 0, null)] // past M, the class covers sub too
    [InlineData("person", StreamRole.Main, 90, -1, null)]
    [InlineData("person", StreamRole.Main, 90, 0, DeletionRule.ExpiredEventClass)]
    [InlineData("person", StreamRole.Sub, 90, 0, DeletionRule.ExpiredEventClass)]
    [InlineData("vehicle", StreamRole.Main, 14, -1, null)] // counted, no class of its own: the tier decides
    [InlineData("vehicle", StreamRole.Main, 14, 0, DeletionRule.ExpiredTier)]
    [InlineData("motion", StreamRole.Main, 14, 0, DeletionRule.ExpiredTier)] // has a class but is not counted
    [InlineData("doorbell", StreamRole.Main, 14, 0, DeletionRule.ExpiredTier)] // unknown type
    public void A_segment_overlapping_an_event_is_kept_for_the_longest_retention_that_applies(
        string type, StreamRole stream, int days, long extraTicks, DeletionRule? rule)
    {
        RecordedSegment segment = Footage.Aged("gate", stream, Age(days, extraTicks));

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([segment], Footage.EventInside(segment, type)));

        Deletion[] expected = rule is null ? [] : [new Deletion(segment.Id, rule.Value)];
        Assert.Equal(expected, plan.Deletions);
    }

    [Theory]
    [InlineData(10, null)]
    [InlineData(14, DeletionRule.ExpiredTier)]
    public void An_event_class_shorter_than_the_tier_does_not_shorten_it(int days, DeletionRule? rule)
    {
        CameraRetention camera = Footage.Camera with
        {
            EventTypes = new Dictionary<string, EventTypeRetention> { ["person"] = new(Retention: TimeSpan.FromDays(7)) },
        };
        RecordedSegment segment = Footage.Aged("gate", StreamRole.Main, Age(days));

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([segment], Footage.EventInside(segment)), Footage.Policy(camera));

        Deletion[] expected = rule is null ? [] : [new Deletion(segment.Id, rule.Value)];
        Assert.Equal(expected, plan.Deletions);
    }

    [Theory]
    // The event's start and end as ticks from the segment's start; the segment is [0 s, 60 s), padding 10 s each way.
    [InlineData(-30, -10, true)] // ends 10 s before: the post-roll reaches the first instant
    [InlineData(-30, -11, false)] // the post-roll ends a second short
    [InlineData(69, 90, true)] // starts 9 s after the end: the pre-roll reaches into the segment
    [InlineData(70, 90, false)] // the pre-roll starts where the segment ends
    [InlineData(30, 30, true)] // an instant in the middle
    [InlineData(-300, 300, true)] // the event contains the segment
    [InlineData(40, 20, true)] // end before start: an instant at the start
    public void Any_overlap_with_the_padded_event_protects_the_whole_segment(int startSeconds, int endSeconds, bool isProtected)
    {
        RecordedSegment segment = Footage.Aged("gate", StreamRole.Main, Age(20));
        var person = new RecordedEvent(
            "gate",
            "person",
            segment.Id.StartUtc.AddTicks(startSeconds * Second),
            segment.Id.StartUtc.AddTicks(endSeconds * Second));

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([segment], person));

        Assert.Equal(isProtected, plan.Deletions.Count == 0);
    }

    [Theory]
    [InlineData("person", 59, true)] // person has its own 60 s post-roll
    [InlineData("person", 61, false)]
    [InlineData("vehicle", 59, false)] // vehicle uses the camera's 10 s
    public void Padding_set_on_the_event_type_beats_the_cameras(string type, int secondsBeforeSegment, bool isProtected)
    {
        CameraRetention camera = Footage.Camera with
        {
            MainRetention = TimeSpan.FromDays(1),
            EventTypes = new Dictionary<string, EventTypeRetention>
            {
                ["person"] = new(Retention: TimeSpan.FromDays(90), PostRoll: TimeSpan.FromSeconds(60)),
                ["vehicle"] = new(Retention: TimeSpan.FromDays(90)),
            },
        };
        RecordedSegment segment = Footage.Aged("gate", StreamRole.Main, Age(20));
        DateTimeOffset end = segment.Id.StartUtc.AddSeconds(-secondsBeforeSegment);
        var early = new RecordedEvent("gate", type, end.AddSeconds(-5), end);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([segment], early), Footage.Policy(camera));

        Assert.Equal(isProtected, plan.Deletions.Count == 0);
    }

    [Theory]
    [InlineData(60, false)] // vehicle's 30 days have passed, person's 90 have not
    [InlineData(90, true)]
    public void A_segment_overlapping_two_events_takes_the_longer_class(int days, bool expired)
    {
        CameraRetention camera = Footage.Camera with
        {
            EventTypes = new Dictionary<string, EventTypeRetention>
            {
                ["person"] = new(Retention: TimeSpan.FromDays(90)),
                ["vehicle"] = new(Retention: TimeSpan.FromDays(30)),
            },
        };
        RecordedSegment segment = Footage.Aged("gate", StreamRole.Main, Age(days));
        RecordedEvent person = Footage.EventInside(segment, "person");
        var vehicle = new RecordedEvent("gate", "vehicle", segment.Id.StartUtc.AddSeconds(-5), segment.Id.StartUtc.AddSeconds(5));

        RetentionPlan personFirst = Footage.Plan(Footage.Snapshot([segment], person, vehicle), Footage.Policy(camera));
        RetentionPlan vehicleFirst = Footage.Plan(Footage.Snapshot([segment], vehicle, person), Footage.Policy(camera));

        Deletion[] expected = expired ? [new Deletion(segment.Id, DeletionRule.ExpiredEventClass)] : [];
        Assert.Equal(expected, personFirst.Deletions);
        Assert.Equal(expected, vehicleFirst.Deletions);
    }

    [Fact]
    public void An_event_protects_only_its_own_camera_and_only_the_segments_it_touches()
    {
        RecordedSegment touched = Footage.Aged("gate", StreamRole.Main, Age(20));
        RecordedSegment touchedSub = Footage.Aged("gate", StreamRole.Sub, Age(40));
        RecordedSegment neighbour = Footage.Segment("gate", StreamRole.Main, touched.Id.StartUtc.AddMinutes(1));
        RecordedSegment otherCamera = Footage.Aged("yard", StreamRole.Main, Age(20));
        var person = new RecordedEvent("gate", "person", Footage.Now.AddDays(-41), Footage.Now.AddDays(-39));
        RecordedEvent personNow = Footage.EventInside(touched);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([touched, touchedSub, neighbour, otherCamera], person, personNow));

        Assert.Equal(
            [new Deletion(otherCamera.Id, DeletionRule.ExpiredTier), new Deletion(neighbour.Id, DeletionRule.ExpiredTier)],
            plan.Deletions);
    }

    [Fact]
    public void A_camera_override_replaces_the_global_settings_for_that_camera_only()
    {
        CameraRetention shortMain = Footage.Camera with { MainRetention = TimeSpan.FromDays(7) };
        RecordedSegment gate = Footage.Aged("gate", StreamRole.Main, Age(10));
        RecordedSegment yard = Footage.Aged("yard", StreamRole.Main, Age(10));

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([gate, yard]), Footage.Policy(null, ("gate", shortMain)));

        Assert.Equal([new Deletion(gate.Id, DeletionRule.ExpiredTier)], plan.Deletions);
    }

    [Fact]
    public void A_camera_that_no_longer_records_keeps_its_footage_by_the_same_tiers()
    {
        CameraRetention never = Footage.Camera with { Mode = RecordingMode.Never };
        RecordedSegment young = Footage.Aged("gate", StreamRole.Main, Age(13));
        RecordedSegment old = Footage.Aged("gate", StreamRole.Main, Age(14));

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([young, old]), Footage.Policy(never));

        Assert.Equal([new Deletion(old.Id, DeletionRule.ExpiredTier)], plan.Deletions);
    }

    [Fact]
    public void Expired_segments_go_on_schedule_however_much_room_is_left()
    {
        RecordedSegment main = Footage.Aged("gate", StreamRole.Main, Age(15), size: 700);
        RecordedSegment sub = Footage.Aged("gate", StreamRole.Sub, Age(31), size: 50);
        RecordedSegment kept = Footage.Aged("gate", StreamRole.Sub, Age(15), size: 50);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([main, sub, kept]));

        Assert.Equal(2, plan.Deletions.Count);
        Assert.Equal(750, plan.Summary.BytesFreed);
        Assert.False(plan.Summary.TargetMissed);
        Assert.Empty(plan.Summary.Alerts);
    }

    [Fact]
    public void Expired_segments_are_listed_oldest_first_then_by_camera_then_main_before_sub()
    {
        DateTimeOffset older = Footage.Now.AddDays(-50);
        DateTimeOffset newer = Footage.Now.AddDays(-40);
        RecordedSegment[] segments =
        [
            Footage.Segment("yard", StreamRole.Sub, newer),
            Footage.Segment("gate", StreamRole.Sub, newer),
            Footage.Segment("yard", StreamRole.Main, older),
            Footage.Segment("gate", StreamRole.Sub, older),
            Footage.Segment("gate", StreamRole.Main, older),
            Footage.Segment("yard", StreamRole.Main, newer),
        ];

        RetentionPlan plan = Footage.Plan(Footage.Snapshot(segments));

        Assert.Equal(
            [
                new SegmentId("gate", StreamRole.Main, older),
                new SegmentId("gate", StreamRole.Sub, older),
                new SegmentId("yard", StreamRole.Main, older),
                new SegmentId("gate", StreamRole.Sub, newer),
                new SegmentId("yard", StreamRole.Main, newer),
                new SegmentId("yard", StreamRole.Sub, newer),
            ],
            plan.Deletions.Select(d => d.Segment));
    }

    [Fact]
    public void A_segment_listed_twice_in_the_snapshot_is_condemned_once()
    {
        RecordedSegment segment = Footage.Aged("gate", StreamRole.Main, Age(20), size: 300);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([segment, segment with { SizeBytes = 999 }]));

        Assert.Equal([new Deletion(segment.Id, DeletionRule.ExpiredTier)], plan.Deletions);
        Assert.Equal(300, plan.Summary.BytesFreed);
    }
}
