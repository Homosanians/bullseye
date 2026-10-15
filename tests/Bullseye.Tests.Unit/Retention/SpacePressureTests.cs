using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>What goes when the footage that has not expired does not fit the effective limit.</summary>
public class SpacePressureTests
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    private static Deletion Forced(RecordedSegment segment, FootageClass footage = FootageClass.Regular) =>
        new(segment.Id, segment.SizeBytes, footage, DeletionReason.SpacePressure);

    [Fact]
    public void Footage_that_fits_the_limit_exactly_is_left_alone()
    {
        RetentionSnapshot snapshot = Footage.Snapshot([Footage.AgedDays("gate", StreamRole.Sub, 2), Footage.AgedDays("gate", StreamRole.Sub, 1)]);

        RetentionPlan plan = Footage.Plan(snapshot, Footage.Policy(limit: 200));

        Assert.Empty(plan.Deletions);
        Assert.Null(plan.Summary.CutoffAgeDays);
    }

    [Fact]
    public void The_oldest_footage_goes_first_and_only_as_much_as_is_needed()
    {
        RecordedSegment[] segments = [.. Enumerable.Range(1, 10).Select(day => Footage.AgedDays("gate", StreamRole.Sub, day))];
        RetentionSnapshot snapshot = Footage.Snapshot(segments);

        RetentionPlan plan = Footage.Plan(snapshot, Footage.Policy(limit: 750));

        Assert.Equal([Forced(segments[9]), Forced(segments[8]), Forced(segments[7])], plan.Deletions);
        Assert.Equal(1000, plan.Summary.BytesBefore);
        Assert.Equal(700, plan.Summary.BytesAfter);
        Assert.Equal(8, plan.Summary.CutoffAgeDays!.Value, 9);
        Assert.Null(plan.Summary.EventCutoffAgeDays);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(99)]
    [InlineData(100)]
    [InlineData(101)]
    [InlineData(450)]
    [InlineData(999)]
    public void Pressure_frees_enough_and_the_last_deletion_was_needed(long limit)
    {
        var random = new Random(7);
        RecordedSegment[] segments =
        [
            .. Enumerable.Range(1, 20).Select(day => Footage.AgedDays("gate", StreamRole.Sub, day, random.Next(0, 100))),
            .. Enumerable.Range(1, 5).Select(day => Footage.AgedDays("gate", StreamRole.Main, day + 40, 30)),
        ];
        RetentionSnapshot snapshot = Footage.Snapshot(segments, segments.Take(6).Select(s => Footage.EventInside(s)));

        RetentionPlan plan = Footage.Plan(snapshot, Footage.Policy(limit: limit));

        Deletion last = plan.Deletions[^1];
        Assert.Equal(DeletionReason.SpacePressure, last.Reason);
        Assert.Equal(5, plan.Deletions.Count(d => d.Reason == DeletionReason.Expired));
        Assert.True(Footage.Kept(snapshot, plan) <= limit);
        Assert.True(Footage.Kept(snapshot, plan) + last.Bytes > limit);
        Assert.Equal(Footage.Kept(snapshot, plan), plan.Summary.BytesAfter);
    }

    [Fact]
    public void Expired_footage_alone_can_make_room_and_then_nothing_is_forced()
    {
        RecordedSegment old = Footage.AgedDays("gate", StreamRole.Sub, 31);
        RecordedSegment young = Footage.AgedDays("gate", StreamRole.Sub, 1);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([old, young]), Footage.Policy(limit: 100));

        Assert.Equal([new Deletion(old.Id, 100, FootageClass.Regular, DeletionReason.Expired)], plan.Deletions);
        Assert.Null(plan.Summary.CutoffAgeDays);
    }

    [Fact]
    public void Pinned_example_30_total_and_14_high_on_a_disk_that_reaches_18_days_keeps_sub_18_days_and_main_8_4_days()
    {
        const long SubSize = 10;
        const long MainSize = 100;
        const double OneSegment = 1.0 / (24 * 60);
        RetentionSnapshot snapshot = Footage.Snapshot(
        [
            .. Footage.Recording("gate", StreamRole.Sub, 30, Footage.Minute, SubSize),
            .. Footage.Recording("gate", StreamRole.Main, 14, Footage.Minute, MainSize),
        ]);

        // Room for exactly 18 days of sub and 8.4 days of main, in whole one-minute segments.
        long subMinutes = 18 * 24 * 60;
        long mainMinutes = 84 * 24 * 6;
        long limit = (subMinutes * SubSize) + (mainMinutes * MainSize);

        RetentionPlan plan = Footage.Plan(snapshot, Footage.Policy(Footage.TieredCamera, limit));

        Assert.Empty(plan.Alerts);
        Assert.All(plan.Deletions, d => Assert.Equal(DeletionReason.SpacePressure, d.Reason));

        List<RecordedSegment> left = Footage.Left(snapshot, plan);
        double subReach = left.Where(s => s.Id.Stream == StreamRole.Sub).Max(Footage.AgeDays) + OneSegment;
        double mainReach = left.Where(s => s.Id.Stream == StreamRole.Main).Max(Footage.AgeDays) + OneSegment;
        Assert.InRange(subReach, 18 - OneSegment, 18 + OneSegment);
        Assert.InRange(mainReach, 8.4 - OneSegment, 8.4 + OneSegment);

        Assert.InRange(plan.Summary.CutoffAgeDays!.Value, 18 - OneSegment, 18 + OneSegment);
        CameraReach reach = Assert.Single(plan.Summary.Cameras);
        Assert.Equal("gate", reach.CameraId);
        Assert.InRange(reach.SubDays!.Value, 18 - OneSegment, 18 + OneSegment);
        Assert.InRange(reach.MainDays!.Value, 8.4 - OneSegment, 8.4 + OneSegment);
        Assert.InRange(plan.Summary.BytesAfter, limit - MainSize, limit);
    }

    [Fact]
    public void With_the_high_low_feature_off_main_and_sub_end_at_the_same_age()
    {
        RetentionSnapshot snapshot = Footage.Snapshot(
        [
            .. Footage.Recording("gate", StreamRole.Sub, 20, Hour, 10),
            .. Footage.Recording("gate", StreamRole.Main, 20, Hour, 100),
        ]);

        RetentionPlan plan = Footage.Plan(snapshot, Footage.Policy(limit: snapshot.Segments.Sum(s => s.SizeBytes) / 2));

        List<RecordedSegment> left = Footage.Left(snapshot, plan);
        double sub = left.Where(s => s.Id.Stream == StreamRole.Sub).Max(Footage.AgeDays);
        double main = left.Where(s => s.Id.Stream == StreamRole.Main).Max(Footage.AgeDays);
        Assert.InRange(sub, 9.9, 10.1);
        Assert.InRange(Math.Abs(sub - main), 0, 1.0 / 24);
        CameraReach reach = Assert.Single(plan.Summary.Cameras);
        Assert.Equal(reach.SubDays, reach.MainDays);
    }

    [Fact]
    public void A_high_bitrate_camera_and_a_low_bitrate_camera_end_at_the_same_reach()
    {
        RetentionSnapshot snapshot = Footage.Snapshot(
        [
            .. Footage.Recording("busy", StreamRole.Sub, 20, Hour, 400),
            .. Footage.Recording("busy", StreamRole.Main, 20, Hour, 4000),
            .. Footage.Recording("quiet", StreamRole.Sub, 20, Hour, 10),
            .. Footage.Recording("quiet", StreamRole.Main, 20, Hour, 100),
        ]);
        long limit = snapshot.Segments.Sum(s => s.SizeBytes) / 4;

        RetentionPlan plan = Footage.Plan(snapshot, Footage.Policy(limit: limit));

        List<RecordedSegment> left = Footage.Left(snapshot, plan);
        double[] reach =
        [
            .. left.GroupBy(s => (s.Id.CameraId, s.Id.Stream)).Select(g => g.Max(Footage.AgeDays)),
        ];
        Assert.Equal(4, reach.Length);
        Assert.InRange(reach.Min(), 4.9, 5.1);
        Assert.InRange(reach.Max() - reach.Min(), 0, 1.0 / 24);

        // No fairness: the quiet camera loses as many days as the busy one, though it holds a fortieth of the bytes.
        Assert.Equal(2, plan.Summary.Cameras.Count);
        Assert.Equal(plan.Summary.Cameras[0].SubDays, plan.Summary.Cameras[1].SubDays);
        Assert.Equal(plan.Summary.CutoffAgeDays, plan.Summary.Cameras[0].SubDays);
        Assert.Equal(
            plan.Deletions.Count(d => d.Segment.CameraId == "busy"),
            plan.Deletions.Count(d => d.Segment.CameraId == "quiet"),
            1.0);
    }

    [Fact]
    public void A_camera_whose_own_total_age_is_below_the_cutoff_keeps_its_own_reach()
    {
        RetentionSnapshot snapshot = Footage.Snapshot(
        [
            .. Footage.Recording("gate", StreamRole.Sub, 20, Hour, 100),
            .. Footage.Recording("yard", StreamRole.Sub, 3, Hour, 100),
        ]);
        RetentionPolicy policy = Footage.Policy(null, 100 * 24 * 13, ("yard", Footage.TieredCamera with { TotalDays = 3, HighQualityDays = 1 }));

        RetentionPlan plan = Footage.Plan(snapshot, policy);

        Assert.All(plan.Deletions, d => Assert.Equal("gate", d.Segment.CameraId));
        Assert.Equal(10, plan.Summary.CutoffAgeDays!.Value, 1);
        Assert.Equal(["gate", "yard"], plan.Summary.Cameras.Select(c => c.CameraId));
        Assert.Equal(plan.Summary.CutoffAgeDays.Value, plan.Summary.Cameras[0].SubDays);
        Assert.Equal(plan.Summary.CutoffAgeDays.Value, plan.Summary.Cameras[0].MainDays);
        Assert.Equal(3.0, plan.Summary.Cameras[1].SubDays);
        Assert.Equal(1, plan.Summary.Cameras[1].MainDays!.Value, 9);
    }

    [Fact]
    public void Without_pressure_the_summary_gives_no_cutoff_and_no_reach_for_any_camera()
    {
        RetentionPolicy policy = Footage.Policy(Footage.TieredCamera, long.MaxValue, ("porch", Footage.Camera with { TotalDays = 7 }));
        RecordedSegment expired = Footage.AgedDays("gate", StreamRole.Sub, 31);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([Footage.AgedDays("gate", StreamRole.Sub, 1), expired]), policy);

        Assert.Single(plan.Deletions);
        Assert.Null(plan.Summary.CutoffAgeDays);
        Assert.Equal([new CameraReach("gate", null, null), new CameraReach("porch", null, null)], plan.Summary.Cameras);
        Assert.Equal(long.MaxValue, plan.Summary.LimitBytes);
    }

    [Fact]
    public void Pressure_that_takes_event_footage_reports_a_cutoff_of_zero_for_regular_footage_even_when_there_was_none()
    {
        RecordedSegment older = Footage.AgedDays("gate", StreamRole.Sub, 5);
        RecordedSegment younger = Footage.AgedDays("gate", StreamRole.Sub, 2);
        RetentionSnapshot snapshot = Footage.Snapshot([older, younger], [Footage.EventInside(older), Footage.EventInside(younger)]);

        RetentionPlan plan = Footage.Plan(snapshot, Footage.Policy(limit: 100));

        Assert.Equal([Forced(older, FootageClass.Event)], plan.Deletions);
        Assert.Equal(0.0, plan.Summary.CutoffAgeDays);
        Assert.Equal(5, plan.Summary.EventCutoffAgeDays!.Value, 9);
        Assert.Equal([new CameraReach("gate", 0, 0)], plan.Summary.Cameras);
    }

    [Fact]
    public void The_cutoffs_are_never_negative_when_pressure_takes_footage_stamped_after_now()
    {
        RecordedSegment[] regular = [Footage.Segment("gate", StreamRole.Sub, Footage.Now.AddDays(1)), Footage.Segment("gate", StreamRole.Sub, Footage.Now.AddDays(2))];
        RecordedSegment[] eventFootage = [Footage.Segment("yard", StreamRole.Sub, Footage.Now.AddDays(1)), Footage.Segment("yard", StreamRole.Sub, Footage.Now.AddDays(2))];

        RetentionPlan onlyRegular = Footage.Plan(Footage.Snapshot(regular), Footage.Policy(limit: 100));
        RetentionPlan onlyEvents = Footage.Plan(Footage.Snapshot(eventFootage, eventFootage.Select(s => Footage.EventInside(s))), Footage.Policy(limit: 100));

        Assert.Equal([Forced(regular[0])], onlyRegular.Deletions);
        Assert.Equal(0.0, onlyRegular.Summary.CutoffAgeDays);
        Assert.Equal([new CameraReach("gate", 0, 0)], onlyRegular.Summary.Cameras);
        Assert.Equal([Forced(eventFootage[0], FootageClass.Event)], onlyEvents.Deletions);
        Assert.Equal(0.0, onlyEvents.Summary.EventCutoffAgeDays);
        Assert.Equal(0.0, onlyEvents.Summary.CutoffAgeDays);
    }

    [Fact]
    public void Keys_that_are_equal_in_exact_arithmetic_are_a_tie_whatever_floating_point_makes_of_them()
    {
        // "alpha" keeps main 7 of 30 days, so a main segment of age 7x stands at 30x on the scale, exactly
        // where a sub segment of "beta" of age 30x stands. The tie rule then takes the earlier start, which is beta's.
        const long Unit = 1_234_567;
        var segments = new List<RecordedSegment>();
        var expected = new List<Deletion>();
        for (int x = 200; x >= 1; x--)
        {
            RecordedSegment alpha = Footage.Aged("alpha", StreamRole.Main, TimeSpan.FromTicks(7 * x * Unit));
            RecordedSegment beta = Footage.Aged("beta", StreamRole.Sub, TimeSpan.FromTicks(30 * x * Unit));
            segments.Add(alpha);
            segments.Add(beta);
            expected.Add(Forced(beta));
            expected.Add(Forced(alpha));
        }

        RetentionPolicy policy = Footage.Policy(null, 1, ("alpha", Footage.TieredCamera with { HighQualityDays = 7 }));

        RetentionPlan plan = Footage.Plan(Footage.Snapshot(segments), policy);

        Assert.Equal(expected, plan.Deletions);
    }

    [Fact]
    public void An_exact_tie_goes_to_the_earlier_start_even_when_the_older_segment_and_the_rounded_key_point_the_other_way()
    {
        // "alpha" keeps main 11 of 30 days: a main segment of age 11x stands at 30x, exactly where a sub
        // segment of "beta" of age 30x stands. Here alpha's segment is long and started first, so it goes
        // first, although beta's is older and although 11x × (30 / 11) in floating point falls short of 30x.
        const long Unit = 1_234_567;
        var segments = new List<RecordedSegment>();
        var expected = new List<Deletion>();
        for (int x = 400; x >= 1; x--)
        {
            TimeSpan longer = TimeSpan.FromTicks(19 * x * Unit) + (2 * Footage.Minute);
            var alpha = new RecordedSegment(
                new SegmentId("alpha", StreamRole.Main, Footage.Now - TimeSpan.FromTicks(11 * x * Unit) - longer),
                longer,
                100);
            RecordedSegment beta = Footage.Aged("beta", StreamRole.Sub, TimeSpan.FromTicks(30 * x * Unit));
            segments.Add(beta);
            segments.Add(alpha);
            expected.Add(Forced(alpha));
            expected.Add(Forced(beta));
        }

        RetentionPolicy policy = Footage.Policy(null, 1, ("alpha", Footage.TieredCamera with { HighQualityDays = 11 }));

        RetentionPlan plan = Footage.Plan(Footage.Snapshot(segments), policy);

        Assert.Equal(expected, plan.Deletions);
    }

    [Fact]
    public void Keys_less_than_a_tick_apart_are_told_apart_exactly_also_when_the_fraction_of_the_camera_is_not_a_small_one()
    {
        // "alpha" keeps main for 7 days and one tick of 30 days, a fraction that does not reduce.
        long total = 30 * TimeSpan.TicksPerDay;
        long high = (7 * TimeSpan.TicksPerDay) + 1;
        double highDays = (double)high / TimeSpan.TicksPerDay;
        Assert.Equal(high, (long)Math.Round(highDays * TimeSpan.TicksPerDay));
        Assert.True(System.Numerics.BigInteger.GreatestCommonDivisor(total, high).IsOne);

        // Alpha's segment stands at age × total / high. Beta's stands at that value rounded down, so it is
        // the older of the two and yet a fraction of a tick behind on the scale: alpha goes first.
        long alphaAge = (3 * TimeSpan.TicksPerDay) + 12_345;
        System.Numerics.BigInteger betaAge = System.Numerics.BigInteger.DivRem((System.Numerics.BigInteger)alphaAge * total, high, out System.Numerics.BigInteger rest);
        Assert.False(rest.IsZero);
        RecordedSegment alpha = Footage.Aged("alpha", StreamRole.Main, TimeSpan.FromTicks(alphaAge));
        RecordedSegment beta = Footage.Aged("beta", StreamRole.Sub, TimeSpan.FromTicks((long)betaAge));
        RetentionPolicy policy = Footage.Policy(null, 1, ("alpha", Footage.TieredCamera with { HighQualityDays = highDays }));

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([beta, alpha]), policy);

        Assert.Equal([Forced(alpha), Forced(beta)], plan.Deletions);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    public void A_filesystem_figure_of_zero_or_less_is_treated_as_absent_and_reported(long filesystem)
    {
        RecordedSegment[] segments = [.. Enumerable.Range(1, 5).Select(day => Footage.AgedDays("gate", StreamRole.Sub, day))];

        RetentionPlan plan = Footage.Plan(Footage.Snapshot(segments, filesystem: filesystem), Footage.Policy(limit: 300));

        Assert.Equal([Forced(segments[4]), Forced(segments[3])], plan.Deletions);
        Assert.Equal([new RetentionAlert(RetentionAlertKind.FilesystemFigureInvalid, "filesystem_capacity_bytes")], plan.Alerts);
        Assert.Equal(300, plan.Summary.LimitBytes);
    }

    [Fact]
    public void At_the_same_age_the_earlier_start_goes_first_then_the_lower_camera_id_then_main_before_sub()
    {
        // All five end at the same instant. The long one started first.
        RecordedSegment yardSub = Footage.AgedDays("yard", StreamRole.Sub, 5);
        RecordedSegment yardMain = Footage.AgedDays("yard", StreamRole.Main, 5);
        RecordedSegment gateSub = Footage.AgedDays("gate", StreamRole.Sub, 5);
        RecordedSegment gateMain = Footage.AgedDays("gate", StreamRole.Main, 5);
        var yardLong = new RecordedSegment(new SegmentId("yard", StreamRole.Sub, yardSub.Id.StartUtc - Footage.Minute), 2 * Footage.Minute, 100);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([yardSub, yardMain, gateSub, yardLong, gateMain]), Footage.Policy(limit: 100));

        Assert.Equal([Forced(yardLong), Forced(gateMain), Forced(gateSub), Forced(yardMain)], plan.Deletions);
    }

    [Fact]
    public void Event_footage_of_the_same_age_goes_in_the_same_fixed_order()
    {
        RecordedSegment yardSub = Footage.AgedDays("yard", StreamRole.Sub, 5);
        RecordedSegment gateSub = Footage.AgedDays("gate", StreamRole.Sub, 5);
        RecordedSegment gateMain = Footage.AgedDays("gate", StreamRole.Main, 5);
        var yardLong = new RecordedSegment(new SegmentId("yard", StreamRole.Main, yardSub.Id.StartUtc - Footage.Minute), 2 * Footage.Minute, 100);
        RecordedEvent[] events = [Footage.EventInside(yardSub), Footage.EventInside(gateSub)];

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([yardSub, gateSub, yardLong, gateMain], events), Footage.Policy(limit: 100));

        Assert.Equal(
            [Forced(yardLong, FootageClass.Event), Forced(gateMain, FootageClass.Event), Forced(gateSub, FootageClass.Event)],
            plan.Deletions);
    }

    [Fact]
    public void All_regular_footage_goes_before_any_event_footage_however_old_the_event_is()
    {
        RecordedSegment oldEvent = Footage.AgedDays("gate", StreamRole.Main, 25);
        RecordedSegment regularMain = Footage.AgedDays("gate", StreamRole.Main, 2);
        RecordedSegment regularSub = Footage.AgedDays("yard", StreamRole.Sub, 1);
        RetentionSnapshot snapshot = Footage.Snapshot([oldEvent, regularMain, regularSub], [Footage.EventInside(oldEvent)]);

        RetentionPlan plan = Footage.Plan(snapshot, Footage.Policy(limit: 100));

        Assert.Equal([Forced(regularMain), Forced(regularSub)], plan.Deletions);
        Assert.Null(plan.Summary.EventCutoffAgeDays);
    }

    [Fact]
    public void When_no_regular_footage_is_left_event_footage_goes_oldest_first_across_cameras_and_streams()
    {
        RecordedSegment regular = Footage.AgedDays("gate", StreamRole.Sub, 1);
        RecordedSegment[] eventFootage =
        [
            Footage.AgedDays("gate", StreamRole.Main, 3),
            Footage.AgedDays("yard", StreamRole.Sub, 9),
            Footage.AgedDays("gate", StreamRole.Sub, 6),
            Footage.AgedDays("yard", StreamRole.Main, 12),
        ];
        RetentionSnapshot snapshot = Footage.Snapshot([regular, .. eventFootage], eventFootage.Select(s => Footage.EventInside(s)));

        RetentionPlan plan = Footage.Plan(snapshot, Footage.Policy(Footage.TieredCamera, 250));

        Assert.Equal(
            [Forced(regular), Forced(eventFootage[3], FootageClass.Event), Forced(eventFootage[1], FootageClass.Event)],
            plan.Deletions);
        Assert.Equal(0, plan.Summary.CutoffAgeDays);
        Assert.Equal(9, plan.Summary.EventCutoffAgeDays!.Value, 9);
        Assert.All(plan.Summary.Cameras, c => Assert.Equal(new CameraReach(c.CameraId, 0, 0), c));
    }

    [Fact]
    public void Locked_footage_stays_under_any_pressure_and_counts_against_the_limit()
    {
        RecordedSegment locked = Footage.AgedDays("gate", StreamRole.Main, 20, 300);
        RecordedSegment regular = Footage.AgedDays("gate", StreamRole.Sub, 2);
        RecordedSegment eventSegment = Footage.AgedDays("gate", StreamRole.Sub, 1);
        RetentionSnapshot snapshot = Footage.Snapshot([locked, regular, eventSegment], [Footage.EventInside(eventSegment)], [Footage.LockOn(locked)]);

        RetentionPlan plan = Footage.Plan(snapshot, Footage.Policy(limit: 300));

        Assert.Equal([Forced(regular), Forced(eventSegment, FootageClass.Event)], plan.Deletions);
        Assert.Empty(plan.Alerts);
        Assert.Equal(300, plan.Summary.BytesAfter);
    }

    [Fact]
    public void When_locked_footage_alone_is_over_the_limit_all_other_footage_goes_regular_first_and_an_alert_gives_both_figures()
    {
        RecordedSegment locked = Footage.AgedDays("gate", StreamRole.Main, 20, 301);
        RecordedSegment expired = Footage.AgedDays("gate", StreamRole.Sub, 31);
        RecordedSegment oldEvent = Footage.AgedDays("gate", StreamRole.Sub, 9);
        RecordedSegment youngEvent = Footage.AgedDays("yard", StreamRole.Main, 3);
        RecordedSegment oldRegular = Footage.AgedDays("yard", StreamRole.Sub, 2);
        RecordedSegment youngRegular = Footage.AgedDays("gate", StreamRole.Sub, 1);
        RetentionSnapshot snapshot = Footage.Snapshot(
            [locked, expired, oldEvent, youngEvent, oldRegular, youngRegular],
            [Footage.EventInside(oldEvent), Footage.EventInside(youngEvent)],
            [Footage.LockOn(locked)]);

        RetentionPlan plan = Footage.Plan(snapshot, Footage.Policy(limit: 300));

        Assert.Equal(
            [
                new Deletion(expired.Id, 100, FootageClass.Regular, DeletionReason.Expired),
                Forced(oldRegular),
                Forced(youngRegular),
                Forced(oldEvent, FootageClass.Event),
                Forced(youngEvent, FootageClass.Event),
            ],
            plan.Deletions);
        Assert.Equal(
            [
                new RetentionAlert(RetentionAlertKind.LockedExceedsLimit, "storage.space_limit_bytes") { LockedBytes = 301, LimitBytes = 300 },
                new RetentionAlert(RetentionAlertKind.LimitNotMet, "storage.space_limit_bytes") { LimitBytes = 300, OverLimitBytes = 1, UnplannableBytes = 301 },
            ],
            plan.Alerts);
        Assert.Equal(301, plan.Summary.BytesAfter);
    }

    [Fact]
    public void When_locked_footage_alone_is_over_the_limit_and_nothing_else_is_stored_nothing_goes_and_the_alert_is_raised()
    {
        RecordedSegment lockedMain = Footage.AgedDays("gate", StreamRole.Main, 400, 200);
        RecordedSegment lockedSub = Footage.AgedDays("gate", StreamRole.Sub, 400, 150);
        RetentionSnapshot snapshot = Footage.Snapshot([lockedMain, lockedSub], locked: [Footage.LockOn(lockedMain)], filesystem: 349);

        RetentionPlan plan = Footage.Plan(snapshot, Footage.Policy(limit: 349));

        Assert.Empty(plan.Deletions);
        Assert.Equal(
            [
                new RetentionAlert(RetentionAlertKind.LockedExceedsLimit, "storage.space_limit_bytes") { LockedBytes = 350, LimitBytes = 349 },
                new RetentionAlert(RetentionAlertKind.LimitNotMet, "storage.space_limit_bytes") { LimitBytes = 349, OverLimitBytes = 1, UnplannableBytes = 350 },
            ],
            plan.Alerts);
        Assert.Equal(349, plan.Summary.LimitBytes);
        Assert.Equal(350, plan.Summary.BytesAfter);
    }

    [Fact]
    public void Locked_footage_exactly_at_the_limit_raises_no_alert()
    {
        RecordedSegment locked = Footage.AgedDays("gate", StreamRole.Main, 5, 300);
        RecordedSegment regular = Footage.AgedDays("gate", StreamRole.Sub, 1);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([locked, regular], locked: [Footage.LockOn(locked)]), Footage.Policy(limit: 300));

        Assert.Equal([Forced(regular)], plan.Deletions);
        Assert.Empty(plan.Alerts);
    }

    [Fact]
    public void A_filesystem_figure_below_the_configured_limit_becomes_the_limit_and_raises_an_alert()
    {
        RecordedSegment[] segments = [.. Enumerable.Range(1, 5).Select(day => Footage.AgedDays("gate", StreamRole.Sub, day))];

        RetentionPlan plan = Footage.Plan(Footage.Snapshot(segments, filesystem: 300), Footage.Policy(limit: 1000));

        Assert.Equal([Forced(segments[4]), Forced(segments[3])], plan.Deletions);
        Assert.Equal([new RetentionAlert(RetentionAlertKind.LimitUnreachable, "storage.space_limit_bytes")], plan.Alerts);
        Assert.Equal(300, plan.Summary.LimitBytes);
    }

    [Fact]
    public void The_default_share_of_a_volume_half_full_of_other_data_is_capped_at_what_the_volume_holds_without_an_alert()
    {
        // A 1000-byte volume: the default 90 % is 900, but other data leaves room for 500 only.
        RecordedSegment[] segments = [.. Enumerable.Range(1, 7).Select(day => Footage.AgedDays("gate", StreamRole.Sub, day))];
        RetentionPolicy share = Footage.Policy(limit: 900) with { SpaceLimitIsExplicit = false };

        RetentionPlan plan = Footage.Plan(Footage.Snapshot(segments, filesystem: 500), share);

        Assert.Equal([Forced(segments[6]), Forced(segments[5])], plan.Deletions);
        Assert.Empty(plan.Alerts);
        Assert.Equal(500, plan.Summary.LimitBytes);
    }

    [Fact]
    public void A_limit_from_the_share_deletes_what_the_same_limit_set_as_bytes_deletes_and_only_the_set_one_raises_the_alert()
    {
        RecordedSegment[] segments = [.. Enumerable.Range(1, 5).Select(day => Footage.AgedDays("gate", StreamRole.Sub, day))];
        RetentionSnapshot snapshot = Footage.Snapshot(segments, filesystem: 300);

        RetentionPlan set = Footage.Plan(snapshot, Footage.Policy(limit: 1000));
        RetentionPlan share = Footage.Plan(snapshot, Footage.Policy(limit: 1000) with { SpaceLimitIsExplicit = false });

        Assert.Equal([Forced(segments[4]), Forced(segments[3])], set.Deletions);
        Assert.Equal(set.Deletions, share.Deletions);
        Assert.Equal((300L, 300L), (set.Summary.LimitBytes, share.Summary.LimitBytes));
        Assert.Equal([new RetentionAlert(RetentionAlertKind.LimitUnreachable, "storage.space_limit_bytes")], set.Alerts);
        Assert.Empty(share.Alerts);
    }

    [Theory]
    [InlineData(300L, true)]
    [InlineData(5000L, true)]
    [InlineData(null, true)]
    [InlineData(300L, false)]
    [InlineData(5000L, false)]
    [InlineData(null, false)]
    public void A_filesystem_figure_at_or_above_the_configured_limit_or_a_missing_one_changes_nothing(long? filesystem, bool explicitLimit)
    {
        RecordedSegment[] segments = [.. Enumerable.Range(1, 5).Select(day => Footage.AgedDays("gate", StreamRole.Sub, day))];

        RetentionPlan plan = Footage.Plan(Footage.Snapshot(segments, filesystem: filesystem), Footage.Policy(limit: 300) with { SpaceLimitIsExplicit = explicitLimit });

        Assert.Equal([Forced(segments[4]), Forced(segments[3])], plan.Deletions);
        Assert.Empty(plan.Alerts);
    }

    [Fact]
    public void Both_alerts_can_be_raised_together()
    {
        RecordedSegment locked = Footage.AgedDays("gate", StreamRole.Main, 1, 500);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([locked], locked: [Footage.LockOn(locked)], filesystem: 400), Footage.Policy(limit: 1000));

        Assert.Empty(plan.Deletions);
        Assert.Equal(
            [
                new RetentionAlert(RetentionAlertKind.LimitUnreachable, "storage.space_limit_bytes"),
                new RetentionAlert(RetentionAlertKind.LockedExceedsLimit, "storage.space_limit_bytes") { LockedBytes = 500, LimitBytes = 400 },
                new RetentionAlert(RetentionAlertKind.LimitNotMet, "storage.space_limit_bytes") { LimitBytes = 400, OverLimitBytes = 100, UnplannableBytes = 500 },
            ],
            plan.Alerts);
    }

    [Fact]
    public void A_limit_from_the_share_over_the_filesystem_still_raises_the_locked_and_not_met_alerts_against_the_capped_figure()
    {
        RecordedSegment locked = Footage.AgedDays("gate", StreamRole.Main, 1, 500);

        RetentionPlan plan = Footage.Plan(
            Footage.Snapshot([locked], locked: [Footage.LockOn(locked)], filesystem: 400),
            Footage.Policy(limit: 1000) with { SpaceLimitIsExplicit = false });

        Assert.Empty(plan.Deletions);
        Assert.Equal(
            [
                new RetentionAlert(RetentionAlertKind.LockedExceedsLimit, "storage.space_limit_bytes") { LockedBytes = 500, LimitBytes = 400 },
                new RetentionAlert(RetentionAlertKind.LimitNotMet, "storage.space_limit_bytes") { LimitBytes = 400, OverLimitBytes = 100, UnplannableBytes = 500 },
            ],
            plan.Alerts);
    }
}
