using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>Invariants every plan must hold, checked over seeded pseudo-random snapshots and policies.</summary>
public class PlanInvariantTests
{
    private const int Seeds = 300;

    private static readonly string[] Cameras = ["gate", "yard", "porch", "gantry"];
    private static readonly string[] EventTypes = ["person", "vehicle", "motion"];
    private static readonly StreamRole[] Streams = [StreamRole.Main, StreamRole.Sub];

    public static TheoryData<int> AllSeeds => [.. Enumerable.Range(1, Seeds)];

    private static bool IsForced(Deletion deletion) => deletion.Rule is DeletionRule.SpacePressure or DeletionRule.Fairness;

    private static CameraRetention RandomCamera(Random random)
    {
        var types = new Dictionary<string, EventTypeRetention>(StringComparer.Ordinal);
        foreach (string type in EventTypes)
        {
            if (random.Next(3) > 0)
            {
                types[type] = new EventTypeRetention(
                    random.Next(2) == 0 ? null : TimeSpan.FromDays(random.Next(1, 60)),
                    random.Next(2) == 0 ? null : TimeSpan.FromSeconds(random.Next(0, 120)),
                    random.Next(2) == 0 ? null : TimeSpan.FromSeconds(random.Next(0, 120)));
            }
        }

        return new CameraRetention
        {
            Mode = (RecordingMode)random.Next(3),
            MainRetention = TimeSpan.FromDays(random.Next(0, 20)),
            SubRetention = TimeSpan.FromDays(random.Next(0, 40)),
            HoldWindow = TimeSpan.FromMinutes(random.Next(0, 3 * 24 * 60)),
            PreRoll = TimeSpan.FromSeconds(random.Next(0, 60)),
            PostRoll = TimeSpan.FromSeconds(random.Next(0, 60)),
            CountedEvents = EventTypes.Where(_ => random.Next(2) == 0).ToHashSet(StringComparer.Ordinal),
            EventTypes = types,
            VolumeShare = random.Next(4) == 0 ? 0 : random.NextDouble() / 2,
            EventCap = random.Next(3) == 0 ? 1.0 : random.NextDouble() / 4,
        };
    }

    /// <summary>A snapshot of well-formed footage (unique ids, sizes of zero or more) with a policy that often puts it under pressure.</summary>
    private static (RetentionSnapshot Snapshot, RetentionPolicy Policy) Generate(int seed)
    {
        var random = new Random(seed);
        string[] cameras = Cameras[..random.Next(1, Cameras.Length + 1)];
        int minutes = random.Next(1, 120);
        DateTimeOffset oldest = Footage.Now.AddDays(-random.Next(1, 45));
        TimeSpan step = (Footage.Now - oldest) / minutes;

        var segments = new List<RecordedSegment>();
        foreach (string camera in cameras)
        {
            int bitrate = random.Next(4) == 0 ? 10 : 1;
            foreach (StreamRole stream in Streams)
            {
                for (int i = 0; i < minutes; i++)
                {
                    if (random.Next(4) > 0)
                    {
                        long size = random.Next(0, 500) * bitrate / (stream == StreamRole.Sub ? 5 : 1);
                        segments.Add(new RecordedSegment(
                            new SegmentId(camera, stream, oldest + (step * i)),
                            TimeSpan.FromSeconds(random.Next(1, 90)),
                            size));
                    }
                }
            }
        }

        var events = new List<RecordedEvent>();
        int eventCount = random.Next(0, 30);
        for (int i = 0; i < eventCount; i++)
        {
            DateTimeOffset start = oldest + ((Footage.Now - oldest) * random.NextDouble());
            events.Add(new RecordedEvent(
                Cameras[random.Next(Cameras.Length)],
                EventTypes[random.Next(EventTypes.Length)],
                start,
                start.AddSeconds(random.Next(0, 3600))));
        }

        long total = segments.Sum(s => s.SizeBytes);
        var policy = new RetentionPolicy
        {
            Global = RandomCamera(random),
            Cameras = cameras.Where(_ => random.Next(2) == 0).ToDictionary(c => c, _ => RandomCamera(random), StringComparer.Ordinal),
            CapacityBytes = Math.Max(1, total),
            HighWaterMarkBytes = random.Next(3) == 0 ? total : (long)(total * random.NextDouble()),
        };

        Shuffle(random, segments);
        return (new RetentionSnapshot(segments, events), policy);
    }

    private static void Shuffle<T>(Random random, List<T> items)
    {
        for (int i = items.Count - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }

    /// <summary>The spec's protection rule, written the slow and obvious way.</summary>
    private static bool IsProtected(RecordedSegment segment, RetentionSnapshot snapshot, RetentionPolicy policy)
    {
        CameraRetention camera = policy.Cameras.GetValueOrDefault(segment.Id.CameraId, policy.Global);
        DateTimeOffset end = segment.Id.StartUtc + segment.Duration;
        foreach (RecordedEvent e in snapshot.Events)
        {
            if (e.CameraId != segment.Id.CameraId || !camera.CountedEvents.Contains(e.Type))
            {
                continue;
            }

            EventTypeRetention? type = camera.EventTypes.GetValueOrDefault(e.Type);
            DateTimeOffset from = e.StartUtc - (type?.PreRoll ?? camera.PreRoll);
            DateTimeOffset to = e.EndUtc + (type?.PostRoll ?? camera.PostRoll);
            if (from < end && to >= segment.Id.StartUtc)
            {
                return true;
            }
        }

        return false;
    }

    [Theory]
    [MemberData(nameof(AllSeeds))]
    public void No_segment_appears_twice_and_every_entry_is_in_the_snapshot(int seed)
    {
        (RetentionSnapshot snapshot, RetentionPolicy policy) = Generate(seed);

        RetentionPlan plan = RetentionPlanner.Plan(snapshot, policy, Footage.Now);

        Assert.Equal(plan.Deletions.Count, plan.Deletions.Select(d => d.Segment).Distinct().Count());
        var known = snapshot.Segments.ToDictionary(s => s.Id, s => s.SizeBytes);
        Assert.All(plan.Deletions, d => Assert.Contains(d.Segment, known));
        Assert.Equal(plan.Deletions.Sum(d => known[d.Segment]), plan.Summary.BytesFreed);
    }

    [Theory]
    [MemberData(nameof(AllSeeds))]
    public void The_plan_gets_under_the_high_water_mark_and_takes_no_more_than_that_needs(int seed)
    {
        (RetentionSnapshot snapshot, RetentionPolicy policy) = Generate(seed);

        RetentionPlan plan = RetentionPlanner.Plan(snapshot, policy, Footage.Now);

        long left = Footage.After(snapshot, plan).Segments.Sum(s => s.SizeBytes);
        Assert.True(left <= policy.HighWaterMarkBytes, $"{left} bytes left over a mark of {policy.HighWaterMarkBytes}");

        // Scheduled deletions come first; the forced ones follow, and without the last of them the volume would still be over.
        Deletion[] forced = [.. plan.Deletions.SkipWhile(d => !IsForced(d))];
        Assert.All(forced, d => Assert.True(IsForced(d)));
        if (forced.Length > 0)
        {
            long last = snapshot.Segments.First(s => s.Id == forced[^1].Segment).SizeBytes;
            Assert.True(left + last > policy.HighWaterMarkBytes);
        }
    }

    [Theory]
    [MemberData(nameof(AllSeeds))]
    public void Nothing_protected_is_forced_out_while_unprotected_footage_of_the_same_stream_remains(int seed)
    {
        (RetentionSnapshot snapshot, RetentionPolicy policy) = Generate(seed);

        RetentionPlan plan = RetentionPlanner.Plan(snapshot, policy, Footage.Now);

        var sizes = snapshot.Segments.ToDictionary(s => s.Id);
        RecordedSegment[] survivors = [.. Footage.After(snapshot, plan).Segments];
        foreach (Deletion deletion in plan.Deletions.Where(IsForced))
        {
            if (IsProtected(sizes[deletion.Segment], snapshot, policy))
            {
                Assert.DoesNotContain(
                    survivors,
                    s => s.Id.Stream == deletion.Segment.Stream && !IsProtected(s, snapshot, policy));
            }
        }

        // Stronger, and what the spec's order says: main before sub, and both before anything protected.
        bool forcedSub = plan.Deletions.Any(d => IsForced(d) && d.Segment.Stream == StreamRole.Sub && !IsProtected(sizes[d.Segment], snapshot, policy));
        bool forcedProtected = plan.Deletions.Any(d => IsForced(d) && IsProtected(sizes[d.Segment], snapshot, policy));
        if (forcedSub || forcedProtected)
        {
            Assert.DoesNotContain(survivors, s => s.Id.Stream == StreamRole.Main && !IsProtected(s, snapshot, policy));
        }

        if (forcedProtected)
        {
            Assert.DoesNotContain(survivors, s => !IsProtected(s, snapshot, policy));
        }
    }

    [Theory]
    [MemberData(nameof(AllSeeds))]
    public void The_summary_agrees_with_the_list(int seed)
    {
        (RetentionSnapshot snapshot, RetentionPolicy policy) = Generate(seed);

        RetentionPlan plan = RetentionPlanner.Plan(snapshot, policy, Footage.Now);

        var segments = snapshot.Segments.ToDictionary(s => s.Id);
        bool forced = plan.Deletions.Any(IsForced);
        bool forcedProtected = plan.Deletions.Any(d => IsForced(d) && IsProtected(segments[d.Segment], snapshot, policy));
        Assert.Equal(forced, plan.Summary.TargetMissed);
        Assert.Equal(forced, plan.Summary.Alerts.Contains(RetentionAlert.RetentionTargetNotMet));
        Assert.Equal(forcedProtected, plan.Summary.Alerts.Contains(RetentionAlert.EventProtectedFootageDeleted));
        Assert.Equal(plan.Summary.Alerts.Count, plan.Summary.Alerts.Distinct().Count());
    }

    [Theory]
    [MemberData(nameof(AllSeeds))]
    public void The_same_inputs_give_the_same_plan_in_whatever_order_the_snapshot_lists_them(int seed)
    {
        (RetentionSnapshot snapshot, RetentionPolicy policy) = Generate(seed);
        var random = new Random(seed ^ 0x5eed);
        List<RecordedSegment> segments = [.. snapshot.Segments];
        List<RecordedEvent> events = [.. snapshot.Events];
        Shuffle(random, segments);
        Shuffle(random, events);

        RetentionPlan plan = RetentionPlanner.Plan(snapshot, policy, Footage.Now);
        RetentionPlan again = RetentionPlanner.Plan(snapshot, policy, Footage.Now);
        RetentionPlan shuffled = RetentionPlanner.Plan(new RetentionSnapshot(segments, events), policy, Footage.Now);

        Assert.Equal(plan.Deletions, again.Deletions);
        Assert.Equal(plan.Deletions, shuffled.Deletions);
        Assert.Equal(plan.Summary.BytesFreed, shuffled.Summary.BytesFreed);
        Assert.Equal(plan.Summary.Alerts, shuffled.Summary.Alerts);
    }

    [Theory]
    [MemberData(nameof(AllSeeds))]
    public void Carrying_the_plan_out_leaves_nothing_more_to_delete(int seed)
    {
        (RetentionSnapshot snapshot, RetentionPolicy policy) = Generate(seed);

        RetentionPlan plan = RetentionPlanner.Plan(snapshot, policy, Footage.Now);
        RetentionPlan next = RetentionPlanner.Plan(Footage.After(snapshot, plan), policy, Footage.Now);

        Assert.Empty(next.Deletions);
    }

    /// <summary>Values no index should hold, to show the planner copes rather than throws.</summary>
    private static (RetentionSnapshot Snapshot, RetentionPolicy Policy, DateTimeOffset Now) GenerateHostile(int seed)
    {
        var random = new Random(seed);
        DateTimeOffset[] instants =
        [
            DateTimeOffset.MinValue, DateTimeOffset.MaxValue, DateTimeOffset.UnixEpoch, Footage.Now,
            Footage.Now.AddDays(-20), Footage.Now.AddDays(20), new(2026, 10, 12, 14, 0, 0, TimeSpan.FromHours(14)),
        ];
        TimeSpan[] spans =
        [
            TimeSpan.MinValue, TimeSpan.MaxValue, TimeSpan.Zero, TimeSpan.FromTicks(-1), TimeSpan.FromSeconds(60), TimeSpan.FromDays(14),
        ];
        long[] sizes = [long.MinValue, long.MaxValue, -1, 0, 1, 1000, long.MaxValue / 2];
        double[] fractions = [double.NaN, double.PositiveInfinity, double.NegativeInfinity, -1, 0, 0.5, 1, 1e300];
        string?[] ids = ["gate", "yard", string.Empty, null, "GATE", "gåte"];

        T Pick<T>(T[] from) => from[random.Next(from.Length)];

        CameraRetention Camera() => new()
        {
            Mode = (RecordingMode)random.Next(-1, 5),
            MainRetention = Pick(spans),
            SubRetention = Pick(spans),
            HoldWindow = Pick(spans),
            PreRoll = Pick(spans),
            PostRoll = Pick(spans),
            CountedEvents = EventTypes.Where(_ => random.Next(2) == 0).ToHashSet(),
            EventTypes = EventTypes.Where(_ => random.Next(2) == 0).ToDictionary(
                t => t,
                _ => new EventTypeRetention(
                    random.Next(2) == 0 ? null : Pick(spans),
                    random.Next(2) == 0 ? null : Pick(spans),
                    random.Next(2) == 0 ? null : Pick(spans))),
            VolumeShare = Pick(fractions),
            EventCap = Pick(fractions),
        };

        RecordedSegment[] segments =
        [
            .. Enumerable.Range(0, random.Next(0, 40)).Select(_ => new RecordedSegment(
                new SegmentId(Pick(ids)!, (StreamRole)random.Next(-1, 4), Pick(instants)), Pick(spans), Pick(sizes))),
        ];
        RecordedEvent[] events =
        [
            .. Enumerable.Range(0, random.Next(0, 20)).Select(_ => new RecordedEvent(
                Pick(ids)!, random.Next(5) == 0 ? null! : Pick(EventTypes), Pick(instants), Pick(instants))),
        ];
        var policy = new RetentionPolicy
        {
            Global = Camera(),
            Cameras = new Dictionary<string, CameraRetention> { ["gate"] = Camera(), [string.Empty] = Camera() },
            CapacityBytes = Pick(sizes),
            HighWaterMarkBytes = Pick(sizes),
        };
        return (new RetentionSnapshot(segments, events), policy, Pick(instants));
    }

    [Theory]
    [MemberData(nameof(AllSeeds))]
    public void The_planner_never_throws_and_never_repeats_itself_whatever_the_index_holds(int seed)
    {
        (RetentionSnapshot snapshot, RetentionPolicy policy, DateTimeOffset now) = GenerateHostile(seed);

        RetentionPlan plan = RetentionPlanner.Plan(snapshot, policy, now);
        RetentionPlan again = RetentionPlanner.Plan(snapshot, policy, now);

        Assert.Equal(plan.Deletions.Count, plan.Deletions.Select(d => d.Segment).Distinct().Count());
        Assert.All(plan.Deletions, d => Assert.Contains(snapshot.Segments, s => s.Id == d.Segment));
        Assert.Equal(plan.Deletions, again.Deletions);
        Assert.True(plan.Summary.BytesFreed >= 0);
    }
}
