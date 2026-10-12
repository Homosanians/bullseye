using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>An invalid policy or snapshot fails closed: nothing is deleted, an alert names the field, nothing throws.</summary>
public class InvalidPolicyTests
{
    private const long TightLimit = 150;

    /// <summary>Footage that a valid policy deletes for two reasons: one segment is expired, and the rest do not fit.</summary>
    private static readonly RecordedSegment[] Doomed =
    [
        Footage.AgedDays("gate", StreamRole.Main, 400),
        Footage.AgedDays("gate", StreamRole.Sub, 3),
        Footage.AgedDays("gate", StreamRole.Sub, 2),
        Footage.AgedDays("yard", StreamRole.Main, 1),
    ];

    public static TheoryData<double> BadDays =>
        [0, -1, 0.5, double.NaN, double.PositiveInfinity, double.NegativeInfinity, RetentionPlanner.MaxDays + 1, double.MaxValue];

    private static void AssertFailsClosed(RetentionPlan plan, string field)
    {
        Assert.Empty(plan.Deletions);
        Assert.Equal([new RetentionAlert(RetentionAlertKind.PolicyInvalid, field)], plan.Alerts);
        Assert.Null(plan.Summary.CutoffAgeDays);
        Assert.Null(plan.Summary.EventCutoffAgeDays);
    }

    [Fact]
    public void The_same_footage_under_a_valid_policy_is_deleted_so_the_checks_below_mean_something()
    {
        RetentionPlan plan = Footage.Plan(Footage.Snapshot(Doomed), Footage.Policy(limit: TightLimit));

        Assert.Empty(plan.Alerts);
        Assert.Contains(plan.Deletions, d => d.Reason == DeletionReason.Expired);
        Assert.Contains(plan.Deletions, d => d.Reason == DeletionReason.SpacePressure);
    }

    [Theory]
    [MemberData(nameof(BadDays))]
    public void A_bad_total_age_deletes_nothing(double days)
    {
        RetentionPolicy policy = Footage.Policy(Footage.Camera with { TotalDays = days }, TightLimit);

        AssertFailsClosed(Footage.Plan(Footage.Snapshot(Doomed), policy), "retention.total_days");
    }

    [Theory]
    [MemberData(nameof(BadDays))]
    public void A_bad_number_of_high_quality_days_deletes_nothing_when_the_feature_is_on(double days)
    {
        RetentionPolicy policy = Footage.Policy(Footage.TieredCamera with { HighQualityDays = days }, TightLimit);

        AssertFailsClosed(Footage.Plan(Footage.Snapshot(Doomed), policy), "retention.high_quality_days");
    }

    [Fact]
    public void Missing_high_quality_days_delete_nothing_when_the_feature_is_on()
    {
        RetentionPolicy policy = Footage.Policy(Footage.TieredCamera with { HighQualityDays = null }, TightLimit);

        AssertFailsClosed(Footage.Plan(Footage.Snapshot(Doomed), policy), "retention.high_quality_days");
    }

    [Theory]
    [MemberData(nameof(BadDays))]
    public void With_the_feature_off_the_high_quality_days_are_not_read_and_may_hold_anything(double days)
    {
        RetentionSnapshot snapshot = Footage.Snapshot(Doomed);
        RetentionPlan expected = Footage.Plan(snapshot, Footage.Policy(limit: TightLimit));

        RetentionPlan anyValue = Footage.Plan(snapshot, Footage.Policy(Footage.Camera with { HighQualityDays = days }, TightLimit));
        RetentionPlan absent = Footage.Plan(snapshot, Footage.Policy(Footage.Camera with { HighQualityDays = null }, TightLimit));

        Assert.NotEmpty(expected.Deletions);
        Footage.AssertSamePlan(expected, anyValue);
        Footage.AssertSamePlan(expected, absent);
    }

    [Theory]
    [MemberData(nameof(BadDays))]
    public void A_bad_event_age_deletes_nothing(double days)
    {
        RetentionPolicy policy = Footage.Policy(Footage.Camera with { EventDays = days }, TightLimit);

        AssertFailsClosed(Footage.Plan(Footage.Snapshot(Doomed), policy), "retention.event_days");
    }

    [Fact]
    public void More_high_quality_days_than_total_days_deletes_nothing_when_the_feature_is_on()
    {
        RetentionPolicy policy = Footage.Policy(Footage.TieredCamera with { TotalDays = 10, HighQualityDays = 11 }, TightLimit);

        AssertFailsClosed(Footage.Plan(Footage.Snapshot(Doomed), policy), "retention.high_quality_days");
    }

    [Fact]
    public void More_high_quality_days_than_total_days_is_accepted_when_the_feature_is_off()
    {
        RetentionPolicy policy = Footage.Policy(Footage.Camera with { TotalDays = 10, HighQualityDays = 14 });

        Assert.Empty(Footage.Plan(Footage.Snapshot(Doomed), policy).Alerts);
    }

    [Fact]
    public void As_many_high_quality_days_as_total_days_is_accepted()
    {
        RetentionPolicy policy = Footage.Policy(Footage.TieredCamera with { TotalDays = 14, HighQualityDays = 14 });

        Assert.Empty(Footage.Plan(Footage.Snapshot(Doomed), policy).Alerts);
    }

    [Fact]
    public void A_bad_value_in_one_camera_override_deletes_nothing_anywhere_and_names_the_camera()
    {
        RetentionPolicy policy = Footage.Policy(null, TightLimit, ("porch", Footage.Camera with { TotalDays = double.NaN }));

        AssertFailsClosed(Footage.Plan(Footage.Snapshot(Doomed), policy), "cameras[porch].retention.total_days");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(long.MinValue)]
    public void A_limit_of_zero_or_less_deletes_nothing(long limit)
    {
        AssertFailsClosed(Footage.Plan(Footage.Snapshot(Doomed), Footage.Policy(limit: limit)), "storage.space_limit_bytes");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_filesystem_figure_of_zero_or_less_deletes_nothing(long filesystem)
    {
        RetentionPlan plan = Footage.Plan(Footage.Snapshot(Doomed, filesystem: filesystem), Footage.Policy(limit: TightLimit));

        AssertFailsClosed(plan, "filesystem_capacity_bytes");
    }

    [Fact]
    public void A_missing_policy_or_snapshot_deletes_nothing()
    {
        AssertFailsClosed(RetentionPlanner.Plan(Footage.Snapshot(Doomed), null, Footage.Now), "policy");
        AssertFailsClosed(RetentionPlanner.Plan(null, Footage.Policy(limit: TightLimit), Footage.Now), "snapshot");
    }

    [Fact]
    public void Missing_records_and_lists_delete_nothing()
    {
        RetentionSnapshot snapshot = Footage.Snapshot(Doomed);
        RetentionPolicy policy = Footage.Policy(limit: TightLimit);

        AssertFailsClosed(Footage.Plan(snapshot, policy with { Global = null! }), "retention");
        AssertFailsClosed(Footage.Plan(snapshot, policy with { Cameras = null! }), "cameras");
        AssertFailsClosed(
            Footage.Plan(snapshot, policy with { Cameras = new Dictionary<string, CameraRetention> { ["porch"] = null! } }),
            "cameras[porch]");
        AssertFailsClosed(Footage.Plan(snapshot with { Segments = null! }, policy), "segments");
        AssertFailsClosed(Footage.Plan(snapshot with { Events = null! }, policy), "events");
        AssertFailsClosed(Footage.Plan(snapshot with { Locked = null! }, policy), "locked");
    }

    [Fact]
    public void A_malformed_segment_deletes_nothing()
    {
        RetentionPolicy policy = Footage.Policy(limit: TightLimit);
        RecordedSegment good = Doomed[1];

        RetentionPlan Planned(RecordedSegment bad) => Footage.Plan(Footage.Snapshot([.. Doomed, bad]), policy);

        AssertFailsClosed(Planned(new RecordedSegment(new SegmentId(null!, StreamRole.Sub, Footage.Now), Footage.Minute, 1)), "segments.camera_id");
        AssertFailsClosed(Planned(new RecordedSegment(new SegmentId("gate", (StreamRole)7, Footage.Now), Footage.Minute, 1)), "segments.stream");
        AssertFailsClosed(Planned(new RecordedSegment(new SegmentId("gate", StreamRole.Sub, Footage.Now), -Footage.Minute, 1)), "segments.duration");
        AssertFailsClosed(Planned(new RecordedSegment(new SegmentId("gate", StreamRole.Sub, Footage.Now), Footage.Minute, -1)), "segments.size_bytes");
    }

    [Fact]
    public void The_same_segment_listed_twice_deletes_nothing()
    {
        RecordedSegment again = Doomed[1] with { SizeBytes = Doomed[1].SizeBytes + 1 };

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([.. Doomed, again]), Footage.Policy(limit: TightLimit));

        AssertFailsClosed(plan, "segments.id");
    }

    [Fact]
    public void A_malformed_event_or_lock_deletes_nothing()
    {
        RetentionPolicy policy = Footage.Policy(limit: TightLimit);
        RecordedEvent good = Footage.EventInside(Doomed[1]);

        RetentionPlan Planned(RecordedEvent bad) => Footage.Plan(Footage.Snapshot(Doomed, [good, bad]), policy);

        AssertFailsClosed(Planned(good with { CameraId = null! }), "events.camera_id");
        AssertFailsClosed(Planned(good with { EndUtc = good.StartUtc.AddTicks(-1) }), "events.end");
        AssertFailsClosed(Planned(good with { PreRoll = TimeSpan.FromTicks(-1) }), "events.pre_roll");
        AssertFailsClosed(Planned(good with { PostRoll = TimeSpan.FromTicks(-1) }), "events.post_roll");
        AssertFailsClosed(Planned(good with { Counted = false, PostRoll = TimeSpan.MinValue }), "events.post_roll");

        LockedRange range = Footage.LockOn(Doomed[1]);
        AssertFailsClosed(Footage.Plan(Footage.Snapshot(Doomed, locked: [range with { CameraId = null! }]), policy), "locked.camera_id");
        AssertFailsClosed(Footage.Plan(Footage.Snapshot(Doomed, locked: [range with { EndUtc = range.StartUtc.AddTicks(-1) }]), policy), "locked.end");
    }

    [Fact]
    public void Extreme_but_well_formed_values_do_not_throw()
    {
        RecordedSegment[] segments =
        [
            new(new SegmentId("gate", StreamRole.Main, DateTimeOffset.MinValue), TimeSpan.MaxValue, long.MaxValue),
            new(new SegmentId("gate", StreamRole.Sub, DateTimeOffset.MaxValue), TimeSpan.MaxValue, long.MaxValue),
            new(new SegmentId("gate", StreamRole.Sub, DateTimeOffset.MinValue), TimeSpan.Zero, long.MaxValue),
        ];
        RecordedEvent[] events =
        [
            new("gate", DateTimeOffset.MinValue, DateTimeOffset.MaxValue, true, TimeSpan.MaxValue, TimeSpan.MaxValue),
            new("gate", DateTimeOffset.MaxValue, null, true, TimeSpan.MaxValue, TimeSpan.MaxValue),
        ];
        LockedRange[] locked = [new("yard", DateTimeOffset.MinValue, DateTimeOffset.MaxValue)];
        CameraRetention widest = Footage.TieredCamera with { TotalDays = RetentionPlanner.MaxDays, HighQualityDays = 1, EventDays = RetentionPlanner.MaxDays };

        foreach (DateTimeOffset now in new[] { DateTimeOffset.MinValue, Footage.Now, DateTimeOffset.MaxValue })
        {
            RetentionPlan withEvents = Footage.Plan(Footage.Snapshot(segments, events, locked, 1), Footage.Policy(widest, 1), now);
            RetentionPlan without = Footage.Plan(Footage.Snapshot(segments, filesystem: long.MaxValue), Footage.Policy(widest, 1), now);

            Assert.DoesNotContain(withEvents.Alerts, a => a.Kind == RetentionAlertKind.PolicyInvalid);
            Assert.Equal(3, without.Deletions.Count);
            Assert.Equal(long.MaxValue, without.Summary.BytesBefore);
            Assert.Equal(0, without.Summary.BytesAfter);
        }
    }
}
