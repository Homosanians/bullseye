using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>
/// One bad row of the snapshot must neither get footage deleted that should stay, nor stop retention and
/// let the disk fill: the planner holds back only what the row makes uncertain and plans the rest.
/// </summary>
public class SnapshotRowTests
{
    /// <summary>Two cameras, each with one expired segment and three that pressure can take, 100 bytes each.</summary>
    private static readonly RecordedSegment[] Stored =
    [
        Footage.AgedDays("gate", StreamRole.Sub, 400),
        Footage.AgedDays("gate", StreamRole.Sub, 6),
        Footage.AgedDays("gate", StreamRole.Sub, 4),
        Footage.AgedDays("gate", StreamRole.Sub, 2),
        Footage.AgedDays("yard", StreamRole.Sub, 400),
        Footage.AgedDays("yard", StreamRole.Sub, 5),
        Footage.AgedDays("yard", StreamRole.Sub, 3),
        Footage.AgedDays("yard", StreamRole.Sub, 1),
    ];

    private static Deletion Expired(RecordedSegment segment) => new(segment.Id, segment.SizeBytes, FootageClass.Regular, DeletionReason.Expired);

    private static Deletion Forced(RecordedSegment segment) => new(segment.Id, segment.SizeBytes, FootageClass.Regular, DeletionReason.SpacePressure);

    private static RetentionAlert RowAlert(string field, RecordedSegment segment) =>
        new(RetentionAlertKind.SnapshotRowInvalid, field) { CameraId = segment.Id.CameraId, Segment = segment.Id };

    private static RetentionAlert RowAlert(string field, string? camera, DateTimeOffset start) =>
        new(RetentionAlertKind.SnapshotRowInvalid, field) { CameraId = camera, StartUtc = start };

    private static RetentionAlert NotMet(long limit, long over, long unplannable) =>
        new(RetentionAlertKind.LimitNotMet, "storage.space_limit_bytes") { LimitBytes = limit, OverLimitBytes = over, UnplannableBytes = unplannable };

    [Fact]
    public void Without_a_bad_row_the_footage_below_is_planned_in_full()
    {
        RetentionPlan plan = Footage.Plan(Footage.Snapshot(Stored), Footage.Policy(limit: 400));

        Assert.Equal([Expired(Stored[0]), Expired(Stored[4]), Forced(Stored[1]), Forced(Stored[5])], plan.Deletions);
        Assert.Empty(plan.Alerts);
        Assert.Equal(0, plan.Summary.InvalidRows);
    }

    public static TheoryData<string, string?, int, long, long, long> BadSegments => new()
    {
        // field, camera, stream, duration in seconds, size, size counted
        { "segments.size_bytes", "gate", 1, 60, -700, 0 },
        { "segments.size_bytes", "gate", 1, 60, long.MinValue, 0 },
        { "segments.duration", "gate", 1, -1, 250, 250 },
        { "segments.stream", "gate", 7, 60, 250, 250 },
        { "segments.camera_id", null, 1, 60, 250, 250 },
        { "segments.camera_id", null, 7, -1, -5, 0 },
    };

    [Theory]
    [MemberData(nameof(BadSegments))]
    public void A_malformed_segment_row_is_never_deleted_counts_as_kept_and_everything_else_is_planned(
        string field, string? camera, int stream, long seconds, long size, long counted)
    {
        // As old as the expired ones, so only its being malformed keeps it.
        var bad = new RecordedSegment(new SegmentId(camera!, (StreamRole)stream, Footage.Now.AddDays(-500)), TimeSpan.FromSeconds(seconds), size);
        RetentionSnapshot snapshot = Footage.Snapshot([.. Stored, bad]);
        long limit = 400 + counted;

        RetentionPlan plan = Footage.Plan(snapshot, Footage.Policy(limit: limit));

        Assert.Equal([Expired(Stored[0]), Expired(Stored[4]), Forced(Stored[1]), Forced(Stored[5])], plan.Deletions);
        Assert.Equal([RowAlert(field, bad)], plan.Alerts);
        Assert.Equal(800 + counted, plan.Summary.BytesBefore);
        Assert.Equal(limit, plan.Summary.BytesAfter);
        Assert.Equal(1, plan.Summary.InvalidRows);
    }

    [Fact]
    public void The_bytes_of_a_malformed_segment_row_take_room_so_that_more_of_the_rest_must_go()
    {
        var bad = new RecordedSegment(new SegmentId("gate", StreamRole.Sub, Footage.Now.AddDays(-500)), -Footage.Minute, 250);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([.. Stored, bad]), Footage.Policy(limit: 400));

        Assert.Equal(
            [Expired(Stored[0]), Expired(Stored[4]), Forced(Stored[1]), Forced(Stored[5]), Forced(Stored[2]), Forced(Stored[6]), Forced(Stored[3])],
            plan.Deletions);
        Assert.Equal(350, plan.Summary.BytesAfter);
    }

    [Fact]
    public void A_segment_listed_twice_is_never_deleted_and_counts_once_at_its_larger_size()
    {
        RecordedSegment again = Stored[0] with { SizeBytes = 130 };
        RetentionSnapshot snapshot = Footage.Snapshot([.. Stored, again]);

        RetentionPlan plan = Footage.Plan(snapshot, Footage.Policy(limit: 530));

        Assert.Equal([Expired(Stored[4]), Forced(Stored[1]), Forced(Stored[5])], plan.Deletions);
        Assert.Equal([RowAlert("segments.id", again), RowAlert("segments.id", again)], plan.Alerts);
        Assert.Equal(830, plan.Summary.BytesBefore);
        Assert.Equal(530, plan.Summary.BytesAfter);
        Assert.Equal(2, plan.Summary.InvalidRows);
    }

    public static TheoryData<int, string, bool> MalformedTwins => new()
    {
        // which stored segment has the twin (0 is expired, 1 is first under pressure), what is wrong with the twin, twin listed first
        { 0, "segments.size_bytes", false },
        { 0, "segments.size_bytes", true },
        { 0, "segments.duration", false },
        { 0, "segments.duration", true },
        { 1, "segments.size_bytes", false },
        { 1, "segments.size_bytes", true },
        { 1, "segments.duration", false },
        { 1, "segments.duration", true },
    };

    [Theory]
    [MemberData(nameof(MalformedTwins))]
    public void A_good_row_that_shares_its_id_with_a_malformed_row_is_never_deleted_and_the_id_counts_once(int index, string field, bool twinFirst)
    {
        RecordedSegment good = Stored[index];
        RecordedSegment twin = field == "segments.size_bytes" ? good with { SizeBytes = -1 } : good with { Duration = TimeSpan.FromTicks(-1) };
        RecordedSegment[] rows = twinFirst ? [twin, .. Stored] : [.. Stored, twin];

        RetentionPlan plan = Footage.Plan(Footage.Snapshot(rows), Footage.Policy(limit: 400));

        // Without the twin: both expired segments go, then gate's 6 days and yard's 5 days.
        Deletion[] expected = index == 0
            ? [Expired(Stored[4]), Forced(Stored[1]), Forced(Stored[5]), Forced(Stored[2])]
            : [Expired(Stored[0]), Expired(Stored[4]), Forced(Stored[5]), Forced(Stored[2])];
        Assert.Equal(expected, plan.Deletions);
        RetentionAlert[] alerts = [RowAlert(field, good), RowAlert("segments.id", good)];
        Assert.Equal(alerts.OrderBy(x => x.Field, StringComparer.Ordinal), plan.Alerts);
        Assert.Equal(800, plan.Summary.BytesBefore);
        Assert.Equal(400, plan.Summary.BytesAfter);
        Assert.Equal(2, plan.Summary.InvalidRows);
    }

    [Fact]
    public void Rows_that_share_an_id_still_count_as_locked_footage_once()
    {
        RecordedSegment again = Stored[1] with { SizeBytes = 450 };
        RetentionSnapshot snapshot = Footage.Snapshot([.. Stored, again], locked: [Footage.LockOn(Stored[1])]);

        RetentionPlan plan = Footage.Plan(snapshot, Footage.Policy(limit: 400));

        Assert.Equal(
            [Expired(Stored[0]), Expired(Stored[4]), Forced(Stored[5]), Forced(Stored[2]), Forced(Stored[6]), Forced(Stored[3]), Forced(Stored[7])],
            plan.Deletions);
        Assert.Equal(
            [
                new RetentionAlert(RetentionAlertKind.LockedExceedsLimit, "storage.space_limit_bytes") { LockedBytes = 450, LimitBytes = 400 },
                NotMet(400, 50, 450),
                RowAlert("segments.id", again),
                RowAlert("segments.id", again),
            ],
            plan.Alerts);
        Assert.Equal(1150, plan.Summary.BytesBefore);
        Assert.Equal(450, plan.Summary.BytesAfter);
    }

    public static TheoryData<string, RecordedEvent?, LockedRange?> BadGateRows
    {
        get
        {
            RecordedEvent good = Footage.EventInside(Stored[7]) with { CameraId = "gate" };
            var range = new LockedRange("gate", Footage.Now.AddDays(-900), Footage.Now.AddDays(-899));
            return new()
            {
                { "events.end", good with { EndUtc = good.StartUtc.AddTicks(-1) }, null },
                { "events.pre_roll", good with { PreRoll = TimeSpan.FromTicks(-1) }, null },
                { "events.post_roll", good with { PostRoll = TimeSpan.MinValue }, null },
                { "locked.end", null, range with { EndUtc = range.StartUtc.AddTicks(-1) } },
            };
        }
    }

    [Theory]
    [MemberData(nameof(BadGateRows))]
    public void A_malformed_event_or_lock_row_holds_back_every_deletion_on_its_camera_and_the_others_are_planned(
        string field, RecordedEvent? badEvent, LockedRange? badLock)
    {
        RetentionSnapshot snapshot = Footage.Snapshot(
            Stored,
            badEvent is { } e ? [e] : [],
            badLock is { } l ? [l] : []);

        RetentionPlan plan = Footage.Plan(snapshot, Footage.Policy(limit: 400));

        // Gate keeps its expired segment and its three others, 400 bytes; yard gives up everything to meet the limit.
        Assert.Equal([Expired(Stored[4]), Forced(Stored[5]), Forced(Stored[6]), Forced(Stored[7])], plan.Deletions);
        Assert.Equal([RowAlert(field, "gate", badEvent?.StartUtc ?? badLock!.Value.StartUtc)], plan.Alerts);
        Assert.Equal(400, plan.Summary.BytesAfter);
        Assert.Equal(1, plan.Summary.InvalidRows);
    }

    [Fact]
    public void A_malformed_event_row_that_does_not_count_protects_nothing_so_it_is_reported_and_ignored()
    {
        RecordedEvent good = Footage.EventInside(Stored[7], counted: false) with { CameraId = "gate" };
        RecordedEvent[] bad =
        [
            good with { EndUtc = good.StartUtc.AddTicks(-1) },
            good with { StartUtc = good.StartUtc.AddHours(1), EndUtc = null, PreRoll = TimeSpan.FromTicks(-1) },
            good with { StartUtc = good.StartUtc.AddHours(2), EndUtc = null, CameraId = null! },
        ];

        RetentionPlan plan = Footage.Plan(Footage.Snapshot(Stored, bad), Footage.Policy(limit: 400));

        Assert.Equal([Expired(Stored[0]), Expired(Stored[4]), Forced(Stored[1]), Forced(Stored[5])], plan.Deletions);
        Assert.Equal(
            [
                RowAlert("events.camera_id", null, bad[2].StartUtc),
                RowAlert("events.end", "gate", bad[0].StartUtc),
                RowAlert("events.pre_roll", "gate", bad[1].StartUtc),
            ],
            plan.Alerts);
        Assert.Equal(3, plan.Summary.InvalidRows);
    }

    [Fact]
    public void When_the_held_back_camera_alone_is_over_the_limit_the_others_lose_everything_and_it_loses_nothing()
    {
        RecordedEvent bad = Footage.EventInside(Stored[1]) with { EndUtc = Stored[1].Id.StartUtc };

        RetentionPlan plan = Footage.Plan(Footage.Snapshot(Stored, [bad]), Footage.Policy(limit: 399));

        Assert.Equal([Expired(Stored[4]), Forced(Stored[5]), Forced(Stored[6]), Forced(Stored[7])], plan.Deletions);
        Assert.Equal([NotMet(399, 1, 400), RowAlert("events.end", "gate", bad.StartUtc)], plan.Alerts);
        Assert.Equal(400, plan.Summary.BytesAfter);
        Assert.Equal(399, plan.Summary.LimitBytes);
    }

    [Fact]
    public void A_malformed_event_or_lock_row_that_names_no_camera_gives_an_empty_plan()
    {
        RecordedEvent good = Footage.EventInside(Stored[7]);
        RetentionPolicy policy = Footage.Policy(limit: 400);

        RetentionPlan noEventCamera = Footage.Plan(Footage.Snapshot(Stored, [good with { CameraId = null! }]), policy);
        RetentionPlan noLockCamera = Footage.Plan(Footage.Snapshot(Stored, locked: [Footage.LockOn(Stored[7]) with { CameraId = null! }]), policy);

        Assert.Empty(noEventCamera.Deletions);
        Assert.Equal([NotMet(400, 400, 800), RowAlert("events.camera_id", null, good.StartUtc)], noEventCamera.Alerts);

        // Pressure was called for and could take nothing: no cutoff, no reach.
        Assert.Null(noEventCamera.Summary.CutoffAgeDays);
        Assert.All(noEventCamera.Summary.Cameras, c => Assert.Equal(new CameraReach(c.CameraId, null, null), c));
        Assert.Equal(800, noEventCamera.Summary.BytesBefore);
        Assert.Equal(800, noEventCamera.Summary.BytesAfter);
        Assert.Equal(1, noEventCamera.Summary.InvalidRows);
        Assert.Empty(noLockCamera.Deletions);
        Assert.Equal([NotMet(400, 400, 800), RowAlert("locked.camera_id", null, Footage.LockOn(Stored[7]).StartUtc)], noLockCamera.Alerts);
    }

    [Fact]
    public void An_event_or_lock_on_a_camera_without_stored_footage_is_not_malformed()
    {
        RecordedEvent elsewhere = Footage.EventInside(Stored[7]) with { CameraId = "attic" };
        var range = new LockedRange("attic", Footage.Now.AddDays(-2), Footage.Now);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot(Stored, [elsewhere], [range]), Footage.Policy(limit: 400));

        Assert.Equal([Expired(Stored[0]), Expired(Stored[4]), Forced(Stored[1]), Forced(Stored[5])], plan.Deletions);
        Assert.Empty(plan.Alerts);
    }

    [Fact]
    public void Valid_rows_of_a_held_back_camera_still_lock_and_protect_nothing_wrongly_elsewhere()
    {
        // The bad row is on gate. A good lock on yard still keeps yard's expired segment.
        RecordedEvent bad = Footage.EventInside(Stored[1]) with { PreRoll = TimeSpan.FromTicks(-1) };

        RetentionPlan plan = Footage.Plan(Footage.Snapshot(Stored, [bad], [Footage.LockOn(Stored[4])]), Footage.Policy(limit: 700));

        Assert.Equal([Forced(Stored[5])], plan.Deletions);
        Assert.Equal([RowAlert("events.pre_roll", "gate", bad.StartUtc)], plan.Alerts);
    }

    [Fact]
    public void Many_bad_rows_are_all_counted_and_the_first_hundred_are_listed_in_an_order_that_does_not_depend_on_the_input()
    {
        var random = new Random(3);
        RecordedSegment[] bad =
        [
            .. Enumerable.Range(0, 250).Select(i => new RecordedSegment(
                new SegmentId(i % 2 == 0 ? "gate" : "yard", i % 3 == 0 ? StreamRole.Main : StreamRole.Sub, Footage.Now.AddDays(-500).AddMinutes(i)),
                i % 5 == 0 ? -Footage.Minute : Footage.Minute,
                i % 5 == 0 ? 10 : -10)),
        ];
        RecordedEvent badEvent = Footage.EventInside(Stored[7]) with { CameraId = "porch", PostRoll = TimeSpan.FromTicks(-1) };
        RecordedSegment[] oneOrder = [.. Stored, .. bad];
        RecordedSegment[] otherOrder = [.. oneOrder.OrderBy(_ => random.Next())];

        RetentionPlan plan = Footage.Plan(Footage.Snapshot(oneOrder, [badEvent]), Footage.Policy(limit: 900));
        RetentionPlan reordered = Footage.Plan(Footage.Snapshot(otherOrder, [badEvent]), Footage.Policy(limit: 900));

        Assert.Equal([Expired(Stored[0]), Expired(Stored[4]), Forced(Stored[1]), Forced(Stored[5])], plan.Deletions);
        Assert.Equal(251, plan.Summary.InvalidRows);
        Assert.Equal(RetentionPlanner.MaxRowAlerts, plan.Alerts.Count);
        Assert.All(plan.Alerts, a => Assert.Equal(RetentionAlertKind.SnapshotRowInvalid, a.Kind));
        Assert.Equal(RowAlert("events.post_roll", "porch", badEvent.StartUtc), plan.Alerts[0]);
        Assert.Equal(900, plan.Summary.BytesAfter);
        Footage.AssertSamePlan(plan, reordered);
    }
}
