using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>The high-water mark: what goes, in which order and from which camera, when targets and space disagree.</summary>
public class SpacePressureTests
{
    private static RetentionPolicy Policy(
        long capacity, long highWater, CameraRetention? global = null, params (string Camera, CameraRetention Settings)[] cameras) =>
        Footage.Policy(global, cameras) with { CapacityBytes = capacity, HighWaterMarkBytes = highWater };

    private static RecordedSegment Days(string camera, StreamRole stream, int days, long size = 100) =>
        Footage.Aged(camera, stream, TimeSpan.FromDays(days), size);

    /// <summary>One camera within its share, 100 bytes a segment, nothing expired: two main, two sub, two protected.</summary>
    private static readonly RecordedSegment OldMain = Days("gate", StreamRole.Main, 5);
    private static readonly RecordedSegment NewMain = Days("gate", StreamRole.Main, 2);
    private static readonly RecordedSegment OldSub = Days("gate", StreamRole.Sub, 6);
    private static readonly RecordedSegment NewSub = Days("gate", StreamRole.Sub, 3);
    private static readonly RecordedSegment EventMain = Days("gate", StreamRole.Main, 10);
    private static readonly RecordedSegment EventSub = Days("gate", StreamRole.Sub, 9);

    private static readonly RetentionSnapshot Mixed = Footage.Snapshot(
        [NewSub, EventSub, NewMain, EventMain, OldSub, OldMain],
        Footage.EventInside(EventMain),
        Footage.EventInside(EventSub));

    private static readonly CameraRetention WholeVolume = Footage.Camera with { VolumeShare = 1.0 };

    [Theory]
    [InlineData(600, 0, false)] // exactly at the mark: no pressure
    [InlineData(599, 1, false)] // oldest non-event main
    [InlineData(500, 1, false)]
    [InlineData(499, 2, false)] // the other main
    [InlineData(399, 3, false)] // main is gone: oldest non-event sub
    [InlineData(200, 4, false)] // everything no event protects
    [InlineData(199, 5, true)] // oldest event-protected
    [InlineData(0, 6, true)]
    [InlineData(-5, 6, true)] // a mark below zero is zero
    public void Under_pressure_non_event_main_goes_first_then_non_event_sub_then_event_protected(
        long highWater, int deletions, bool eventFootageGoes)
    {
        RetentionPlan plan = Footage.Plan(Mixed, Policy(1000, highWater, WholeVolume));

        SegmentId[] order = [OldMain.Id, NewMain.Id, OldSub.Id, NewSub.Id, EventMain.Id, EventSub.Id];
        Assert.Equal(order.Take(deletions), plan.Deletions.Select(d => d.Segment));
        Assert.All(plan.Deletions, d => Assert.Equal(DeletionRule.SpacePressure, d.Rule));
        Assert.Equal(deletions * 100, plan.Summary.BytesFreed);
        Assert.Equal(deletions > 0, plan.Summary.TargetMissed);

        RetentionAlert[] alerts = (deletions, eventFootageGoes) switch
        {
            (0, _) => [],
            (_, false) => [RetentionAlert.RetentionTargetNotMet],
            _ => [RetentionAlert.RetentionTargetNotMet, RetentionAlert.EventProtectedFootageDeleted],
        };
        Assert.Equal(alerts, plan.Summary.Alerts);
    }

    [Fact]
    public void Expired_segments_count_towards_the_room_needed_and_raise_no_alert()
    {
        RecordedSegment expired = Days("gate", StreamRole.Main, 20, size: 300);
        RecordedSegment kept = Days("gate", StreamRole.Main, 3, size: 300);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([kept, expired]), Policy(1000, 300, WholeVolume));

        Assert.Equal([new Deletion(expired.Id, DeletionRule.ExpiredTier)], plan.Deletions);
        Assert.False(plan.Summary.TargetMissed);
        Assert.Empty(plan.Summary.Alerts);
    }

    [Fact]
    public void Scheduled_deletions_come_before_the_ones_space_forces()
    {
        RecordedSegment expired = Days("gate", StreamRole.Sub, 31);
        RecordedSegment older = Days("gate", StreamRole.Main, 13);
        RecordedSegment newer = Days("gate", StreamRole.Main, 1);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([newer, older, expired]), Policy(1000, 100, WholeVolume));

        Assert.Equal(
            [new Deletion(expired.Id, DeletionRule.ExpiredTier), new Deletion(older.Id, DeletionRule.SpacePressure)],
            plan.Deletions);
        Assert.Equal(200, plan.Summary.BytesFreed);
        Assert.True(plan.Summary.TargetMissed);
    }

    [Fact]
    public void Events_only_footage_inside_the_hold_window_is_non_event_footage_under_pressure()
    {
        CameraRetention eventsOnly = WholeVolume with { Mode = RecordingMode.EventsOnly };
        RecordedSegment waiting = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromMinutes(5));
        RecordedSegment claimed = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromMinutes(8));

        RetentionPlan plan = Footage.Plan(
            Footage.Snapshot([claimed, waiting], Footage.EventInside(claimed)),
            Policy(1000, 100, eventsOnly));

        Assert.Equal([new Deletion(waiting.Id, DeletionRule.SpacePressure)], plan.Deletions);
        Assert.Equal([RetentionAlert.RetentionTargetNotMet], plan.Summary.Alerts);
    }

    /// <summary>Three cameras with a quarter of a 12,000-byte volume each; "loud" records at ten times the bitrate.</summary>
    private static RetentionSnapshot TenTimesTheBitrate() => Footage.Snapshot(
        Enumerable.Range(1, 10).SelectMany(day => new[]
        {
            Days("quiet-a", StreamRole.Main, day, size: 100),
            Days("loud", StreamRole.Main, day, size: 1000),
            Days("quiet-b", StreamRole.Main, day, size: 100),
        }));

    private static readonly CameraRetention Quarter = Footage.Camera with { VolumeShare = 0.25 };

    [Fact]
    public void A_camera_at_ten_times_the_bitrate_pays_for_the_room_itself()
    {
        RetentionPlan plan = Footage.Plan(TenTimesTheBitrate(), Policy(12_000, 9_000, Quarter));

        Assert.Equal(
            [
                new Deletion(Days("loud", StreamRole.Main, 10).Id, DeletionRule.Fairness),
                new Deletion(Days("loud", StreamRole.Main, 9).Id, DeletionRule.Fairness),
                new Deletion(Days("loud", StreamRole.Main, 8).Id, DeletionRule.Fairness),
            ],
            plan.Deletions);
        Assert.Equal(3000, plan.Summary.BytesFreed);
        Assert.Equal([RetentionAlert.RetentionTargetNotMet], plan.Summary.Alerts);
    }

    [Fact]
    public void Once_no_camera_is_over_its_share_the_one_closest_to_it_gives_next_and_ties_go_by_camera_id()
    {
        RetentionPlan plan = Footage.Plan(TenTimesTheBitrate(), Policy(12_000, 1_500, Quarter));

        // "loud" is over its 3,000 bytes for seven deletions, then closest to its share for three more.
        // After that the quiet cameras alternate, starting with the lower id, each giving its oldest.
        string[] cameras = [.. plan.Deletions.Select(d => d.Segment.CameraId)];
        Assert.Equal(
            [.. Enumerable.Repeat("loud", 10), "quiet-a", "quiet-b", "quiet-a", "quiet-b", "quiet-a"],
            cameras);
        Assert.Equal(
            [.. Enumerable.Repeat(DeletionRule.Fairness, 7), .. Enumerable.Repeat(DeletionRule.SpacePressure, 8)],
            plan.Deletions.Select(d => d.Rule));
        Assert.Equal(Days("quiet-a", StreamRole.Main, 10).Id, plan.Deletions[10].Segment);
        Assert.Equal(Days("quiet-a", StreamRole.Main, 9).Id, plan.Deletions[12].Segment);
        Assert.Equal(10_500, plan.Summary.BytesFreed);
    }

    [Fact]
    public void Shares_are_set_per_camera()
    {
        // Both hold 400 bytes of a 1,000-byte volume; "gate" is promised 10 % and "yard" 50 %.
        RecordedSegment[] segments =
        [
            .. Enumerable.Range(1, 4).Select(day => Days("gate", StreamRole.Main, day)),
            .. Enumerable.Range(1, 4).Select(day => Days("yard", StreamRole.Main, day + 4)),
        ];

        RetentionPlan plan = Footage.Plan(
            Footage.Snapshot(segments),
            Policy(1000, 600, Footage.Camera with { VolumeShare = 0.5 }, ("gate", Footage.Camera with { VolumeShare = 0.1 })));

        Assert.Equal(
            [
                new Deletion(Days("gate", StreamRole.Main, 4).Id, DeletionRule.Fairness),
                new Deletion(Days("gate", StreamRole.Main, 3).Id, DeletionRule.Fairness),
            ],
            plan.Deletions);
    }

    [Fact]
    public void The_pressure_order_beats_fairness_across_classes()
    {
        // "flood" is far over its share but holds only event footage; "calm" is within its share.
        CameraRetention tenth = Footage.Camera with { VolumeShare = 0.1 };
        RecordedSegment calm = Days("calm", StreamRole.Main, 1, size: 50);
        RecordedSegment floodOld = Days("flood", StreamRole.Main, 3, size: 400);
        RecordedSegment floodNew = Days("flood", StreamRole.Main, 2, size: 400);

        RetentionPlan plan = Footage.Plan(
            Footage.Snapshot([floodNew, floodOld, calm], Footage.EventInside(floodOld), Footage.EventInside(floodNew)),
            Policy(1000, 700, tenth));

        Assert.Equal(
            [new Deletion(calm.Id, DeletionRule.SpacePressure), new Deletion(floodOld.Id, DeletionRule.Fairness)],
            plan.Deletions);
        Assert.Contains(RetentionAlert.EventProtectedFootageDeleted, plan.Summary.Alerts);
    }

    [Theory]
    // "gate" holds five protected segments of 100 bytes, "yard" two older ones of 400; the volume is 10,000 bytes.
    [InlineData(1.0, 1000, new[] { "yard:9" })] // no cap in play: yard holds the most and gives first
    [InlineData(0.02, 1000, new[] { "gate:5", "gate:4", "gate:3" })] // gate's cap is 200 bytes: its oldest three are over it
    [InlineData(0.02, 999, new[] { "gate:5", "gate:4", "gate:3", "yard:9" })] // then footage inside the caps, by fairness
    [InlineData(0.0, 801, new[] { "gate:5", "gate:4", "gate:3", "gate:2", "gate:1" })] // a cap of nothing
    public void Event_protected_footage_over_a_cameras_cap_goes_before_any_inside_a_cap(
        double gateCap, long highWater, string[] expected)
    {
        RecordedSegment[] gate = [.. Enumerable.Range(1, 5).Select(day => Days("gate", StreamRole.Main, day))];
        RecordedSegment[] yard = [Days("yard", StreamRole.Main, 8, size: 400), Days("yard", StreamRole.Main, 9, size: 400)];
        RecordedSegment[] all = [.. gate, .. yard];

        RetentionPlan plan = Footage.Plan(
            Footage.Snapshot(all, [.. all.Select(s => Footage.EventInside(s))]),
            Policy(10_000, highWater, null, ("gate", Footage.Camera with { EventCap = gateCap })));

        Assert.Equal(
            expected,
            plan.Deletions.Select(d => $"{d.Segment.CameraId}:{(Footage.Now - d.Segment.StartUtc).Days}"));
        Assert.Equal(
            [RetentionAlert.RetentionTargetNotMet, RetentionAlert.EventProtectedFootageDeleted],
            plan.Summary.Alerts);
    }

    [Fact]
    public void Footage_over_the_event_cap_still_waits_until_all_non_event_footage_is_gone()
    {
        CameraRetention capped = Footage.Camera with { EventCap = 0.0 };
        RecordedSegment plain = Days("gate", StreamRole.Sub, 1);
        RecordedSegment overCap = Days("gate", StreamRole.Main, 5);

        RetentionPlan plan = Footage.Plan(
            Footage.Snapshot([overCap, plain], Footage.EventInside(overCap)),
            Policy(1000, 100, capped));

        Assert.Equal([plain.Id], plan.Deletions.Select(d => d.Segment));
        Assert.Equal([RetentionAlert.RetentionTargetNotMet], plan.Summary.Alerts);
    }
}
