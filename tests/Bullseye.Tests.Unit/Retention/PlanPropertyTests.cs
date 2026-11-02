using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>
/// What no plan may ever do, checked over seeded pseudo-random snapshots and policies. Each check asks
/// "was something deleted that should have stayed", and answers it with rules written here the slow and
/// obvious way, not with the planner's own. The last test shows that the seeds reach every case.
/// </summary>
public class PlanPropertyTests
{
    private const int Seeds = 400;

    /// <summary>The oracle's scale is exact and the planner's is floating point, so ages this close are not told apart.</summary>
    private const decimal Margin = 0.000001m;

    private static readonly string[] CameraIds = ["gate", "yard", "porch", "gantry"];
    private static readonly StreamRole[] Streams = [StreamRole.Main, StreamRole.Sub];

    public static TheoryData<int> AllSeeds => [.. Enumerable.Range(1, Seeds)];

    private static CameraRetention RandomCamera(Random random)
    {
        int total = random.Next(1, 41);
        int eventDays = random.Next(3) == 0 ? random.Next(1, 61) : total;
        return new CameraRetention
        {
            TotalDays = total,
            Tiered = random.Next(2) == 0,
            HighQualityDays = random.Next(1, total + 1),
            EventMode = random.Next(4) == 0 ? EventFootageMode.Off : EventFootageMode.Days,
            EventHighQualityDays = eventDays,
            EventLowQualityDays = eventDays,
        };
    }

    private static (RetentionSnapshot Snapshot, RetentionPolicy Policy) Generate(int seed)
    {
        var random = new Random(seed);
        string[] cameras = CameraIds[..random.Next(1, CameraIds.Length + 1)];
        int slots = random.Next(1, 60);
        DateTimeOffset oldest = Footage.Now.AddDays(-random.Next(1, 45));
        TimeSpan step = (Footage.Now - oldest) / slots;
        bool evenLengths = random.Next(2) == 0;

        var segments = new List<RecordedSegment>();
        foreach (string camera in cameras)
        {
            int bitrate = random.Next(4) == 0 ? 10 : 1;
            foreach (StreamRole stream in Streams)
            {
                for (int i = 0; i < slots; i++)
                {
                    if (random.Next(4) > 0)
                    {
                        segments.Add(new RecordedSegment(
                            new SegmentId(camera, stream, oldest + (step * i)),
                            evenLengths ? Footage.Minute : TimeSpan.FromSeconds(random.Next(0, 90)),
                            random.Next(0, 500) * bitrate / (stream == StreamRole.Sub ? 5 : 1)));
                    }
                }
            }
        }

        var events = new List<RecordedEvent>();
        int eventCount = random.Next(0, 12);
        for (int i = 0; i < eventCount; i++)
        {
            DateTimeOffset start = oldest + ((Footage.Now - oldest) * random.NextDouble());
            events.Add(new RecordedEvent(
                CameraIds[random.Next(CameraIds.Length)],
                start,
                random.Next(5) == 0 ? null : start.AddSeconds(random.Next(0, 7200)),
                random.Next(4) > 0,
                TimeSpan.FromSeconds(random.Next(0, 60)),
                TimeSpan.FromSeconds(random.Next(0, 60))));
        }

        // Some ranges end exactly on the first instant of a stored segment, or begin exactly at its end.
        int aligned = segments.Count > 0 ? random.Next(0, 4) : 0;
        for (int i = 0; i < aligned; i++)
        {
            RecordedSegment at = segments[random.Next(segments.Count)];
            TimeSpan pre = TimeSpan.FromSeconds(random.Next(0, 60));
            TimeSpan post = TimeSpan.FromSeconds(random.Next(0, 60));
            bool endsOnStart = random.Next(2) == 0;
            DateTimeOffset end = endsOnStart ? at.Id.StartUtc - post : at.Id.StartUtc + at.Duration + pre + TimeSpan.FromSeconds(random.Next(0, 600));
            DateTimeOffset start = endsOnStart ? end.AddSeconds(-random.Next(0, 600)) : at.Id.StartUtc + at.Duration + pre;
            events.Add(new RecordedEvent(at.Id.CameraId, start, end, true, pre, post));
        }

        var locked = new List<LockedRange>();
        int lockCount = random.Next(2) == 0 ? random.Next(1, 4) : 0;
        for (int i = 0; i < lockCount && segments.Count > 0; i++)
        {
            // Around a stored segment, so that most locks hold something, and sometimes over several.
            SegmentId anchor = segments[random.Next(segments.Count)].Id;
            DateTimeOffset start = anchor.StartUtc.AddSeconds(random.Next(-30, 30));
            locked.Add(new LockedRange(anchor.CameraId, start, start + (step * (3 * random.NextDouble()))));
        }

        if (segments.Count > 0 && random.Next(4) == 0)
        {
            RecordedSegment at = segments[random.Next(segments.Count)];
            locked.Add(random.Next(2) == 0
                ? new LockedRange(at.Id.CameraId, at.Id.StartUtc.AddSeconds(-random.Next(0, 600)), at.Id.StartUtc)
                : new LockedRange(at.Id.CameraId, at.Id.StartUtc + at.Duration, (at.Id.StartUtc + at.Duration).AddSeconds(random.Next(0, 600))));
        }

        // Now and then a few rows that make no sense: a segment the planner must leave alone and count,
        // or an event or lock that makes it hold back a whole camera.
        if (segments.Count > 0 && random.Next(5) == 0)
        {
            int bad = random.Next(1, 4);
            for (int i = 0; i < bad; i++)
            {
                RecordedSegment near = segments[random.Next(segments.Count)];
                segments.Add(random.Next(5) switch
                {
                    0 => near with { SizeBytes = near.SizeBytes + random.Next(0, 50) },
                    1 => new RecordedSegment(near.Id with { StartUtc = near.Id.StartUtc.AddTicks(-1 - i) }, Footage.Minute, -random.Next(1, 500)),
                    2 => new RecordedSegment(near.Id with { StartUtc = near.Id.StartUtc.AddTicks(-10 - i) }, -Footage.Minute, random.Next(0, 500)),

                    // A malformed twin: the same id as a good row.
                    3 => near with { SizeBytes = -random.Next(1, 500) },
                    _ => near with { Duration = -Footage.Minute, SizeBytes = random.Next(0, 1000) },
                });
            }
        }

        if (random.Next(5) == 0)
        {
            string camera = CameraIds[random.Next(CameraIds.Length)];
            DateTimeOffset start = oldest + ((Footage.Now - oldest) * random.NextDouble());
            switch (random.Next(3))
            {
                case 0:
                    events.Add(new RecordedEvent(camera, start, start.AddTicks(-1), random.Next(2) == 0, Footage.PreRoll, Footage.PostRoll));
                    break;
                case 1:
                    events.Add(new RecordedEvent(camera, start, null, true, TimeSpan.FromTicks(-1), Footage.PostRoll));
                    break;
                default:
                    locked.Add(new LockedRange(camera, start, start.AddSeconds(-1)));
                    break;
            }
        }

        long total = Math.Max(1, segments.GroupBy(s => s.Id).Sum(g => g.Max(s => Math.Max(0, s.SizeBytes))));
        long limit = random.Next(3) switch
        {
            0 => total,
            1 => Math.Max(1, (long)(total * random.NextDouble() / 20)),
            _ => Math.Max(1, (long)(total * random.NextDouble())),
        };
        var policy = new RetentionPolicy
        {
            Global = RandomCamera(random),
            Cameras = CameraIds.Where(_ => random.Next(2) == 0).ToDictionary(c => c, _ => RandomCamera(random), StringComparer.Ordinal),
            SpaceLimitBytes = random.Next(5) == 0 ? limit * 2 : limit,
        };
        var snapshot = new RetentionSnapshot
        {
            Segments = Shuffled(random, segments),
            Events = Shuffled(random, events),
            Locked = Shuffled(random, locked),
            FilesystemCapacityBytes = policy.SpaceLimitBytes != limit ? limit : (random.Next(2) == 0 ? null : limit * 3),
        };
        return (snapshot, policy);
    }

    private static List<T> Shuffled<T>(Random random, IEnumerable<T> items)
    {
        List<T> list = [.. items];
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }

        return list;
    }

    /// <summary>Everything the checks need to know about one seed, worked out without the planner.</summary>
    private sealed class Oracle
    {
        public Oracle(RetentionSnapshot snapshot, RetentionPolicy policy)
        {
            Snapshot = snapshot;
            Policy = policy;
            Limit = Math.Min(policy.SpaceLimitBytes, snapshot.FilesystemCapacityBytes ?? long.MaxValue);
            // An id is bad when any of its rows makes no sense, or when it has more than one row.
            HashSet<SegmentId> badIds = snapshot.Segments
                .GroupBy(s => s.Id)
                .Where(g => g.Count() > 1 || g.Any(s => s.SizeBytes < 0 || s.Duration < TimeSpan.Zero))
                .Select(g => g.Key)
                .ToHashSet();

            // A malformed event that does not count protects nothing and is ignored.
            HeldCameras =
            [
                .. snapshot.Events.Where(e => !WellFormed(e) && e.Counted).Select(e => e.CameraId),
                .. snapshot.Locked.Where(l => !WellFormed(l)).Select(l => l.CameraId),
            ];
            BadRows = snapshot.Events.Count(e => !WellFormed(e)) + snapshot.Locked.Count(l => !WellFormed(l));
            foreach (RecordedSegment segment in snapshot.Segments)
            {
                if (badIds.Contains(segment.Id))
                {
                    Malformed.Add(segment);
                    BadRows++;
                }
                else if (IsLocked(segment))
                {
                    Locked.Add(segment);
                }
                else if (HeldCameras.Contains(segment.Id.CameraId))
                {
                    HeldBack.Add(segment);
                }
                else if (Age(segment) >= TimeSpan.FromDays(TargetDays(segment)))
                {
                    Expired.Add(segment);
                }
                else if (IsProtectedEvent(segment))
                {
                    Events.Add(segment);
                }
                else
                {
                    Regular.Add(segment);
                }
            }
        }

        public RetentionSnapshot Snapshot { get; }

        public RetentionPolicy Policy { get; }

        public long Limit { get; }

        public List<RecordedSegment> Locked { get; } = [];

        /// <summary>Segment rows that make no sense: never deleted, counted as kept.</summary>
        public List<RecordedSegment> Malformed { get; } = [];

        /// <summary>Cameras with an event or lock row that makes no sense.</summary>
        public HashSet<string> HeldCameras { get; }

        /// <summary>Footage of those cameras that is not locked.</summary>
        public List<RecordedSegment> HeldBack { get; } = [];

        public int BadRows { get; }

        public List<RecordedSegment> Expired { get; } = [];

        /// <summary>Event footage that is neither locked nor expired.</summary>
        public List<RecordedSegment> Events { get; } = [];

        /// <summary>Regular footage that is neither locked nor expired.</summary>
        public List<RecordedSegment> Regular { get; } = [];

        /// <summary>Locked footage, with a bad id counted once when a lock touches any of its rows that has a length.</summary>
        public long LockedBytes => Locked.Sum(s => s.SizeBytes)
            + Malformed.GroupBy(s => s.Id).Where(g => g.Any(s => s.Duration >= TimeSpan.Zero && IsLocked(s))).Sum(Once);

        /// <summary>What no plan may delete: locked footage, bad ids, footage of held-back cameras.</summary>
        public long UnplannableBytes => Locked.Sum(s => s.SizeBytes) + HeldBack.Sum(s => s.SizeBytes) + Malformed.GroupBy(s => s.Id).Sum(Once);

        private static long Once(IEnumerable<RecordedSegment> rows) => rows.Max(s => Math.Max(0, s.SizeBytes));

        public long StoredBytes => Footage.Stored(Snapshot);

        public long UnexpiredBytes => StoredBytes - Expired.Sum(s => s.SizeBytes);

        public bool Fits => UnexpiredBytes <= Limit;

        public static TimeSpan Age(RecordedSegment segment) => Footage.Now - (segment.Id.StartUtc + segment.Duration);

        public CameraRetention Camera(RecordedSegment segment) => Policy.Cameras.GetValueOrDefault(segment.Id.CameraId, Policy.Global);

        /// <summary>A segment and a closed range share time when the range holds an instant of [start, end), or the start of an empty segment.</summary>
        private static bool Touches(RecordedSegment segment, DateTimeOffset from, DateTimeOffset to)
        {
            DateTimeOffset start = segment.Id.StartUtc;
            DateTimeOffset end = start + segment.Duration;
            return segment.Duration == TimeSpan.Zero ? from <= start && start <= to : from < end && start <= to;
        }

        private static bool WellFormed(RecordedEvent e) =>
            (e.EndUtc is not { } end || end >= e.StartUtc) && e.PreRoll >= TimeSpan.Zero && e.PostRoll >= TimeSpan.Zero;

        private static bool WellFormed(LockedRange range) => range.EndUtc >= range.StartUtc;

        public bool IsLocked(RecordedSegment segment) =>
            Snapshot.Locked.Any(l => WellFormed(l) && l.CameraId == segment.Id.CameraId && Touches(segment, l.StartUtc, l.EndUtc));

        public bool IsEvent(RecordedSegment segment) =>
            Snapshot.Events.Any(e => WellFormed(e) && e.Counted && e.CameraId == segment.Id.CameraId
                && Touches(segment, e.StartUtc - e.PreRoll, e.EndUtc is { } end ? end + e.PostRoll : DateTimeOffset.MaxValue));

        public double RegularTargetDays(RecordedSegment segment)
        {
            CameraRetention camera = Camera(segment);
            return segment.Id.Stream == StreamRole.Main && camera.Tiered ? camera.HighQualityDays!.Value : camera.TotalDays;
        }

        /// <summary>Event footage the camera's mode keeps at all: in days mode, every counted event's (the quality is both streams here).</summary>
        public bool IsCoveredEvent(RecordedSegment segment) => Camera(segment).EventMode == EventFootageMode.Days && IsEvent(segment);

        public double EventDays(RecordedSegment segment) =>
            segment.Id.Stream == StreamRole.Main ? Camera(segment).EventHighQualityDays : Camera(segment).EventLowQualityDays;

        /// <summary>Event footage protected now: covered, and younger than its stream's event days. Older event footage is regular footage.</summary>
        public bool IsProtectedEvent(RecordedSegment segment) => IsCoveredEvent(segment) && Age(segment) < TimeSpan.FromDays(EventDays(segment));

        public double TargetDays(RecordedSegment segment) =>
            IsCoveredEvent(segment) ? Math.Max(RegularTargetDays(segment), EventDays(segment)) : RegularTargetDays(segment);

        /// <summary>Where a regular segment stands on the system-wide scale: its age in days, stretched for the main stream of a tiered camera.</summary>
        public decimal Key(RecordedSegment segment)
        {
            CameraRetention camera = Camera(segment);
            decimal days = (decimal)Age(segment).Ticks / TimeSpan.TicksPerDay;
            return segment.Id.Stream == StreamRole.Main && camera.Tiered
                ? days * (decimal)camera.TotalDays / (decimal)camera.HighQualityDays!.Value
                : days;
        }

        /// <summary>
        /// The largest cutoff A at which the footage fits when regular footage is kept only while its key is
        /// below A, found by trying every candidate. Null when not even an empty regular class is enough.
        /// </summary>
        public decimal? LargestCutoffThatFits()
        {
            long fixedBytes = UnexpiredBytes - Regular.Sum(s => s.SizeBytes);
            decimal? best = null;
            foreach (decimal candidate in Regular.Select(Key).Append(decimal.MaxValue))
            {
                long kept = fixedBytes + Regular.Where(s => Key(s) < candidate).Sum(s => s.SizeBytes);
                if (kept <= Limit && (best is null || candidate > best))
                {
                    best = candidate;
                }
            }

            return best;
        }
    }

    private static (Oracle Oracle, RetentionPlan Plan, HashSet<SegmentId> Gone) Run(int seed)
    {
        (RetentionSnapshot snapshot, RetentionPolicy policy) = Generate(seed);
        RetentionPlan plan = RetentionPlanner.Plan(snapshot, policy, Footage.Now);
        return (new Oracle(snapshot, policy), plan, plan.Deletions.Select(d => d.Segment).ToHashSet());
    }

    private static HashSet<SegmentId> Forced(RetentionPlan plan) =>
        plan.Deletions.Where(d => d.Reason == DeletionReason.SpacePressure).Select(d => d.Segment).ToHashSet();

    [Theory]
    [MemberData(nameof(AllSeeds))]
    public void A_plan_is_valid_and_lists_only_stored_segments_once_each_with_their_bytes_and_class(int seed)
    {
        (Oracle oracle, RetentionPlan plan, HashSet<SegmentId> gone) = Run(seed);
        HashSet<SegmentId> malformed = oracle.Malformed.Select(s => s.Id).ToHashSet();
        Dictionary<SegmentId, RecordedSegment> stored = oracle.Snapshot.Segments.Where(s => !malformed.Contains(s.Id)).ToDictionary(s => s.Id);

        Assert.DoesNotContain(plan.Alerts, a => a.Kind == RetentionAlertKind.PolicyInvalid);
        Assert.Equal(oracle.BadRows, plan.Summary.InvalidRows);
        Assert.Equal(oracle.BadRows, plan.Alerts.Count(a => a.Kind == RetentionAlertKind.SnapshotRowInvalid));
        Assert.Equal(plan.Deletions.Count, gone.Count);
        foreach (Deletion deletion in plan.Deletions)
        {
            RecordedSegment segment = stored[deletion.Segment];
            Assert.Equal(segment.SizeBytes, deletion.Bytes);
            bool eventClass = deletion.Reason == DeletionReason.Expired ? oracle.IsCoveredEvent(segment) : oracle.IsProtectedEvent(segment);
            Assert.Equal(eventClass ? FootageClass.Event : FootageClass.Regular, deletion.Class);
        }

        Assert.Equal(oracle.StoredBytes, plan.Summary.BytesBefore);
        Assert.Equal(plan.Summary.BytesBefore - plan.Deletions.Sum(d => d.Bytes), plan.Summary.BytesAfter);
    }

    [Theory]
    [MemberData(nameof(AllSeeds))]
    public void Nothing_locked_is_deleted(int seed)
    {
        (Oracle oracle, _, HashSet<SegmentId> gone) = Run(seed);

        Assert.DoesNotContain(oracle.Locked, s => gone.Contains(s.Id));
    }

    [Theory]
    [MemberData(nameof(AllSeeds))]
    public void No_malformed_segment_row_and_nothing_of_a_camera_with_a_malformed_event_or_lock_row_is_deleted(int seed)
    {
        (Oracle oracle, _, HashSet<SegmentId> gone) = Run(seed);

        Assert.DoesNotContain(oracle.Malformed, s => gone.Contains(s.Id));
        Assert.DoesNotContain(oracle.HeldBack, s => gone.Contains(s.Id));
        Assert.DoesNotContain(gone, id => oracle.HeldCameras.Contains(id.CameraId));
    }

    [Theory]
    [MemberData(nameof(AllSeeds))]
    public void Nothing_younger_than_its_target_is_listed_as_expired_and_nothing_at_all_when_the_footage_fits(int seed)
    {
        (Oracle oracle, RetentionPlan plan, HashSet<SegmentId> gone) = Run(seed);
        HashSet<SegmentId> expired = oracle.Expired.Select(s => s.Id).ToHashSet();

        Assert.All(plan.Deletions.Where(d => d.Reason == DeletionReason.Expired), d => Assert.Contains(d.Segment, expired));
        Assert.All(expired, id => Assert.Contains(id, gone));
        if (oracle.Fits)
        {
            Assert.True(gone.SetEquals(expired));
        }
    }

    [Theory]
    [MemberData(nameof(AllSeeds))]
    public void Nothing_regular_younger_than_the_system_cutoff_is_deleted(int seed)
    {
        (Oracle oracle, RetentionPlan plan, HashSet<SegmentId> gone) = Run(seed);

        if (oracle.LargestCutoffThatFits() is { } cutoff)
        {
            Assert.DoesNotContain(oracle.Regular, s => gone.Contains(s.Id) && oracle.Key(s) < cutoff - Margin);
        }

        // The cutoff the plan reports is honest too: what it deleted under pressure lies at or beyond it.
        if (plan.Summary.CutoffAgeDays is { } reported)
        {
            Assert.True(reported >= 0);
            Assert.DoesNotContain(oracle.Regular, s => gone.Contains(s.Id) && Math.Max(0, oracle.Key(s)) < (decimal)reported - Margin);
        }

        // A cutoff exactly when pressure took something; zero once it reached event footage.
        Assert.Equal(Forced(plan).Count > 0, plan.Summary.CutoffAgeDays is not null);
        if (oracle.Events.Any(s => gone.Contains(s.Id)))
        {
            Assert.Equal(0.0, plan.Summary.CutoffAgeDays);
        }
        Assert.All(plan.Summary.Cameras, c => Assert.Equal(plan.Summary.CutoffAgeDays is null, c.SubDays is null));
        Assert.All(plan.Summary.Cameras, c => Assert.Equal(plan.Summary.CutoffAgeDays is null, c.MainDays is null));
    }

    [Theory]
    [MemberData(nameof(AllSeeds))]
    public void No_event_segment_is_deleted_while_a_regular_segment_remains(int seed)
    {
        (Oracle oracle, _, HashSet<SegmentId> gone) = Run(seed);

        if (oracle.Events.Any(s => gone.Contains(s.Id)))
        {
            Assert.All(oracle.Regular, s => Assert.Contains(s.Id, gone));
        }
    }

    [Theory]
    [MemberData(nameof(AllSeeds))]
    public void Event_footage_under_pressure_goes_oldest_first(int seed)
    {
        (Oracle oracle, _, HashSet<SegmentId> gone) = Run(seed);
        List<RecordedSegment> deleted = [.. oracle.Events.Where(s => gone.Contains(s.Id))];

        if (deleted.Count > 0)
        {
            TimeSpan youngestDeleted = deleted.Min(Oracle.Age);
            Assert.DoesNotContain(oracle.Events, s => !gone.Contains(s.Id) && Oracle.Age(s) > youngestDeleted);
        }
    }

    [Theory]
    [MemberData(nameof(AllSeeds))]
    public void Pressure_frees_enough_and_not_more_than_one_segment_too_much_or_else_everything_that_may_go(int seed)
    {
        (Oracle oracle, RetentionPlan plan, HashSet<SegmentId> gone) = Run(seed);
        long kept = Footage.Kept(oracle.Snapshot, plan);
        RetentionAlert? lockedAlert = plan.Alerts.SingleOrDefault(a => a.Kind == RetentionAlertKind.LockedExceedsLimit);

        Assert.Equal(oracle.LockedBytes > oracle.Limit, lockedAlert is not null);
        if (lockedAlert is not null)
        {
            Assert.Equal(oracle.LockedBytes, lockedAlert.LockedBytes);
            Assert.Equal(oracle.Limit, lockedAlert.LimitBytes);
        }

        Assert.Equal(oracle.Policy.SpaceLimitBytes > oracle.Limit, plan.Alerts.Any(a => a.Kind == RetentionAlertKind.LimitUnreachable));
        Assert.Equal(oracle.Limit, plan.Summary.LimitBytes);
        RetentionAlert? notMet = plan.Alerts.SingleOrDefault(a => a.Kind == RetentionAlertKind.LimitNotMet);
        Assert.Equal(kept > oracle.Limit, notMet is not null);
        if (notMet is not null)
        {
            Assert.Equal(oracle.Limit, notMet.LimitBytes);
            Assert.Equal(kept - oracle.Limit, notMet.OverLimitBytes);
            Assert.Equal(oracle.UnplannableBytes, notMet.UnplannableBytes);
            Assert.Equal(kept, notMet.UnplannableBytes);
        }

        if (oracle.Fits)
        {
            Assert.Empty(Forced(plan));
        }
        else if (kept > oracle.Limit)
        {
            // The limit cannot be met: then nothing that may go is left.
            Assert.All(oracle.Regular, s => Assert.Contains(s.Id, gone));
            Assert.All(oracle.Events, s => Assert.Contains(s.Id, gone));
        }
        else
        {
            Deletion last = plan.Deletions[^1];
            Assert.Equal(DeletionReason.SpacePressure, last.Reason);
            Assert.True(kept + last.Bytes > oracle.Limit);
        }
    }

    [Theory]
    [MemberData(nameof(AllSeeds))]
    public void An_invalid_policy_deletes_nothing(int seed)
    {
        (RetentionSnapshot snapshot, RetentionPolicy policy) = Generate(seed);
        var random = new Random(seed);
        double bad = random.Next(5) switch
        {
            0 => 0,
            1 => -random.Next(1, 100),
            2 => double.NaN,
            3 => double.PositiveInfinity,
            _ => double.NegativeInfinity,
        };
        CameraRetention global = policy.Global;
        RetentionPolicy broken = random.Next(6) switch
        {
            0 => policy with { Global = global with { TotalDays = bad } },
            1 => policy with { Global = global with { Tiered = true, HighQualityDays = bad } },
            2 => policy with { Global = global with { EventMode = EventFootageMode.Days, EventHighQualityDays = bad } },
            3 => policy with { Global = global with { Tiered = true, HighQualityDays = global.TotalDays + 1 } },
            4 => policy with { SpaceLimitBytes = -random.Next(0, 2) },
            _ => policy with { Cameras = new Dictionary<string, CameraRetention>(policy.Cameras) { ["attic"] = global with { TotalDays = bad } } },
        };

        RetentionPlan plan = RetentionPlanner.Plan(snapshot, broken, Footage.Now);

        Assert.Empty(plan.Deletions);
        RetentionAlert alert = Assert.Single(plan.Alerts);
        Assert.Equal(RetentionAlertKind.PolicyInvalid, alert.Kind);
        Assert.NotEmpty(alert.Field);
    }

    [Theory]
    [MemberData(nameof(AllSeeds))]
    public void The_plan_does_not_depend_on_the_order_of_the_input_and_is_the_same_every_time(int seed)
    {
        (RetentionSnapshot snapshot, RetentionPolicy policy) = Generate(seed);
        var random = new Random(seed + 1_000_000);
        RetentionSnapshot reordered = snapshot with
        {
            Segments = Shuffled(random, snapshot.Segments),
            Events = Shuffled(random, snapshot.Events),
            Locked = Shuffled(random, snapshot.Locked),
        };
        RetentionPolicy sameValues = policy with
        {
            Cameras = Shuffled(random, policy.Cameras).ToDictionary(c => c.Key, c => c.Value with { }, StringComparer.Ordinal),
        };

        RetentionPlan first = RetentionPlanner.Plan(snapshot, policy, Footage.Now);

        Footage.AssertSamePlan(first, RetentionPlanner.Plan(snapshot, policy, Footage.Now));
        Footage.AssertSamePlan(first, RetentionPlanner.Plan(reordered, sameValues, Footage.Now));
    }

    [Fact]
    public void The_seeds_reach_every_case_the_checks_above_are_about()
    {
        int lockedWouldGo = 0;
        int lockedTooBig = 0;
        int fitsWithExpiry = 0;
        int cutoffSparesRegular = 0;
        int cutoffDeletesRegular = 0;
        int tieredUnderPressure = 0;
        int eventsSparedByRegular = 0;
        int eventsCut = 0;
        int eventsCutAndSpared = 0;
        int unreachable = 0;
        int validPlanDeletes = 0;
        int lockedTooBigDeletes = 0;
        int malformedWouldGo = 0;
        int heldBackWouldGo = 0;
        int heldBackOthersDelete = 0;
        int limitMissed = 0;
        int twinWouldGo = 0;
        int badIdLocked = 0;
        int reorderedDeletes = 0;

        for (int seed = 1; seed <= Seeds; seed++)
        {
            (Oracle oracle, RetentionPlan plan, HashSet<SegmentId> gone) = Run(seed);
            HashSet<SegmentId> forced = Forced(plan);
            bool pressure = forced.Count > 0;
            List<RecordedSegment> regularGone = [.. oracle.Regular.Where(s => gone.Contains(s.Id))];
            int eventsGone = oracle.Events.Count(s => gone.Contains(s.Id));

            // A locked segment that only the lock saves: it is past its target, or pressure took all else around it.
            lockedWouldGo += oracle.Locked.Any(s => Oracle.Age(s) >= TimeSpan.FromDays(oracle.TargetDays(s))) || (pressure && oracle.Locked.Count > 0) ? 1 : 0;
            lockedTooBig += oracle.LockedBytes > oracle.Limit ? 1 : 0;
            lockedTooBigDeletes += oracle.LockedBytes > oracle.Limit && forced.Count > 0 ? 1 : 0;
            malformedWouldGo += oracle.Malformed.Count > 0 && plan.Deletions.Count > 0 ? 1 : 0;
            heldBackWouldGo += oracle.HeldBack.Any(s => Oracle.Age(s) >= TimeSpan.FromDays(oracle.TargetDays(s))) || (pressure && oracle.HeldBack.Count > 0) ? 1 : 0;
            heldBackOthersDelete += oracle.HeldBack.Count > 0 && plan.Deletions.Count > 0 ? 1 : 0;
            limitMissed += Footage.Kept(oracle.Snapshot, plan) > oracle.Limit ? 1 : 0;

            // A well-formed row that shares its id with a malformed one, old enough to expire or under pressure.
            twinWouldGo += oracle.Malformed
                .GroupBy(s => s.Id)
                .Any(g => g.Any(s => s.SizeBytes < 0 || s.Duration < TimeSpan.Zero)
                    && g.Any(s => s.SizeBytes >= 0 && s.Duration >= TimeSpan.Zero && (pressure || Oracle.Age(s) >= TimeSpan.FromDays(oracle.TargetDays(s))))) ? 1 : 0;
            badIdLocked += oracle.Malformed.Any(s => s.Duration >= TimeSpan.Zero && oracle.IsLocked(s)) ? 1 : 0;
            fitsWithExpiry += oracle.Fits && oracle.Expired.Count > 0 && oracle.Regular.Count > 0 ? 1 : 0;
            cutoffSparesRegular += pressure && oracle.LargestCutoffThatFits() is { } a && oracle.Regular.Any(s => oracle.Key(s) < a - Margin) ? 1 : 0;
            cutoffDeletesRegular += regularGone.Count > 0 ? 1 : 0;
            tieredUnderPressure += regularGone.Any(s => s.Id.Stream == StreamRole.Main && oracle.Camera(s).Tiered) ? 1 : 0;
            eventsSparedByRegular += pressure && oracle.Events.Count > 0 && eventsGone == 0 ? 1 : 0;
            eventsCut += eventsGone > 0 ? 1 : 0;
            eventsCutAndSpared += eventsGone > 0 && eventsGone < oracle.Events.Count ? 1 : 0;
            unreachable += plan.Alerts.Any(x => x.Kind == RetentionAlertKind.LimitUnreachable) ? 1 : 0;
            validPlanDeletes += plan.Deletions.Count > 0 ? 1 : 0;
            reorderedDeletes += plan.Deletions.Count > 1 ? 1 : 0;
        }

        Assert.True(lockedTooBigDeletes >= 25, $"locked footage over the limit with other footage deleted: {lockedTooBigDeletes}");
        Assert.True(malformedWouldGo >= 40, $"malformed segment rows next to deletions: {malformedWouldGo}");
        Assert.True(heldBackWouldGo >= 25, $"held back footage that would otherwise go: {heldBackWouldGo}");
        Assert.True(heldBackOthersDelete >= 25, $"held back cameras while others delete: {heldBackOthersDelete}");
        Assert.True(twinWouldGo >= 20, $"well-formed rows sharing an id with a malformed row, that would otherwise go: {twinWouldGo}");
        Assert.True(badIdLocked >= 3, $"bad ids under a lock: {badIdLocked}");
        Assert.True(limitMissed >= 40, $"limit that cannot be met: {limitMissed}");
        Assert.True(lockedWouldGo >= 100, $"locked footage that would otherwise go: {lockedWouldGo}");
        Assert.True(lockedTooBig >= 30, $"locked footage over the limit: {lockedTooBig}");
        Assert.True(fitsWithExpiry >= 100, $"footage that fits, with expiry: {fitsWithExpiry}");
        Assert.True(cutoffSparesRegular >= 60, $"pressure with regular footage below the cutoff: {cutoffSparesRegular}");
        Assert.True(cutoffDeletesRegular >= 100, $"pressure that deletes regular footage: {cutoffDeletesRegular}");
        Assert.True(tieredUnderPressure >= 60, $"pressure on the main stream of a tiered camera: {tieredUnderPressure}");
        Assert.True(eventsSparedByRegular >= 20, $"pressure that regular footage absorbs while events exist: {eventsSparedByRegular}");
        Assert.True(eventsCut >= 30, $"pressure that reaches event footage: {eventsCut}");
        Assert.True(eventsCutAndSpared >= 20, $"pressure that takes some event footage and leaves some: {eventsCutAndSpared}");
        Assert.True(unreachable >= 50, $"limit above the filesystem figure: {unreachable}");
        Assert.True(validPlanDeletes >= 300, $"valid plans that delete: {validPlanDeletes}");
        Assert.True(reorderedDeletes >= 300, $"plans with an order to keep: {reorderedDeletes}");
    }
}
