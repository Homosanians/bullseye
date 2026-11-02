using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>The space strategy: the limit shared by measured rate, the main/sub split, and what goes first.</summary>
public class SpaceStrategyTests
{
    private static readonly TimeSpan Ten = TimeSpan.FromMinutes(10);

    /// <summary>A camera that records both streams: <paramref name="main"/> and <paramref name="sub"/> bytes per ten minutes.</summary>
    private static IEnumerable<RecordedSegment> Camera(string camera, double days, long main, long sub) =>
        Footage.Recording(camera, StreamRole.Main, days, Ten, main).Concat(Footage.Recording(camera, StreamRole.Sub, days, Ten, sub));

    private static RetentionPolicy Space(
        long limit,
        int share = 30,
        double? maxDays = null,
        IReadOnlySet<string>? recording = null,
        IReadOnlySet<string>? configured = null,
        params (string Camera, CameraRetention Settings)[] cameras) =>
        Footage.Policy(Footage.Camera with { HighQualityShare = share, MaxDays = maxDays, QualitySplit = QualitySplit.Space }, limit, cameras) with
        {
            Strategy = RetentionStrategy.Space,
            RecordingCameras = recording,
            ConfiguredCameras = configured,
        };

    [Fact]
    public void A_removed_camera_gives_up_its_footage_first_and_only_as_much_as_the_limit_needs()
    {
        // The yard was removed; its footage is older than the gate's, and the disk is a little short.
        RecordedSegment[] yard = [.. Camera("yard", 5, 500, 50)];
        RecordedSegment[] gate = [.. Camera("gate", 3, 1000, 100)];
        RetentionSnapshot snapshot = Footage.Snapshot([.. yard, .. gate]);
        long limit = Total(snapshot) - 100_000;

        RetentionPlan plan = Footage.Plan(snapshot, Space(limit, recording: new HashSet<string> { "gate" }, configured: new HashSet<string> { "gate" }));

        Assert.NotEmpty(plan.Deletions);
        Assert.All(plan.Deletions, deletion => Assert.Equal("yard", deletion.Segment.CameraId));
        Assert.True(plan.Summary.BytesAfter <= limit);
        Assert.True(plan.Deletions.Sum(deletion => deletion.Bytes) < Total(Footage.Snapshot(yard)));
        Assert.False(Budget(plan, "yard", StreamRole.Main).Settled);
        Assert.Equal(0, Budget(plan, "yard", StreamRole.Main).BudgetBytes);
    }

    [Fact]
    public void A_camera_that_is_switched_off_but_still_there_keeps_its_footage_while_the_others_fit()
    {
        RecordedSegment[] yard = [.. Camera("yard", 5, 500, 50)];
        RecordedSegment[] gate = [.. Camera("gate", 10, 1000, 100)];
        RetentionSnapshot snapshot = Footage.Snapshot([.. yard, .. gate]);
        long limit = Total(snapshot) - 200_000;

        RetentionPlan plan = Footage.Plan(snapshot, Space(limit, recording: new HashSet<string> { "gate" }, configured: new HashSet<string> { "gate", "yard" }));

        Assert.DoesNotContain(plan.Deletions, deletion => deletion.Segment.CameraId == "yard");
        Assert.True(Budget(plan, "yard", StreamRole.Main).Settled);
    }

    private static StreamBudget Budget(RetentionPlan plan, string camera, StreamRole stream) =>
        plan.Summary.Streams.Single(budget => budget.CameraId == camera && budget.Stream == stream);

    private static long Total(RetentionSnapshot snapshot) => snapshot.Segments.Sum(segment => segment.SizeBytes);

    [Fact]
    public void The_limit_is_shared_between_cameras_in_proportion_to_their_measured_rate()
    {
        // The gate writes twice what the yard writes.
        RetentionSnapshot snapshot = Footage.Snapshot([.. Camera("gate", 10, 1000, 100), .. Camera("yard", 10, 500, 50)]);
        long limit = Total(snapshot) / 2;

        RetentionPlan plan = Footage.Plan(snapshot, Space(limit));

        long gate = Budget(plan, "gate", StreamRole.Main).BudgetBytes + Budget(plan, "gate", StreamRole.Sub).BudgetBytes;
        long yard = Budget(plan, "yard", StreamRole.Main).BudgetBytes + Budget(plan, "yard", StreamRole.Sub).BudgetBytes;
        Assert.Equal(2.0, (double)gate / yard, 3);
        Assert.InRange(gate + yard, limit - 4, limit);
    }

    [Fact]
    public void Every_camera_gets_about_the_same_history_whatever_it_writes()
    {
        RetentionSnapshot snapshot = Footage.Snapshot([.. Camera("gate", 10, 1000, 100), .. Camera("yard", 10, 500, 50)]);

        RetentionPlan plan = Footage.Plan(snapshot, Space(Total(snapshot) / 2));

        double gate = Budget(plan, "gate", StreamRole.Main).EstimatedDays!.Value;
        double yard = Budget(plan, "yard", StreamRole.Main).EstimatedDays!.Value;
        Assert.Equal(gate, yard, 3);
        Assert.Equal(Budget(plan, "gate", StreamRole.Sub).EstimatedDays!.Value, Budget(plan, "yard", StreamRole.Sub).EstimatedDays!.Value, 3);
    }

    [Fact]
    public void A_camera_with_less_than_an_hour_of_data_weighs_the_mean_of_the_others_and_is_estimating()
    {
        // Three segments of ten minutes is thirty minutes of data.
        RetentionSnapshot snapshot = Footage.Snapshot([.. Camera("gate", 10, 1000, 100), .. Camera("yard", 10, 500, 50), .. Camera("new", 0.5 / 24, 700, 70)]);
        long limit = Total(snapshot) / 2;

        RetentionPlan plan = Footage.Plan(snapshot, Space(limit));

        // The gate writes 158 400 bytes a day and the yard 79 200: the mean is 118 800, a third of the three.
        long fresh = Budget(plan, "new", StreamRole.Main).BudgetBytes + Budget(plan, "new", StreamRole.Sub).BudgetBytes;
        Assert.Equal(limit / 3.0, fresh, limit / 1000.0);
        Assert.Null(Budget(plan, "new", StreamRole.Main).EstimatedDays);
        Assert.Null(Budget(plan, "new", StreamRole.Main).BytesPerDay);
        Assert.NotNull(Budget(plan, "gate", StreamRole.Main).EstimatedDays);
    }

    [Fact]
    public void When_no_camera_has_an_hour_of_data_the_cameras_share_equally_and_all_are_estimating()
    {
        RetentionSnapshot snapshot = Footage.Snapshot([.. Camera("gate", 0.5 / 24, 1000, 100), .. Camera("yard", 0.5 / 24, 100, 10)]);

        RetentionPlan plan = Footage.Plan(snapshot, Space(10_000));

        long gate = Budget(plan, "gate", StreamRole.Main).BudgetBytes + Budget(plan, "gate", StreamRole.Sub).BudgetBytes;
        long yard = Budget(plan, "yard", StreamRole.Main).BudgetBytes + Budget(plan, "yard", StreamRole.Sub).BudgetBytes;
        Assert.InRange(gate, 4999, 5000);
        Assert.InRange(yard, 4999, 5000);
        Assert.All(plan.Summary.Streams, budget => Assert.Null(budget.EstimatedDays));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(30)]
    [InlineData(90)]
    public void The_main_stream_gets_the_share_of_the_cameras_space_and_the_sub_stream_the_rest(int share)
    {
        RetentionSnapshot snapshot = Footage.Snapshot(Camera("gate", 10, 1000, 100));
        long limit = 1_000_000;

        RetentionPlan plan = Footage.Plan(snapshot, Space(limit, share));

        long main = Budget(plan, "gate", StreamRole.Main).BudgetBytes;
        long sub = Budget(plan, "gate", StreamRole.Sub).BudgetBytes;
        Assert.Equal(limit * share / 100.0, main, 1.0);
        Assert.InRange(main + sub, limit - 1, limit);
    }

    [Fact]
    public void A_camera_that_records_one_stream_gives_it_the_whole_of_its_space()
    {
        RetentionSnapshot snapshot = Footage.Snapshot(Footage.Recording("gate", StreamRole.Main, 10, Ten, 1000));

        RetentionPlan plan = Footage.Plan(snapshot, Space(1_000_000));

        Assert.InRange(Budget(plan, "gate", StreamRole.Main).BudgetBytes, 999_999, 1_000_000);
        Assert.Single(plan.Summary.Streams);
    }

    [Fact]
    public void A_stream_over_its_budget_gives_up_its_oldest_footage_first_and_only_as_much_as_is_needed()
    {
        RetentionSnapshot snapshot = Footage.Snapshot(Camera("gate", 10, 1000, 100));
        long limit = 800_000;

        RetentionPlan plan = Footage.Plan(snapshot, Space(limit, share: 50));

        Assert.All(plan.Deletions, deletion =>
        {
            Assert.Equal(StreamRole.Main, deletion.Segment.Stream);
            Assert.Equal(DeletionReason.OverBudget, deletion.Reason);
        });
        long excess = Total(snapshot) - limit;
        Assert.InRange(plan.Deletions.Sum(d => d.Bytes), excess, excess + 1000);
        Assert.True(plan.Summary.BytesAfter <= limit);

        // The oldest main segments, and nothing else, in order.
        RecordedSegment[] oldest = [.. snapshot.Segments.Where(s => s.Id.Stream == StreamRole.Main).OrderBy(s => s.Id.StartUtc).Take(plan.Deletions.Count)];
        Assert.Equal(oldest.Select(s => s.Id), plan.Deletions.Select(d => d.Segment));
    }

    [Fact]
    public void A_stream_over_its_budget_gives_up_nothing_while_what_is_kept_fits_the_limit()
    {
        // The main stream holds far more than its 30 percent, but the disk has room: nothing is deleted.
        RetentionSnapshot snapshot = Footage.Snapshot(Camera("gate", 10, 1000, 100));

        RetentionPlan plan = Footage.Plan(snapshot, Space(Total(snapshot)));

        Assert.Empty(plan.Deletions);
        Assert.True(Budget(plan, "gate", StreamRole.Main).UsedBytes > Budget(plan, "gate", StreamRole.Main).BudgetBytes);
    }

    [Fact]
    public void A_stream_gives_up_no_more_than_it_holds_over_its_budget_while_another_stream_still_has_footage_to_give()
    {
        // Yard writes less, so its streams are under budget when the gate's are over; only the gate gives up footage.
        RetentionSnapshot snapshot = Footage.Snapshot([.. Camera("gate", 10, 1000, 100), .. Camera("yard", 3, 500, 50)]);
        long limit = Total(snapshot) - 100_000;

        RetentionPlan plan = Footage.Plan(snapshot, Space(limit, share: 50));

        Assert.NotEmpty(plan.Deletions);
        Assert.All(plan.Deletions, deletion => Assert.Equal(DeletionReason.OverBudget, deletion.Reason));
        Assert.True(plan.Summary.BytesAfter <= limit);
    }

    [Fact]
    public void When_the_streams_over_budget_cannot_give_enough_the_oldest_footage_across_cameras_goes_main_before_sub()
    {
        // The yard is switched off and holds more than the whole limit: the gate is squeezed to nothing and it is still not enough.
        RecordedSegment[] yard = [.. Footage.Recording("yard", StreamRole.Main, 20, Ten, 1000), .. Footage.Recording("yard", StreamRole.Sub, 20, Ten, 100)];
        RecordedSegment[] gate = [.. Camera("gate", 2, 1000, 100)];
        RetentionSnapshot snapshot = Footage.Snapshot([.. yard, .. gate]);
        long limit = Total(Footage.Snapshot(yard)) / 2;

        RetentionPlan plan = Footage.Plan(snapshot, Space(limit, recording: new HashSet<string> { "gate" }));

        Assert.True(plan.Summary.BytesAfter <= limit);
        Assert.Contains(plan.Deletions, deletion => deletion.Reason == DeletionReason.SpacePressure && deletion.Segment.CameraId == "yard");
        Assert.DoesNotContain(plan.Deletions, deletion => deletion.Reason == DeletionReason.SpacePressure && deletion.Segment.Stream == StreamRole.Sub);

        // Every main segment that went for the fallback was older than every main segment of the yard that stayed.
        DateTimeOffset newestGone = plan.Deletions.Where(d => d.Reason == DeletionReason.SpacePressure).Max(d => d.Segment.StartUtc);
        HashSet<SegmentId> gone = [.. plan.Deletions.Select(d => d.Segment)];
        Assert.All(yard.Where(s => s.Id.Stream == StreamRole.Main && !gone.Contains(s.Id)), s => Assert.True(s.Id.StartUtc >= newestGone));
    }

    [Fact]
    public void A_camera_that_is_switched_off_keeps_its_footage_while_the_others_fit()
    {
        RecordedSegment[] yard = [.. Camera("yard", 5, 500, 50)];
        RecordedSegment[] gate = [.. Camera("gate", 10, 1000, 100)];
        RetentionSnapshot snapshot = Footage.Snapshot([.. yard, .. gate]);
        long limit = Total(snapshot) - 200_000;

        RetentionPlan plan = Footage.Plan(snapshot, Space(limit, recording: new HashSet<string> { "gate" }));

        Assert.DoesNotContain(plan.Deletions, deletion => deletion.Segment.CameraId == "yard");
        Assert.True(plan.Summary.BytesAfter <= limit);

        // What the switched-off camera holds is taken off the limit before the rest is shared.
        long yardBytes = yard.Sum(segment => segment.SizeBytes);
        long shared = Budget(plan, "gate", StreamRole.Main).BudgetBytes + Budget(plan, "gate", StreamRole.Sub).BudgetBytes;
        Assert.InRange(shared, limit - yardBytes - 2, limit - yardBytes);
        StreamBudget off = Budget(plan, "yard", StreamRole.Main);
        Assert.True(off.Settled);
        Assert.Equal(off.UsedBytes, off.BudgetBytes);
        Assert.Null(off.EstimatedDays);
    }

    [Fact]
    public void Footage_older_than_max_days_goes_whatever_the_space()
    {
        RetentionSnapshot snapshot = Footage.Snapshot([Footage.AgedDays("gate", StreamRole.Main, 12), Footage.AgedDays("gate", StreamRole.Sub, 12), Footage.AgedDays("gate", StreamRole.Main, 3)]);

        RetentionPlan plan = Footage.Plan(snapshot, Space(long.MaxValue / 8, maxDays: 10));

        Assert.Equal(2, plan.Deletions.Count);
        Assert.All(plan.Deletions, deletion => Assert.Equal(DeletionReason.Expired, deletion.Reason));
        Assert.All(plan.Deletions, deletion => Assert.True((Footage.Now - deletion.Segment.StartUtc).TotalDays > 11));
    }

    [Fact]
    public void Max_days_ends_the_footage_of_event_and_ordinary_segments_alike_but_never_locked_footage()
    {
        RecordedSegment ordinary = Footage.AgedDays("gate", StreamRole.Main, 12);
        RecordedSegment eventful = Footage.AgedDays("gate", StreamRole.Main, 13);
        RecordedSegment locked = Footage.AgedDays("gate", StreamRole.Main, 14);
        RetentionSnapshot snapshot = Footage.Snapshot([ordinary, eventful, locked], [Footage.EventInside(eventful)], [Footage.LockOn(locked)]);

        RetentionPlan plan = Footage.Plan(snapshot, Space(long.MaxValue / 8, maxDays: 10));

        Assert.Equal(new HashSet<SegmentId> { ordinary.Id, eventful.Id }, plan.Deletions.Select(d => d.Segment).ToHashSet());
        Assert.DoesNotContain(plan.Deletions, deletion => deletion.Segment == locked.Id);
    }

    [Fact]
    public void Without_max_days_nothing_goes_for_age_however_old()
    {
        RetentionSnapshot snapshot = Footage.Snapshot([Footage.AgedDays("gate", StreamRole.Main, 900), Footage.AgedDays("gate", StreamRole.Sub, 900)]);

        RetentionPlan plan = Footage.Plan(snapshot, Space(long.MaxValue / 8));

        Assert.Empty(plan.Deletions);
    }

    [Fact]
    public void The_newest_hour_of_a_sub_stream_is_never_deleted_for_space_but_the_main_stream_may_go_to_nothing()
    {
        RetentionSnapshot snapshot = Footage.Snapshot(Camera("gate", 2, 1000, 100));

        RetentionPlan plan = Footage.Plan(snapshot, Space(limit: 1));

        // Everything of the main stream went; of the sub stream everything but the segments that end in its newest hour.
        Assert.Equal(snapshot.Segments.Count(s => s.Id.Stream == StreamRole.Main), plan.Deletions.Count(d => d.Segment.Stream == StreamRole.Main));
        DateTimeOffset newest = snapshot.Segments.Where(s => s.Id.Stream == StreamRole.Sub).Max(s => s.Id.StartUtc + s.Duration);
        Assert.All(
            plan.Deletions.Where(d => d.Segment.Stream == StreamRole.Sub),
            deletion => Assert.True(deletion.Segment.StartUtc + Ten <= newest - TimeSpan.FromHours(1)));
        Assert.Equal(6, snapshot.Segments.Count(s => s.Id.Stream == StreamRole.Sub) - plan.Deletions.Count(d => d.Segment.Stream == StreamRole.Sub));
        Assert.Contains(plan.Alerts, alert => alert.Kind == RetentionAlertKind.LimitNotMet);
    }

    [Fact]
    public void A_sub_stream_shorter_than_an_hour_is_kept_whole()
    {
        RetentionSnapshot snapshot = Footage.Snapshot(Footage.Recording("gate", StreamRole.Sub, 0.5 / 24, Ten, 100));

        RetentionPlan plan = Footage.Plan(snapshot, Space(limit: 1));

        Assert.Empty(plan.Deletions);
    }

    [Fact]
    public void Event_footage_goes_after_ordinary_footage_of_the_same_age_band()
    {
        RecordedSegment[] stream = [.. Footage.Recording("gate", StreamRole.Main, 10, Ten, 1000)];
        RecordedSegment oldest = stream.MinBy(s => s.Id.StartUtc);
        RetentionSnapshot snapshot = Footage.Snapshot(stream, [Footage.EventInside(oldest)]);

        RetentionPlan plan = Footage.Plan(snapshot, Space(Total(snapshot) - 20_000));

        Assert.Equal(20, plan.Deletions.Count);
        Assert.DoesNotContain(plan.Deletions, deletion => deletion.Segment == oldest.Id);
        Assert.All(plan.Deletions, deletion => Assert.Equal(FootageClass.Regular, deletion.Class));
    }

    [Fact]
    public void Event_footage_goes_first_when_it_is_more_than_twice_as_old_as_the_oldest_other_footage()
    {
        // An event seven days old, and ordinary footage from three days old on: seven is more than twice three.
        RecordedSegment eventful = Footage.AgedDays("gate", StreamRole.Main, 7, 1000);
        RecordedSegment[] recent = [.. Footage.Recording("gate", StreamRole.Main, 3, Ten, 1000)];
        RetentionSnapshot snapshot = Footage.Snapshot([eventful, .. recent], [Footage.EventInside(eventful)]);

        RetentionPlan plan = Footage.Plan(snapshot, Space(Total(snapshot) - 1500));

        Assert.Equal(eventful.Id, plan.Deletions[0].Segment);
        Assert.Equal(FootageClass.Event, plan.Deletions[0].Class);
        Assert.Equal(2, plan.Deletions.Count);
    }

    [Fact]
    public void Event_footage_is_not_taken_first_when_it_is_less_than_twice_as_old_as_the_oldest_other_footage()
    {
        RecordedSegment eventful = Footage.AgedDays("gate", StreamRole.Main, 5, 1000);
        RecordedSegment[] recent = [.. Footage.Recording("gate", StreamRole.Main, 3, Ten, 1000)];
        RetentionSnapshot snapshot = Footage.Snapshot([eventful, .. recent], [Footage.EventInside(eventful)]);

        RetentionPlan plan = Footage.Plan(snapshot, Space(Total(snapshot) - 1500));

        Assert.DoesNotContain(plan.Deletions, deletion => deletion.Segment == eventful.Id);
    }

    [Fact]
    public void Event_footage_never_holds_more_than_half_of_a_streams_budget()
    {
        // Ten days. Event footage fills the band from 9 to 4 days old, five days of it; the budget holds five days, so only two and
        // a half days of events are protected: the newest, from 6.5 to 4 days old. The oldest two and a half days of events
        // (9 to 6.5 days old) are ordinary footage and go as such.
        RecordedSegment[] stream = [.. Footage.Recording("gate", StreamRole.Main, 10, Ten, 1000)];
        double Age(RecordedSegment segment) => Footage.AgeDays(segment);
        RecordedSegment[] events = [.. stream.Where(s => Age(s) is > 4 and <= 9)];
        RetentionSnapshot snapshot = Footage.Snapshot(stream, events.Select(s => Footage.EventInside(s)));
        long limit = Total(snapshot) / 2;

        RetentionPlan plan = Footage.Plan(snapshot, Space(limit));

        Assert.True(plan.Summary.BytesAfter <= limit);
        Dictionary<SegmentId, Deletion> gone = plan.Deletions.ToDictionary(d => d.Segment);

        // The oldest event footage is taken as ordinary footage, with the footage around it, not as event footage.
        RecordedSegment[] unprotected = [.. events.Where(s => Age(s) > 6.51)];
        Assert.NotEmpty(unprotected);
        Assert.All(unprotected, s => Assert.Equal(FootageClass.Regular, gone[s.Id].Class));

        // The newest two and a half days of events are protected: whatever of them goes, goes as event footage.
        Assert.All(events.Where(s => Age(s) < 6.49 && gone.ContainsKey(s.Id)), s => Assert.Equal(FootageClass.Event, gone[s.Id].Class));
    }

    [Fact]
    public void Locked_footage_is_never_deleted_by_the_space_strategy()
    {
        RecordedSegment[] stream = [.. Footage.Recording("gate", StreamRole.Main, 10, Ten, 1000)];
        RecordedSegment oldest = stream.MinBy(s => s.Id.StartUtc);
        RetentionSnapshot snapshot = Footage.Snapshot(stream, locked: [Footage.LockOn(oldest)]);

        RetentionPlan plan = Footage.Plan(snapshot, Space(Total(snapshot) / 2));

        Assert.DoesNotContain(plan.Deletions, deletion => deletion.Segment == oldest.Id);
        Assert.True(plan.Summary.BytesAfter <= Total(snapshot) / 2);
    }

    [Fact]
    public void Switching_from_days_to_space_deletes_nothing_when_the_footage_fits_and_switching_back_follows_the_days()
    {
        RecordedSegment[] stream =
        [
            .. Camera("gate", 10, 1000, 100),
            Footage.AgedDays("gate", StreamRole.Sub, 40),
        ];
        RetentionSnapshot snapshot = Footage.Snapshot(stream);
        long limit = Total(snapshot);

        RetentionPlan space = Footage.Plan(snapshot, Space(limit));
        RetentionPlan days = Footage.Plan(snapshot, Footage.Policy(limit: limit));

        // Under days the 40-day-old sub segment is past its 30 days; under space nothing is, as no cap is set.
        Assert.Empty(space.Deletions);
        Assert.Single(days.Deletions);
        Assert.Equal(DeletionReason.Expired, days.Deletions[0].Reason);

        // Days again after the space plan left everything: the same single expiry, and nothing else.
        RetentionPlan back = Footage.Plan(snapshot, Footage.Policy(limit: limit) with { Strategy = RetentionStrategy.Days });
        Footage.AssertSamePlan(days, back);
    }

    [Fact]
    public void The_estimates_say_the_oldest_footage_on_disk_and_the_days_the_budget_holds()
    {
        RetentionSnapshot snapshot = Footage.Snapshot(Camera("gate", 10, 1000, 100));

        RetentionPlan plan = Footage.Plan(snapshot, Space(Total(snapshot) / 2, share: 50));

        StreamBudget main = Budget(plan, "gate", StreamRole.Main);
        Assert.Equal(snapshot.Segments.Where(s => s.Id.Stream == StreamRole.Main).Min(s => s.Id.StartUtc), main.OldestUtc);
        Assert.Equal(144_000, main.BytesPerDay!.Value, 1);
        Assert.Equal(main.BudgetBytes / 144_000.0, main.EstimatedDays!.Value, 6);
    }

    [Fact]
    public void Budgets_move_no_more_than_the_rates_do()
    {
        double Ratio(int noiseGate, int noiseYard)
        {
            RecordedSegment[] gate = [.. Camera("gate", 10, 1000 + noiseGate, 100)];
            RecordedSegment[] yard = [.. Camera("yard", 10, 500 + noiseYard, 50)];
            RetentionPlan plan = Footage.Plan(Footage.Snapshot([.. gate, .. yard]), Space(1_000_000));
            return Budget(plan, "gate", StreamRole.Main).BudgetBytes;
        }

        double calm = Ratio(0, 0);
        double noisy = Ratio(20, -10);

        // Two percent noise on each camera's main stream moves a budget by about as much, not more.
        Assert.InRange(noisy / calm, 0.97, 1.03);
    }

    [Fact]
    public void A_pass_over_footage_within_its_budgets_deletes_nothing_however_the_rates_wobble()
    {
        RecordedSegment[] gate = [.. Camera("gate", 10, 1000, 100)];
        RecordedSegment[] yard = [.. Camera("yard", 10, 500, 50)];
        long limit = Total(Footage.Snapshot([.. gate, .. yard])) + 100_000;
        var random = new Random(11);
        for (int pass = 0; pass < 30; pass++)
        {
            long noise = random.Next(-20, 21);
            RecordedSegment[] wobble = [.. Camera("gate", 10, 1000 + noise, 100)];
            RetentionPlan plan = Footage.Plan(Footage.Snapshot([.. wobble, .. yard]), Space(limit));
            Assert.Empty(plan.Deletions);
        }
    }

    [Fact]
    public void The_rate_smoother_holds_a_rate_for_an_hour_and_measures_a_new_stream_at_once()
    {
        var smoother = new RateSmoother();
        StreamFigure First(long bytes) => new("gate", StreamRole.Main) { UsedBytes = 10, Bytes24h = bytes, Span24h = TimeSpan.FromDays(1) };
        DateTimeOffset start = Footage.Now;

        IReadOnlyList<StreamFigure> measured = smoother.Apply(start, [First(1000)]);
        IReadOnlyList<StreamFigure> within = smoother.Apply(start.AddMinutes(59), [First(1500), new StreamFigure("yard", StreamRole.Main) { UsedBytes = 5, Bytes24h = 7, Span24h = TimeSpan.FromHours(2) }]);
        IReadOnlyList<StreamFigure> after = smoother.Apply(start.AddMinutes(61), [First(1800)]);

        Assert.Equal(1000, measured[0].Bytes24h);
        Assert.Equal(1000, within[0].Bytes24h);
        Assert.Equal(7, within[1].Bytes24h);
        Assert.Equal(1800, after[0].Bytes24h);
    }

    [Fact]
    public void A_window_of_the_oldest_footage_with_the_figures_of_the_whole_gives_the_plan_the_whole_would()
    {
        RecordedSegment[] gate = [.. Camera("gate", 10, 1000, 100)];
        RecordedSegment[] yard = [.. Camera("yard", 6, 500, 50)];
        RecordedSegment[] all = [.. gate, .. yard];
        RetentionSnapshot whole = Footage.Snapshot(all);
        RetentionPolicy policy = Space(Total(whole) * 6 / 10);
        RetentionPlan expected = Footage.Plan(whole, policy);

        // The executor shows the oldest hundred segments of every stream and says what it holds in all.
        RecordedSegment[] window = [.. all.GroupBy(s => (s.Id.CameraId, s.Id.Stream)).SelectMany(group => group.OrderBy(s => s.Id.StartUtc).Take(1300))];
        StreamFigure[] figures =
        [
            .. all.GroupBy(s => (s.Id.CameraId, s.Id.Stream)).Select(group => new StreamFigure(group.Key.CameraId, group.Key.Stream)
            {
                UsedBytes = group.Sum(s => s.SizeBytes),
                Bytes24h = group.Where(s => Footage.Now - (s.Id.StartUtc + s.Duration) < TimeSpan.FromDays(1)).Sum(s => s.SizeBytes),
                Span24h = TimeSpan.FromDays(1),
                OldestUtc = group.Min(s => s.Id.StartUtc),
                NewestEndUtc = group.Max(s => s.Id.StartUtc + s.Duration),
            }),
        ];
        RetentionSnapshot partial = whole with
        {
            Segments = window,
            Streams = figures,
            OutsideBytes = Total(whole) - window.Sum(s => s.SizeBytes),
        };

        RetentionPlan actual = Footage.Plan(partial, policy);

        Assert.NotEmpty(expected.Deletions);
        Assert.Equal(expected.Deletions.Select(d => d.Segment).ToHashSet(), actual.Deletions.Select(d => d.Segment).ToHashSet());
        Assert.Equal(expected.Summary.BytesAfter, actual.Summary.BytesAfter);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(9)]
    [InlineData(91)]
    [InlineData(1000)]
    public void A_share_outside_ten_to_ninety_makes_the_space_policy_invalid_and_deletes_nothing(int share)
    {
        RetentionSnapshot snapshot = Footage.Snapshot(Camera("gate", 10, 1000, 100));

        RetentionPlan plan = Footage.Plan(snapshot, Space(1, share));

        Assert.Empty(plan.Deletions);
        Assert.Contains(plan.Alerts, alert => alert is { Kind: RetentionAlertKind.PolicyInvalid, Field: "retention.high_quality_share" });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3651)]
    [InlineData(double.NaN)]
    public void A_max_days_outside_one_to_3650_makes_the_space_policy_invalid(double days)
    {
        RetentionSnapshot snapshot = Footage.Snapshot(Camera("gate", 1, 1000, 100));

        RetentionPlan plan = Footage.Plan(snapshot, Space(1, maxDays: days));

        Assert.Empty(plan.Deletions);
        Assert.Contains(plan.Alerts, alert => alert is { Kind: RetentionAlertKind.PolicyInvalid, Field: "retention.max_days" });
    }

    [Fact]
    public void The_share_and_the_cap_are_not_read_under_days()
    {
        RetentionSnapshot snapshot = Footage.Snapshot(Camera("gate", 1, 1000, 100));
        RetentionPolicy policy = Footage.Policy(Footage.Camera with { HighQualityShare = 5, MaxDays = 0 });

        RetentionPlan plan = Footage.Plan(snapshot, policy);

        Assert.DoesNotContain(plan.Alerts, alert => alert.Kind == RetentionAlertKind.PolicyInvalid);
    }

    [Fact]
    public void A_camera_override_changes_that_cameras_share_only()
    {
        RetentionSnapshot snapshot = Footage.Snapshot([.. Camera("gate", 10, 1000, 100), .. Camera("yard", 10, 1000, 100)]);

        RetentionPlan plan = Footage.Plan(snapshot, Space(1_000_000, 30, null, null, null, ("yard", Footage.Camera with { HighQualityShare = 80, QualitySplit = QualitySplit.Space })) with { CameraSharing = CameraSharing.EqualSpace });

        Assert.Equal(Budget(plan, "gate", StreamRole.Main).BudgetBytes * 80.0 / 30, Budget(plan, "yard", StreamRole.Main).BudgetBytes, 4.0);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2_000_000)]
    [InlineData(500_000)]
    [InlineData(1_200_000)]
    [InlineData(1_584_000)]
    public void What_is_kept_fits_the_limit_unless_something_that_may_not_go_holds_it(long limit)
    {
        RetentionSnapshot snapshot = Footage.Snapshot([.. Camera("gate", 10, 1000, 100), .. Camera("yard", 4, 500, 50)]);

        RetentionPlan plan = Footage.Plan(snapshot, Space(limit));

        bool fits = plan.Summary.BytesAfter <= limit;
        bool said = plan.Alerts.Any(alert => alert.Kind == RetentionAlertKind.LimitNotMet);
        Assert.True(fits || said);
        Assert.Equal(Footage.Kept(snapshot, plan), plan.Summary.BytesAfter);
    }
}
