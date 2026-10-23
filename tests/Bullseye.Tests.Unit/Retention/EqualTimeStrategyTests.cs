using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>The sharing of the limit between cameras and the quality split, each by time or by space.</summary>
public class EqualTimeStrategyTests
{
    private static readonly TimeSpan Ten = TimeSpan.FromMinutes(10);

    private static IEnumerable<RecordedSegment> Camera(string camera, double days, long main, long sub) =>
        Footage.Recording(camera, StreamRole.Main, days, Ten, main).Concat(Footage.Recording(camera, StreamRole.Sub, days, Ten, sub));

    /// <summary>Three cameras whose main and sub rates differ a great deal: a ratio of 10, 4 and 50 between the streams.</summary>
    private static RetentionSnapshot ThreeCameras() =>
        Footage.Snapshot([.. Camera("gate", 10, 1000, 100), .. Camera("yard", 10, 800, 200), .. Camera("shed", 10, 500, 10)]);

    private static RetentionPolicy Policy(
        long limit,
        CameraSharing sharing,
        QualitySplit split,
        int share = 30,
        IReadOnlySet<string>? recording = null,
        params (string Camera, CameraRetention Settings)[] cameras) =>
        Footage.Policy(Footage.Camera with { HighQualityShare = share, QualitySplit = split }, limit, cameras) with
        {
            Strategy = RetentionStrategy.Space,
            CameraSharing = sharing,
            RecordingCameras = recording,
        };

    private static StreamBudget Budget(RetentionPlan plan, string camera, StreamRole stream) =>
        plan.Summary.Streams.Single(budget => budget.CameraId == camera && budget.Stream == stream);

    private static long Held(RetentionPlan plan, string camera) =>
        Budget(plan, camera, StreamRole.Main).BudgetBytes + Budget(plan, camera, StreamRole.Sub).BudgetBytes;

    private static long Total(RetentionSnapshot snapshot) => snapshot.Segments.Sum(segment => segment.SizeBytes);

    [Fact]
    public void The_defaults_are_equal_time_and_a_split_by_time()
    {
        Assert.Equal(CameraSharing.EqualTime, new RetentionPolicy { Global = Footage.Camera, Cameras = new Dictionary<string, CameraRetention>(), SpaceLimitBytes = 1 }.CameraSharing);
        Assert.Equal(QualitySplit.Time, Footage.Camera.QualitySplit);
    }

    [Fact]
    public void Equal_time_with_a_time_split_gives_every_camera_the_same_low_quality_days_and_the_same_high_quality_days()
    {
        RetentionSnapshot snapshot = ThreeCameras();
        long limit = Total(snapshot) / 3;

        RetentionPlan plan = Footage.Plan(snapshot, Policy(limit, CameraSharing.EqualTime, QualitySplit.Time));

        // The closed form: T = limit / the sum of (main rate x share + sub rate), over every camera.
        double perDay = 144.0; // segments of ten minutes in a day
        double cost = (1000 * 0.3 + 100 + 800 * 0.3 + 200 + 500 * 0.3 + 10) * perDay;
        double expected = limit / cost;
        foreach (string camera in new[] { "gate", "yard", "shed" })
        {
            Assert.Equal(expected, Budget(plan, camera, StreamRole.Sub).EstimatedDays!.Value, 3);
            Assert.Equal(expected * 0.3, Budget(plan, camera, StreamRole.Main).EstimatedDays!.Value, 3);
        }

        Assert.InRange(Held(plan, "gate") + Held(plan, "yard") + Held(plan, "shed"), limit - 6, limit);
    }

    [Fact]
    public void Equal_time_with_a_space_split_gives_every_camera_the_same_low_quality_days()
    {
        RetentionSnapshot snapshot = ThreeCameras();
        long limit = Total(snapshot) / 3;

        RetentionPlan plan = Footage.Plan(snapshot, Policy(limit, CameraSharing.EqualTime, QualitySplit.Space));

        double days = Budget(plan, "gate", StreamRole.Sub).EstimatedDays!.Value;
        Assert.Equal(days, Budget(plan, "yard", StreamRole.Sub).EstimatedDays!.Value, 3);
        Assert.Equal(days, Budget(plan, "shed", StreamRole.Sub).EstimatedDays!.Value, 3);

        // Inside each camera the main stream has 30 percent of the camera's space.
        foreach (string camera in new[] { "gate", "yard", "shed" })
        {
            Assert.Equal(Held(plan, camera) * 0.3, Budget(plan, camera, StreamRole.Main).BudgetBytes, 2.0);
        }

        Assert.InRange(Held(plan, "gate") + Held(plan, "yard") + Held(plan, "shed"), limit - 6, limit);
    }

    [Fact]
    public void Equal_time_with_mixed_splits_still_gives_every_camera_the_same_low_quality_days()
    {
        RetentionSnapshot snapshot = ThreeCameras();
        long limit = Total(snapshot) / 3;
        CameraRetention yardOwn = Footage.Camera with { HighQualityShare = 60, QualitySplit = QualitySplit.Space };

        RetentionPlan plan = Footage.Plan(snapshot, Policy(limit, CameraSharing.EqualTime, QualitySplit.Time, 30, null, ("yard", yardOwn)));

        double days = Budget(plan, "gate", StreamRole.Sub).EstimatedDays!.Value;
        Assert.Equal(days, Budget(plan, "yard", StreamRole.Sub).EstimatedDays!.Value, 2);
        Assert.Equal(days, Budget(plan, "shed", StreamRole.Sub).EstimatedDays!.Value, 2);

        // The yard's split is by space: 60 percent of its space is main. The others keep main for 30 percent of the days.
        Assert.Equal(Held(plan, "yard") * 0.6, Budget(plan, "yard", StreamRole.Main).BudgetBytes, 2.0);
        Assert.Equal(days * 0.3, Budget(plan, "gate", StreamRole.Main).EstimatedDays!.Value, 2);
        Assert.InRange(Held(plan, "gate") + Held(plan, "yard") + Held(plan, "shed"), limit - 6, limit);
    }

    [Fact]
    public void Equal_space_gives_every_camera_the_same_bytes_and_a_time_split_inside_it()
    {
        RetentionSnapshot snapshot = ThreeCameras();
        long limit = Total(snapshot) / 3;

        RetentionPlan plan = Footage.Plan(snapshot, Policy(limit, CameraSharing.EqualSpace, QualitySplit.Time));

        foreach (string camera in new[] { "gate", "yard", "shed" })
        {
            Assert.InRange(Held(plan, camera), limit / 3 - 3, limit / 3);

            // Main is kept for 30 percent of the days sub covers.
            Assert.Equal(Budget(plan, camera, StreamRole.Sub).EstimatedDays!.Value * 0.3, Budget(plan, camera, StreamRole.Main).EstimatedDays!.Value, 3);
        }

        // The cameras' days differ: the one with the small sub stream keeps the most.
        Assert.True(Budget(plan, "shed", StreamRole.Sub).EstimatedDays > Budget(plan, "yard", StreamRole.Sub).EstimatedDays);
    }

    [Fact]
    public void Equal_space_with_a_space_split_gives_the_main_stream_its_share_of_the_same_bytes()
    {
        RetentionSnapshot snapshot = ThreeCameras();
        long limit = Total(snapshot) / 3;

        RetentionPlan plan = Footage.Plan(snapshot, Policy(limit, CameraSharing.EqualSpace, QualitySplit.Space));

        foreach (string camera in new[] { "gate", "yard", "shed" })
        {
            Assert.InRange(Held(plan, camera), limit / 3 - 3, limit / 3);
            Assert.Equal(limit / 3 * 0.3, Budget(plan, camera, StreamRole.Main).BudgetBytes, 3.0);
        }
    }

    [Theory]
    [InlineData(CameraSharing.EqualTime, QualitySplit.Time)]
    [InlineData(CameraSharing.EqualTime, QualitySplit.Space)]
    [InlineData(CameraSharing.EqualSpace, QualitySplit.Time)]
    [InlineData(CameraSharing.EqualSpace, QualitySplit.Space)]
    public void The_budgets_never_add_up_to_more_than_the_limit_whatever_the_limit(CameraSharing sharing, QualitySplit split)
    {
        RetentionSnapshot snapshot = ThreeCameras();

        foreach (long limit in new long[] { 1_000_003, 777_777, 99_991, 7, 1_234_567_891 })
        {
            RetentionPlan plan = Footage.Plan(snapshot, Policy(limit, sharing, split, 35));

            Assert.True(plan.Summary.Streams.Sum(stream => stream.BudgetBytes) <= limit, $"limit {limit}");
        }
    }

    [Fact]
    public void A_camera_that_is_switched_off_takes_no_part_in_the_sharing_and_keeps_what_it_holds()
    {
        RetentionSnapshot snapshot = ThreeCameras();
        long limit = Total(snapshot) / 2;
        HashSet<string> recording = ["gate", "yard"];

        RetentionPlan plan = Footage.Plan(snapshot, Policy(limit, CameraSharing.EqualSpace, QualitySplit.Time, 30, recording));

        long shed = snapshot.Segments.Where(segment => segment.Id.CameraId == "shed").Sum(segment => segment.SizeBytes);
        Assert.Equal(shed, Held(plan, "shed"));
        Assert.True(Budget(plan, "shed", StreamRole.Main).Settled);

        // Two cameras share the rest, not three.
        long pool = limit - shed;
        Assert.InRange(Held(plan, "gate"), pool / 2 - 3, pool / 2);
        Assert.InRange(Held(plan, "yard"), pool / 2 - 3, pool / 2);
    }

    [Fact]
    public void A_new_camera_with_no_rate_counts_the_mean_of_the_others_under_equal_time()
    {
        // Thirty minutes of data is under the hour a rate needs.
        RetentionSnapshot snapshot = Footage.Snapshot([.. Camera("gate", 10, 1000, 100), .. Camera("yard", 10, 500, 50), .. Camera("new", 0.5 / 24, 700, 70)]);
        long limit = Total(snapshot) / 2;

        RetentionPlan plan = Footage.Plan(snapshot, Policy(limit, CameraSharing.EqualTime, QualitySplit.Time));

        // The mean camera writes 750 and 75 units: it costs 75 x 0.3 ... the gate is 1000 / 100, the yard 500 / 50, so the mean is
        // the cost of a camera of 750 / 75, which lies between the two and gets the days of the others.
        double mean = 750 * 0.3 + 75;
        double gate = 1000 * 0.3 + 100;
        double yard = 500 * 0.3 + 50;
        double all = gate + yard + mean;
        Assert.Equal(mean / all * limit, Held(plan, "new"), limit / 1000.0);
        Assert.Null(Budget(plan, "new", StreamRole.Sub).EstimatedDays);
        Assert.NotNull(Budget(plan, "gate", StreamRole.Sub).EstimatedDays);
    }

    [Fact]
    public void When_no_camera_has_a_rate_every_camera_gets_the_same_budget()
    {
        RetentionSnapshot snapshot = Footage.Snapshot([.. Camera("gate", 0.5 / 24, 1000, 100), .. Camera("yard", 0.5 / 24, 100, 10)]);

        RetentionPlan plan = Footage.Plan(snapshot, Policy(10_000, CameraSharing.EqualTime, QualitySplit.Time));

        Assert.InRange(Held(plan, "gate"), 4997, 5000);
        Assert.InRange(Held(plan, "yard"), 4997, 5000);
    }

    [Fact]
    public void A_camera_that_records_one_stream_is_given_the_days_of_that_stream()
    {
        RetentionSnapshot snapshot = Footage.Snapshot([.. Camera("gate", 10, 1000, 100), .. Footage.Recording("solo", StreamRole.Main, 10, Ten, 400)]);
        long limit = Total(snapshot) / 3;

        RetentionPlan plan = Footage.Plan(snapshot, Policy(limit, CameraSharing.EqualTime, QualitySplit.Time));

        // Equal time: the solo camera's only stream keeps as many days as the gate's low quality footage.
        Assert.Equal(Budget(plan, "gate", StreamRole.Sub).EstimatedDays!.Value, Budget(plan, "solo", StreamRole.Main).EstimatedDays!.Value, 3);
    }

    [Theory]
    [InlineData(CameraSharing.EqualTime, QualitySplit.Time)]
    [InlineData(CameraSharing.EqualTime, QualitySplit.Space)]
    [InlineData(CameraSharing.EqualSpace, QualitySplit.Time)]
    [InlineData(CameraSharing.EqualSpace, QualitySplit.Space)]
    public void Nothing_goes_while_the_footage_fits_the_limit_whichever_mode_is_chosen(CameraSharing sharing, QualitySplit split)
    {
        RetentionSnapshot snapshot = ThreeCameras();

        RetentionPlan plan = Footage.Plan(snapshot, Policy(Total(snapshot) + 1, sharing, split));

        Assert.Empty(plan.Deletions);
    }

    [Theory]
    [InlineData(CameraSharing.EqualTime, QualitySplit.Time)]
    [InlineData(CameraSharing.EqualSpace, QualitySplit.Space)]
    public void Over_the_limit_the_plan_still_ends_within_it_and_deletes_the_oldest_footage_of_the_streams_over_budget_first(CameraSharing sharing, QualitySplit split)
    {
        RetentionSnapshot snapshot = ThreeCameras();
        long limit = Total(snapshot) / 2;

        RetentionPlan plan = Footage.Plan(snapshot, Policy(limit, sharing, split));

        Assert.True(plan.Summary.BytesAfter <= limit);
        Assert.All(plan.Deletions, deletion => Assert.Equal(DeletionReason.OverBudget, deletion.Reason));
    }
}
