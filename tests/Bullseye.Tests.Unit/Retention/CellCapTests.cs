using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>
/// The four cell caps (<c>retention.cap_regular_hq</c>, <c>cap_regular_lq</c>, <c>cap_event_hq</c>, <c>cap_event_lq</c>): a cap deletes only
/// its own kind of footage once it is older than the cap and the age limit allows, and never a case clip, a segment being written,
/// event footage before the regular footage of its stream, another camera's footage, or anything at all while a cap makes no sense.
/// </summary>
public class CellCapTests
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    /// <summary>A camera that keeps event footage of both streams in share mode, so that an event cell exists under the space strategy.</summary>
    private static readonly CameraRetention Shared = Footage.Camera with { EventMode = EventFootageMode.Share };

    public static TheoryData<string> Caps => ["retention.cap_regular_hq", "retention.cap_regular_lq", "retention.cap_event_hq", "retention.cap_event_lq"];

    public static TheoryData<string, TimeSpan, RetentionStrategy> BadCaps
    {
        get
        {
            var data = new TheoryData<string, TimeSpan, RetentionStrategy>();
            foreach (string name in Caps)
            {
                foreach (TimeSpan cap in new[] { TimeSpan.Zero, TimeSpan.FromMinutes(59), -Hour, TimeSpan.FromDays(3651) })
                {
                    data.Add(name, cap, RetentionStrategy.Space);
                    data.Add(name, cap, RetentionStrategy.Days);
                }
            }

            return data;
        }
    }

    private static RetentionPolicy Space(CameraRetention global, long limit = long.MaxValue, params (string Camera, CameraRetention Settings)[] cameras) =>
        Footage.Policy(global, limit, cameras) with { Strategy = RetentionStrategy.Space };

    private static CameraRetention WithCap(CameraRetention camera, string field, TimeSpan? cap) => field switch
    {
        "retention.cap_regular_hq" => camera with { RegularHighQualityCap = cap },
        "retention.cap_regular_lq" => camera with { RegularLowQualityCap = cap },
        "retention.cap_event_hq" => camera with { EventHighQualityCap = cap },
        "retention.cap_event_lq" => camera with { EventLowQualityCap = cap },
        _ => throw new ArgumentOutOfRangeException(nameof(field)),
    };

    private static StreamRole StreamOf(string field) => field.EndsWith("_hq", StringComparison.Ordinal) ? StreamRole.Main : StreamRole.Sub;

    private static bool IsEventCell(string field) => field.Contains("_event_", StringComparison.Ordinal);

    private static List<SegmentId> Deleted(RetentionPlan plan) => [.. plan.Deletions.Select(d => d.Segment)];

    private static void AssertDeleted(IEnumerable<RecordedSegment> expected, RetentionPlan plan) =>
        Assert.Equal(
            expected.Select(s => s.Id).OrderBy(id => id.ToString(), StringComparer.Ordinal),
            Deleted(plan).OrderBy(id => id.ToString(), StringComparer.Ordinal));

    [Fact]
    public void A_regular_hq_cap_deletes_older_regular_hq_only()
    {
        RecordedSegment regular = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromHours(13));
        RecordedSegment evented = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromHours(13) + TimeSpan.FromMinutes(2));
        RecordedSegment sub = Footage.Aged("gate", StreamRole.Sub, TimeSpan.FromHours(13));
        RecordedSegment otherCamera = Footage.Aged("yard", StreamRole.Main, TimeSpan.FromHours(13));
        RecordedSegment younger = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromHours(11));
        RetentionPolicy policy = Space(Shared, cameras: ("gate", Shared with { RegularHighQualityCap = TimeSpan.FromHours(12) }));

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([regular, evented, sub, otherCamera, younger], [Footage.EventInside(evented)]), policy);

        AssertDeleted([regular], plan);
        Assert.All(plan.Deletions, d => Assert.Equal(DeletionReason.Expired, d.Reason));
        Assert.Empty(plan.Alerts);
    }

    [Fact]
    public void An_event_cap_deletes_event_footage_older_than_it_and_never_younger()
    {
        RecordedSegment older = Footage.AgedDays("gate", StreamRole.Main, 8);
        RecordedSegment younger = Footage.AgedDays("gate", StreamRole.Main, 6);
        CameraRetention camera = Shared with { RegularHighQualityCap = Hour, EventHighQualityCap = TimeSpan.FromDays(7) };

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([older, younger], [Footage.EventInside(older), Footage.EventInside(younger)]), Space(camera));

        AssertDeleted([older], plan);
        Assert.All(plan.Deletions, d => Assert.Equal(DeletionReason.Expired, d.Reason));
    }

    [Theory]
    [MemberData(nameof(Caps))]
    public void The_global_max_days_bounds_every_cell(string field)
    {
        StreamRole stream = StreamOf(field);

        // An event cell lives at least as long as the regular cell of its stream, so that one is made short for the event cell to show.
        CameraRetention camera = Shared with { MaxDays = 2 };
        if (IsEventCell(field))
        {
            camera = WithCap(camera, stream == StreamRole.Main ? "retention.cap_regular_hq" : "retention.cap_regular_lq", Hour);
        }

        Assert.Multiple(
            () => Check(TimeSpan.FromDays(5), Footage.AgedDays("gate", stream, 3), Footage.AgedDays("gate", stream, 1)),
            () => Check(TimeSpan.FromHours(12), Footage.Aged("gate", stream, TimeSpan.FromHours(13)), Footage.Aged("gate", stream, TimeSpan.FromHours(11))));

        void Check(TimeSpan cap, RecordedSegment past, RecordedSegment within)
        {
            RecordedEvent[] events = IsEventCell(field) ? [Footage.EventInside(past), Footage.EventInside(within)] : [];
            RetentionPlan plan = Footage.Plan(Footage.Snapshot([past, within], events), Space(WithCap(camera, field, cap)));

            AssertDeleted([past], plan);
        }
    }

    [Fact]
    public void A_case_clip_survives_every_cap()
    {
        CameraRetention camera = Shared with { RegularHighQualityCap = Hour, RegularLowQualityCap = Hour, EventHighQualityCap = Hour, EventLowQualityCap = Hour };
        RecordedSegment[] segments =
        [
            Footage.AgedDays("gate", StreamRole.Main, 30),
            Footage.AgedDays("gate", StreamRole.Sub, 30),
            Footage.AgedDays("gate", StreamRole.Main, 31),
            Footage.AgedDays("gate", StreamRole.Sub, 31),
        ];
        RecordedEvent[] events = [Footage.EventInside(segments[2]), Footage.EventInside(segments[3])];

        foreach (RetentionPolicy policy in new[] { Space(camera), Footage.Policy(camera with { TotalDays = 1 }) })
        {
            RetentionPlan plan = Footage.Plan(Footage.Snapshot(segments, events, segments.Select(Footage.LockOn)), policy);

            Assert.Empty(plan.Deletions);
        }
    }

    [Fact]
    public void A_segment_being_written_survives_every_cap()
    {
        CameraRetention camera = Shared with { RegularHighQualityCap = Hour, RegularLowQualityCap = Hour, EventHighQualityCap = Hour, EventLowQualityCap = Hour };
        RecordedSegment main = Footage.Segment("gate", StreamRole.Main, Footage.Now - TimeSpan.FromSeconds(30));
        RecordedSegment sub = Footage.Segment("gate", StreamRole.Sub, Footage.Now - TimeSpan.FromSeconds(30));

        foreach (RetentionPolicy policy in new[] { Space(camera), Footage.Policy(camera) })
        {
            Assert.Empty(Footage.Plan(Footage.Snapshot([main, sub]), policy).Deletions);
        }
    }

    [Theory]
    [MemberData(nameof(BadCaps))]
    public void A_cap_outside_one_hour_to_3650_days_deletes_nothing_and_names_it(string field, TimeSpan cap, RetentionStrategy strategy)
    {
        // Footage the same policy deletes without the cap: past the age limit or the days, and over the limit.
        RecordedSegment[] doomed =
        [
            Footage.AgedDays("gate", StreamRole.Main, 400),
            Footage.AgedDays("gate", StreamRole.Sub, 3),
            Footage.AgedDays("yard", StreamRole.Main, 2),
        ];
        RetentionPolicy valid = Footage.Policy(Footage.Camera with { TotalDays = 30, MaxDays = 30 }, 150) with { Strategy = strategy };
        Assert.NotEmpty(Footage.Plan(Footage.Snapshot(doomed), valid).Deletions);

        RetentionPlan plan = Footage.Plan(Footage.Snapshot(doomed), valid with { Global = WithCap(valid.Global, field, cap) });

        Assert.Empty(plan.Deletions);
        Assert.Equal([new RetentionAlert(RetentionAlertKind.PolicyInvalid, field)], plan.Alerts);
    }

    [Fact]
    public void A_bad_cap_on_one_camera_names_the_camera()
    {
        RetentionPolicy policy = Space(Footage.Camera with { MaxDays = 1 }, cameras: ("gate", Footage.Camera with { EventLowQualityCap = TimeSpan.Zero }));

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([Footage.AgedDays("yard", StreamRole.Main, 400)]), policy);

        Assert.Empty(plan.Deletions);
        Assert.Equal([new RetentionAlert(RetentionAlertKind.PolicyInvalid, "cameras[gate].retention.cap_event_lq")], plan.Alerts);
    }

    [Fact]
    public void The_bounds_themselves_are_caps()
    {
        RecordedSegment old = Footage.Aged("gate", StreamRole.Main, TimeSpan.FromHours(2));
        CameraRetention camera = Shared with { RegularHighQualityCap = Hour, EventLowQualityCap = TimeSpan.FromDays(3650) };

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([old]), Space(camera));

        Assert.Empty(plan.Alerts);
        AssertDeleted([old], plan);
    }

    [Fact]
    public void Raising_a_cap_deletes_nothing_more()
    {
        RetentionSnapshot snapshot = Footage.Snapshot(HourlyMain());
        RetentionPlan first = Footage.Plan(snapshot, Space(Shared with { RegularHighQualityCap = TimeSpan.FromHours(12) }));
        Assert.NotEmpty(first.Deletions);

        RetentionPlan second = Footage.Plan(Footage.Snapshot(Footage.Left(snapshot, first)), Space(Shared with { RegularHighQualityCap = TimeSpan.FromHours(24) }));

        Assert.Empty(second.Deletions);
    }

    [Fact]
    public void Lowering_a_cap_deletes_only_what_is_now_older()
    {
        RetentionSnapshot snapshot = Footage.Snapshot(HourlyMain());
        RetentionPlan first = Footage.Plan(snapshot, Space(Shared with { RegularHighQualityCap = TimeSpan.FromHours(24) }));
        AssertDeleted(snapshot.Segments.Where(s => Age(s) >= TimeSpan.FromHours(24)), first);

        List<RecordedSegment> left = Footage.Left(snapshot, first);
        RetentionPlan second = Footage.Plan(Footage.Snapshot(left), Space(Shared with { RegularHighQualityCap = TimeSpan.FromHours(12) }));

        AssertDeleted(left.Where(s => Age(s) >= TimeSpan.FromHours(12)), second);
        Assert.NotEmpty(second.Deletions);
    }

    [Fact]
    public void Planning_again_deletes_nothing_new()
    {
        CameraRetention camera = Shared with
        {
            MaxDays = 20,
            RegularHighQualityCap = TimeSpan.FromHours(12),
            RegularLowQualityCap = TimeSpan.FromDays(3),
            EventHighQualityCap = TimeSpan.FromDays(5),
            EventLowQualityCap = TimeSpan.FromDays(10),
        };
        List<RecordedSegment> segments = [];
        List<RecordedEvent> events = [];
        foreach (StreamRole stream in new[] { StreamRole.Main, StreamRole.Sub })
        {
            for (int hours = 1; hours <= 25 * 24; hours += 7)
            {
                RecordedSegment segment = Footage.Aged("gate", stream, TimeSpan.FromHours(hours));
                segments.Add(segment);
                if (hours % 3 == 0)
                {
                    events.Add(Footage.EventInside(segment));
                }
            }
        }

        RetentionPolicy policy = Space(camera);
        RetentionSnapshot snapshot = Footage.Snapshot(segments, events);
        RetentionPlan first = Footage.Plan(snapshot, policy);
        Assert.NotEmpty(first.Deletions);

        RetentionPlan second = Footage.Plan(Footage.Snapshot(Footage.Left(snapshot, first), events), policy);

        Assert.Empty(second.Deletions);
    }

    [Fact]
    public void Events_only_hold_still_cuts_footage_no_event_keeps()
    {
        RecordedSegment unevented = Footage.AgedDays("gate", StreamRole.Main, 2);
        RecordedSegment evented = Footage.AgedDays("gate", StreamRole.Main, 2.01);
        CameraRetention camera = Shared with
        {
            EventsOnlyHold = Day,
            EventsOnlySince = Footage.Now.AddDays(-10),
            RegularHighQualityCap = TimeSpan.FromDays(3),
        };

        // Listed: a camera the policy does not list is never in Events only.
        RetentionPlan plan = Footage.Plan(Footage.Snapshot([unevented, evented], [Footage.EventInside(evented)]), Space(Shared, cameras: ("gate", camera)));

        AssertDeleted([unevented], plan);
    }

    [Theory]
    [InlineData(RetentionStrategy.Space)]
    [InlineData(RetentionStrategy.Days)]
    public void Event_footage_never_dies_before_the_regular_footage_of_its_stream(RetentionStrategy strategy)
    {
        RecordedSegment evented = Footage.AgedDays("gate", StreamRole.Main, 2);
        RecordedSegment regular = Footage.AgedDays("gate", StreamRole.Main, 4);
        RetentionPolicy policy = strategy == RetentionStrategy.Space
            ? Space(Shared with { RegularHighQualityCap = TimeSpan.FromDays(3), EventHighQualityCap = Day })
            : Footage.Policy(Footage.KeepingEvents(Footage.Camera with { TotalDays = 3 }, 1) with { EventHighQualityCap = Hour });

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([evented, regular], [Footage.EventInside(evented)]), policy);

        // The regular footage past the regular cell shows the cell is read; the event footage inside it stays.
        AssertDeleted([regular], plan);
    }

    [Fact]
    public void Share_demoted_event_footage_is_never_expired_by_a_regular_cap()
    {
        List<RecordedSegment> segments = [.. Enumerable.Range(2, 29).Select(hours => Footage.Aged("gate", StreamRole.Main, TimeSpan.FromHours(hours)))];
        RecordedEvent[] events = [.. segments.Select(s => Footage.EventInside(s))];
        CameraRetention camera = Shared with { EventSpacePercent = 1, RegularHighQualityCap = Hour };
        RetentionSnapshot snapshot = Footage.Snapshot(segments, events);

        RetentionPlan plan = Footage.Plan(snapshot, Space(camera, Footage.Stored(snapshot) / 2));

        Assert.NotEmpty(plan.Deletions);
        Assert.DoesNotContain(plan.Deletions, d => d.Reason == DeletionReason.Expired);
    }

    [Fact]
    public void A_cap_under_fixed_days_shortens_the_days()
    {
        RecordedSegment older = Footage.Aged("gate", StreamRole.Sub, TimeSpan.FromHours(13));
        RecordedSegment younger = Footage.Aged("gate", StreamRole.Sub, TimeSpan.FromHours(11));
        RetentionPolicy policy = Footage.Policy(Footage.Camera with { TotalDays = 1, RegularLowQualityCap = TimeSpan.FromHours(12) });

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([older, younger]), policy);

        AssertDeleted([older], plan);
        Assert.All(plan.Deletions, d => Assert.Equal(DeletionReason.Expired, d.Reason));
    }

    [Fact]
    public void A_regular_cap_never_cuts_share_event_footage_under_fixed_days()
    {
        RecordedSegment kept = Footage.Aged("gate", StreamRole.Sub, TimeSpan.FromHours(37));
        RecordedSegment past = Footage.Aged("gate", StreamRole.Sub, TimeSpan.FromHours(49));
        RecordedSegment regular = Footage.Aged("gate", StreamRole.Sub, TimeSpan.FromHours(37) + TimeSpan.FromMinutes(5));
        CameraRetention camera = Footage.Camera with { TotalDays = 2, EventMode = EventFootageMode.Share, RegularLowQualityCap = TimeSpan.FromHours(36) };

        RetentionPlan plan = Footage.Plan(Footage.Snapshot([kept, past, regular], [Footage.EventInside(kept), Footage.EventInside(past)]), Footage.Policy(camera));

        // The event footage lives its regular days, 48 h, uncut by the 36 h cap; the regular footage beside it goes at the cap.
        AssertDeleted([past, regular], plan);
    }

    [Fact]
    public void Days_event_footage_past_its_capped_event_cell_goes_for_space_as_regular_footage()
    {
        RecordedSegment evented = Footage.AgedDays("gate", StreamRole.Main, 2);
        RecordedSegment regular = Footage.AgedDays("gate", StreamRole.Main, 1.5);
        CameraRetention camera = Footage.KeepingEvents(Footage.Camera, 10) with { EventHighQualityCap = Day };
        RetentionSnapshot snapshot = Footage.Snapshot([evented, regular], [Footage.EventInside(evented)]);

        // Room for one segment: the event footage, no longer protected past its 1 d cell, is the older regular footage and goes first.
        RetentionPlan plan = Footage.Plan(snapshot, Footage.Policy(camera, Footage.Stored(snapshot) - 100));

        Assert.Equal([new Deletion(evented.Id, evented.SizeBytes, FootageClass.Regular, DeletionReason.SpacePressure)], plan.Deletions);
    }

    /// <summary>One main segment ending each whole hour from 1 to 30 hours ago, no event on any.</summary>
    private static IEnumerable<RecordedSegment> HourlyMain() =>
        Enumerable.Range(1, 30).Select(hours => Footage.Aged("gate", StreamRole.Main, TimeSpan.FromHours(hours)));

    private static TimeSpan Age(RecordedSegment segment) => Footage.Now - (segment.Id.StartUtc + segment.Duration);

    [Fact]
    public void An_event_target_alert_asks_for_the_capped_event_cell_and_names_the_cap()
    {
        // Event footage kept 30 days in days mode, HQ capped at 7 d: the 5 d old event footage is protected, and goes last for space.
        RecordedSegment eventful = Footage.AgedDays("gate", StreamRole.Main, 5);
        RecordedSegment regular = Footage.AgedDays("gate", StreamRole.Main, 2);
        RecordedSegment newer = Footage.AgedDays("yard", StreamRole.Sub, 1);
        RecordedSegment locked = Footage.AgedDays("yard", StreamRole.Main, 0.5);
        RetentionSnapshot snapshot = Footage.Snapshot([eventful, regular, newer, locked], [Footage.EventInside(eventful)], [Footage.LockOn(locked)]);
        CameraRetention camera = Footage.KeepingEvents(Footage.Camera, 30) with { EventHighQualityCap = TimeSpan.FromDays(7) };

        RetentionPlan plan = Footage.Plan(snapshot, Footage.Policy(camera, Footage.Stored(snapshot) - 300));

        RetentionAlert alert = Assert.Single(plan.Alerts, alert => alert.Kind == RetentionAlertKind.EventTargetNotMet);
        Assert.Equal(StreamRole.Main, alert.Stream);
        Assert.Equal(7, alert.MinimumDays);
        Assert.Equal("retention.cap_event_hq", alert.Field);
        Assert.Equal(5, alert.EventReachDays!.Value, 6);
    }

    [Fact]
    public void An_event_cap_longer_than_the_event_days_leaves_the_alert_as_it_was()
    {
        RecordedSegment eventful = Footage.AgedDays("gate", StreamRole.Sub, 5);
        RecordedSegment regular = Footage.AgedDays("gate", StreamRole.Sub, 2);
        RecordedSegment newer = Footage.AgedDays("yard", StreamRole.Sub, 1);
        RecordedSegment locked = Footage.AgedDays("yard", StreamRole.Main, 0.5);
        RetentionSnapshot snapshot = Footage.Snapshot([eventful, regular, newer, locked], [Footage.EventInside(eventful)], [Footage.LockOn(locked)]);
        CameraRetention camera = Footage.KeepingEvents(Footage.Camera, 10) with { EventLowQualityCap = TimeSpan.FromDays(20) };

        RetentionPlan plan = Footage.Plan(snapshot, Footage.Policy(camera, Footage.Stored(snapshot) - 300));

        RetentionAlert alert = Assert.Single(plan.Alerts, alert => alert.Kind == RetentionAlertKind.EventTargetNotMet);
        Assert.Equal(10, alert.MinimumDays);
        Assert.Equal("retention.event_lq_days", alert.Field);
    }

    [Theory]
    [InlineData(StreamRole.Main)]
    [InlineData(StreamRole.Sub)]
    public void The_reach_of_a_capped_stream_is_no_longer_than_its_cap(StreamRole capped)
    {
        // Twenty days of both streams, two days of one of them by its regular cap; space pressure cuts the other at about ten days.
        StreamRole other = capped == StreamRole.Main ? StreamRole.Sub : StreamRole.Main;
        TimeSpan hour = TimeSpan.FromHours(1);
        RetentionSnapshot snapshot = Footage.Snapshot(
        [
            .. Footage.Recording("gate", capped, 20, hour, 10),
            .. Footage.Recording("gate", other, 20, hour, 100),
        ]);
        CameraRetention camera = capped == StreamRole.Main
            ? Footage.Camera with { RegularHighQualityCap = TimeSpan.FromDays(2) }
            : Footage.Camera with { RegularLowQualityCap = TimeSpan.FromDays(2) };

        RetentionPlan plan = Footage.Plan(snapshot, Footage.Policy(camera, (20 * 24 * 100 / 2) + (2 * 24 * 10)));

        Assert.InRange(plan.Summary.CutoffAgeDays!.Value, 9, 11);
        CameraReach reach = Assert.Single(plan.Summary.Cameras);
        (double? cappedDays, double? otherDays) = capped == StreamRole.Main ? (reach.MainDays, reach.SubDays) : (reach.SubDays, reach.MainDays);
        Assert.Equal(2, cappedDays!.Value, 6);
        Assert.InRange(otherDays!.Value, 9, 11);
    }
}
