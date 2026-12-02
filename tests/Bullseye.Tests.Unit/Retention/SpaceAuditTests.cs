using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>
/// The space audit (space handling is critical, so every case gets a failing test
/// first): the planner's cases the other retention tests do not pin yet, each a rule of the retention design.
/// </summary>
public class SpaceAuditTests
{
    private static readonly TimeSpan Ten = TimeSpan.FromMinutes(10);

    /// <summary>Ten-minute segments of both streams, the newest ending now.</summary>
    private static IEnumerable<RecordedSegment> Camera(string camera, double days, long main, long sub) =>
        Footage.Recording(camera, StreamRole.Main, days, Ten, main).Concat(Footage.Recording(camera, StreamRole.Sub, days, Ten, sub));

    /// <summary>
    /// The owner's settings of 2026-11-04: the automatic strategy, the history shared by time with 30 % of it in high quality,
    /// event footage a 20 % share of the space with the camera's own quality split.
    /// </summary>
    private static RetentionPolicy Owners(long limit, IReadOnlySet<string>? recording = null) =>
        Footage.Policy(
            Footage.Camera with
            {
                HighQualityShare = 30,
                QualitySplit = QualitySplit.Time,
                EventMode = EventFootageMode.Share,
                EventSpacePercent = 20,
                EventQuality = EventFootageQuality.Split,
            },
            limit) with
        {
            Strategy = RetentionStrategy.Space,
            CameraSharing = CameraSharing.EqualTime,
            RecordingCameras = recording,
        };

    private static long Total(RetentionSnapshot snapshot) => snapshot.Segments.Sum(segment => segment.SizeBytes);

    private static int Count(RetentionPlan plan, RetentionAlertKind kind) => plan.Alerts.Count(alert => alert.Kind == kind);

    // ---- Limits ----

    [Fact]
    public void The_owners_case_a_limit_over_what_the_disk_holds_keeps_the_footage_under_what_the_disk_holds_and_says_so_once()
    {
        RetentionSnapshot snapshot = Footage.Snapshot([.. Camera("gate", 4, 300, 100), .. Camera("yard", 4, 200, 50)]);
        long stored = Total(snapshot);
        long limit = stored;              // the 512 GB asked for
        long holds = stored * 508 / 512;  // the 508 GB the disk holds

        RetentionPlan plan = Footage.Plan(snapshot with { FilesystemCapacityBytes = holds }, Owners(limit));

        Assert.Equal(holds, plan.Summary.LimitBytes);
        Assert.True(plan.Summary.BytesAfter <= holds);
        Assert.Equal(1, Count(plan, RetentionAlertKind.LimitUnreachable));
        Assert.Equal(0, Count(plan, RetentionAlertKind.LimitNotMet));
        Assert.Equal(0, Count(plan, RetentionAlertKind.PolicyInvalid));

        // It gives up no more than it must: what is kept is within one segment of what the disk holds.
        Assert.True(plan.Summary.BytesAfter > holds - 300, $"kept {plan.Summary.BytesAfter} of {holds}");
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void The_unreachable_alert_is_raised_only_when_the_disk_holds_less_than_the_limit(long missing, bool raised)
    {
        RetentionSnapshot snapshot = Footage.Snapshot([Footage.AgedDays("gate", StreamRole.Sub, 1)], filesystem: 1_000 - missing);

        RetentionPlan plan = Footage.Plan(snapshot, Footage.Policy(limit: 1_000));

        Assert.Equal(raised ? 1 : 0, Count(plan, RetentionAlertKind.LimitUnreachable));
        Assert.Equal(1_000 - missing, plan.Summary.LimitBytes);
    }

    [Fact]
    public void A_limit_too_small_for_the_newest_hour_of_sub_keeps_that_hour_and_says_the_limit_is_not_met()
    {
        RetentionSnapshot snapshot = Footage.Snapshot(Camera("gate", 1, 300, 100));

        RetentionPlan plan = Footage.Plan(snapshot, Owners(limit: 100));

        // The newest hour of sub is six segments of 100; all main footage may go.
        Assert.Equal(600, plan.Summary.BytesAfter);
        RetentionAlert alert = Assert.Single(plan.Alerts, a => a.Kind == RetentionAlertKind.LimitNotMet);
        Assert.Equal(500, alert.OverLimitBytes);
    }

    [Fact]
    public void A_limit_lowered_and_raised_again_deletes_down_to_the_lower_one_and_nothing_more_once_raised()
    {
        RetentionSnapshot snapshot = Footage.Snapshot(Camera("gate", 4, 300, 100));
        long stored = Total(snapshot);

        RetentionPlan lowered = Footage.Plan(snapshot, Owners(stored / 2));
        var kept = Footage.Snapshot(Footage.Left(snapshot, lowered));
        RetentionPlan raised = Footage.Plan(kept, Owners(stored));

        Assert.True(lowered.Summary.BytesAfter <= stored / 2);
        Assert.Empty(raised.Deletions);
        Assert.Empty(raised.Alerts);
    }

    // ---- Shares ----

    [Fact]
    public void Under_equal_time_a_recording_camera_with_no_footage_yet_leaves_no_space_unused()
    {
        RetentionSnapshot snapshot = Footage.Snapshot(Camera("gate", 4, 300, 100));
        long limit = Total(snapshot) / 2;

        RetentionPlan plan = Footage.Plan(snapshot, Owners(limit, recording: new HashSet<string>(StringComparer.Ordinal) { "gate", "new" }));

        // The budget of the camera with no footage is held for it, but footage that fits the limit is never deleted for it.
        Assert.True(plan.Summary.BytesAfter <= limit);
        Assert.True(plan.Summary.BytesAfter > limit - 300, $"kept {plan.Summary.BytesAfter} of {limit}");
    }

    [Fact]
    public void An_event_share_with_no_events_leaves_the_whole_limit_to_regular_footage()
    {
        RetentionSnapshot snapshot = Footage.Snapshot([.. Camera("gate", 4, 300, 100), .. Camera("yard", 4, 200, 50)]);
        long limit = Total(snapshot) / 2;

        RetentionPlan plan = Footage.Plan(snapshot, Owners(limit));

        Assert.True(plan.Summary.BytesAfter <= limit);
        Assert.True(plan.Summary.BytesAfter > limit - 300, $"kept {plan.Summary.BytesAfter} of {limit}");
        Assert.All(plan.Deletions, deletion => Assert.Equal(FootageClass.Regular, deletion.Class));
    }

    [Fact]
    public void Under_equal_time_thirty_seventy_every_camera_keeps_the_same_low_quality_days_and_main_thirty_percent_of_them()
    {
        RetentionSnapshot snapshot = Footage.Snapshot([.. Camera("gate", 6, 600, 100), .. Camera("yard", 6, 200, 50)]);

        RetentionPlan plan = Footage.Plan(snapshot, Owners(Total(snapshot) / 3));

        double SubDays(string camera) => plan.Summary.Streams.Single(s => s.CameraId == camera && s.Stream == StreamRole.Sub).EstimatedDays!.Value;
        double MainDays(string camera) => plan.Summary.Streams.Single(s => s.CameraId == camera && s.Stream == StreamRole.Main).EstimatedDays!.Value;
        Assert.Equal(SubDays("gate"), SubDays("yard"), 2);
        Assert.Equal(0.3 * SubDays("gate"), MainDays("gate"), 2);
        Assert.Equal(0.3 * SubDays("yard"), MainDays("yard"), 2);
    }

    [Fact]
    public void Locked_footage_over_the_limit_under_the_space_strategy_keeps_every_lock_deletes_what_may_go_and_says_so()
    {
        RecordedSegment[] segments = [.. Camera("gate", 1, 300, 100)];
        RecordedSegment[] locked = [.. segments.Where(s => s.Id.Stream == StreamRole.Main).Take(20)];
        RetentionSnapshot snapshot = Footage.Snapshot(segments, locked: locked.Select(Footage.LockOn));

        RetentionPlan plan = Footage.Plan(snapshot, Owners(limit: 3_000));

        var gone = plan.Deletions.Select(d => d.Segment).ToHashSet();
        Assert.DoesNotContain(locked, s => gone.Contains(s.Id));
        RetentionAlert alert = Assert.Single(plan.Alerts, a => a.Kind == RetentionAlertKind.LockedExceedsLimit);
        Assert.Equal(8_000, alert.LockedBytes);
        Assert.Equal(3_000, alert.LimitBytes);

        // A lock holds both streams of its time: the newest 200 minutes, which hold the newest hour of sub. All else went.
        Assert.Equal(8_000, plan.Summary.BytesAfter);
    }

    // ---- Time ----

    [Fact]
    public void Footage_stamped_in_the_future_after_the_clock_went_back_is_never_expired_and_goes_last_for_space()
    {
        RecordedSegment future = Footage.Segment("gate", StreamRole.Sub, Footage.Now.AddDays(2));
        RecordedSegment old = Footage.AgedDays("gate", StreamRole.Sub, 1);
        RecordedSegment older = Footage.AgedDays("gate", StreamRole.Sub, 2);

        RetentionPlan days = Footage.Plan(Footage.Snapshot([future, old, older]), Footage.Policy(Footage.Camera with { TotalDays = 1.5 }));
        RetentionPlan space = Footage.Plan(Footage.Snapshot([future, old, older]), Footage.Policy(limit: 200));

        Assert.Equal([older.Id], days.Deletions.Select(d => d.Segment));
        Assert.Equal([older.Id], space.Deletions.Select(d => d.Segment));
    }

    [Fact]
    public void A_clock_that_jumped_forward_ages_footage_by_the_new_clock_question_for_the_owner()
    {
        // The spec does not say what a clock jump forward does. Pinned as it is today, as an owner question: a pass on a clock a
        // month fast expires every segment older than the total days by that clock.
        RecordedSegment[] segments = [Footage.AgedDays("gate", StreamRole.Sub, 1), Footage.AgedDays("gate", StreamRole.Sub, 10)];

        RetentionPlan plan = Footage.Plan(Footage.Snapshot(segments), now: Footage.Now.AddDays(30));

        Assert.Equal(segments.Select(s => s.Id).OrderBy(id => id.StartUtc), plan.Deletions.Select(d => d.Segment));
        Assert.All(plan.Deletions, d => Assert.Equal(DeletionReason.Expired, d.Reason));
    }

    [Fact]
    public void Ages_are_counted_in_instants_so_a_clock_shift_for_summer_time_changes_nothing()
    {
        // The night the clocks go forward: the same instants written with the offset before and after the change.
        RecordedSegment[] segments = [.. Camera("gate", 3, 300, 100)];
        RecordedSegment[] shifted = [.. segments.Select(s => s with { Id = s.Id with { StartUtc = s.Id.StartUtc.ToOffset(TimeSpan.FromHours(2)) } })];
        RetentionPolicy policy = Owners(segments.Sum(s => s.SizeBytes) / 2);

        RetentionPlan plain = Footage.Plan(Footage.Snapshot(segments), policy);
        RetentionPlan summer = Footage.Plan(Footage.Snapshot(shifted), policy, Footage.Now.ToOffset(TimeSpan.FromHours(1)));

        Assert.Equal(plain.Deletions.Select(d => (d.Segment.StartUtc.UtcTicks, d.Bytes, d.Reason)), summer.Deletions.Select(d => (d.Segment.StartUtc.UtcTicks, d.Bytes, d.Reason)));
        Assert.Equal(plain.Summary.BytesAfter, summer.Summary.BytesAfter);
    }

    [Fact]
    public void Max_days_and_the_space_limit_together_keep_the_shorter_of_the_two()
    {
        RetentionSnapshot snapshot = Footage.Snapshot(Camera("gate", 6, 300, 100));
        RetentionPolicy capped = Owners(Total(snapshot)) with { Global = Owners(1).Global with { MaxDays = 2 } };
        RetentionPolicy tight = Owners(Total(snapshot) / 6) with { Global = Owners(1).Global with { MaxDays = 5 } };

        RetentionPlan byDays = Footage.Plan(snapshot, capped);
        RetentionPlan bySpace = Footage.Plan(snapshot, tight);

        Assert.All(Footage.Left(snapshot, byDays), s => Assert.True(Footage.AgeDays(s) < 2));
        Assert.True(bySpace.Summary.BytesAfter <= Total(snapshot) / 6);
        Assert.Contains(bySpace.Deletions, d => d.Reason != DeletionReason.Expired);
    }
}
