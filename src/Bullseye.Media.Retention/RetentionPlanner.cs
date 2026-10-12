using Bullseye.Media.Domain;

namespace Bullseye.Media.Retention;

/// <summary>
/// Decides which segments to delete. It is a pure function of its three arguments: it reads no clock
/// and no disk, and it deletes nothing itself. An executor carries the plan out.
/// <para>
/// Classes. A segment covers [start, start + duration); one of no length counts as the instant at its start.
/// It is <b>locked</b> when it overlaps a locked range of its camera, and locked footage is never in a plan.
/// Otherwise it is <b>event</b> footage when it overlaps the protected range of a counted event of its camera,
/// by any amount and as a whole. Everything else is <b>regular</b>. Ranges are closed, and overlap means
/// sharing more than the segment's end instant.
/// </para>
/// <para>
/// Expiry. Age runs from the segment's end, and a segment whose age is exactly its target is expired.
/// The target of regular sub footage is <c>total_days</c>; of regular main footage <c>high_quality_days</c>
/// when <c>tiered</c>, else <c>total_days</c>. The target of event footage, in both streams, is
/// <c>event_days</c> (<c>total_days</c> when unset), but never less than the target the same segment would
/// have as regular footage: an event never shortens a segment's life.
/// </para>
/// <para>
/// Space pressure. The effective limit is the smaller of the configured limit and the filesystem figure.
/// While what is left after expiry is over it, regular segments go in the order of one system-wide scale:
/// a segment's key is its age in days, multiplied by <c>total_days / high_quality_days</c> for the main
/// stream of a tiered camera. The largest key goes first, a tie going to the lower camera id, then main
/// before sub, then the earlier start. This is "oldest first across all cameras" with both windows of a
/// tiered camera shrinking by the same fraction, and it knows no per-camera share. The planner stops at
/// the first deletion that brings the kept bytes to the limit or below. The key of the last segment taken
/// is the cutoff age A: no regular segment with a smaller key is deleted. Only when no regular segment is
/// left does event footage go, oldest first across cameras with the same tie rule.
/// </para>
/// <para>
/// When locked footage alone is over the limit, the limit cannot be met: only expired footage is deleted
/// and <see cref="RetentionAlertKind.LockedExceedsLimit"/> is raised.
/// </para>
/// <para>
/// Fail closed. A value that makes no sense, in the policy or in the snapshot, is never repaired: the plan
/// is empty and <see cref="RetentionAlertKind.PolicyInvalid"/> names the field. The planner does not throw.
/// </para>
/// <para>
/// Cost, for n segments, e events and locked ranges and c cameras: O(n log n + e log e) time, from one sort
/// of the segments, one of the ranges, a binary search per segment and, under pressure, one sort of the
/// candidates; O(n + e + c) memory.
/// </para>
/// </summary>
public static class RetentionPlanner
{
    /// <summary>The largest accepted number of days in a policy.</summary>
    public const double MaxDays = 100_000;

    private const byte Regular = 0;
    private const byte Event = 1;

    private const int BadCamera = 1;
    private const int BadStream = 2;
    private const int BadDuration = 4;
    private const int BadSize = 8;
    private const int BadEnd = 16;
    private const int BadPreRoll = 32;
    private const int BadPostRoll = 64;

    private static readonly RetentionSummary EmptySummary = new(0, 0, null, null, []);

    public static RetentionPlan Plan(RetentionSnapshot? snapshot, RetentionPolicy? policy, DateTimeOffset now)
    {
        if (policy is null)
        {
            return Invalid("policy");
        }

        if (snapshot is null)
        {
            return Invalid("snapshot");
        }

        if (InvalidPolicyField(policy, snapshot.FilesystemCapacityBytes, out Dictionary<string, CameraRetention> overrides) is { } policyField)
        {
            return Invalid(policyField);
        }

        if (snapshot.Segments is not { } segments)
        {
            return Invalid("segments");
        }

        if (snapshot.Events is not { } events)
        {
            return Invalid("events");
        }

        if (snapshot.Locked is not { } locked)
        {
            return Invalid("locked");
        }

        if (InvalidEventField(events) is { } eventField)
        {
            return Invalid(eventField);
        }

        if (InvalidLockField(locked) is { } lockField)
        {
            return Invalid(lockField);
        }

        if (Index(segments, out Segment[] sorted, out string[] cameraIds) is { } segmentField)
        {
            return Invalid(segmentField);
        }

        long nowTicks = now.UtcTicks;
        var cameraIndex = new Dictionary<string, int>(cameraIds.Length, StringComparer.Ordinal);
        var settings = new Targets[cameraIds.Length];
        for (int i = 0; i < cameraIds.Length; i++)
        {
            cameraIndex.Add(cameraIds[i], i);
            settings[i] = Targets.Of(overrides.GetValueOrDefault(cameraIds[i], policy.Global));
        }

        Ranges lockedRanges = Ranges.Of(LockedRanges(locked, cameraIndex), cameraIds.Length);
        Ranges eventRanges = Ranges.Of(EventRanges(events, cameraIndex, nowTicks), cameraIds.Length);

        var deletions = new List<Deletion>();
        var regular = new List<int>();
        var eventFootage = new List<int>();
        Int128 total = 0;
        Int128 kept = 0;
        Int128 lockedBytes = 0;
        for (int i = 0; i < sorted.Length; i++)
        {
            ref Segment segment = ref sorted[i];
            total += segment.Bytes;

            // A segment of no length is the instant at its start.
            long end = segment.End > segment.Start ? segment.End : AddCapped(segment.Start, 1);
            if (lockedRanges.Overlap(segment.Camera, segment.Start, end))
            {
                lockedBytes += segment.Bytes;
                kept += segment.Bytes;
                continue;
            }

            Targets targets = settings[segment.Camera];
            long target = segment.Stream == (byte)StreamRole.Main ? targets.MainTicks : targets.SubTicks;
            if (eventRanges.Overlap(segment.Camera, segment.Start, end))
            {
                segment.Class = Event;
                target = Math.Max(target, targets.EventTicks);
            }

            // Both instants are ticks since year 1, so the difference cannot overflow.
            if (nowTicks - segment.End >= target)
            {
                deletions.Add(ToDeletion(segments, segment, DeletionReason.Expired));
            }
            else
            {
                kept += segment.Bytes;
                (segment.Class == Event ? eventFootage : regular).Add(i);
            }
        }

        var alerts = new List<RetentionAlert>();
        long limit = policy.SpaceLimitBytes;
        if (snapshot.FilesystemCapacityBytes is { } filesystem && filesystem < limit)
        {
            limit = filesystem;
            alerts.Add(new RetentionAlert(RetentionAlertKind.LimitUnreachable, "storage.space_limit_bytes"));
        }

        double? cutoff = null;
        double? eventCutoff = null;
        if (lockedBytes > limit)
        {
            alerts.Add(new RetentionAlert(RetentionAlertKind.LockedExceedsLimit, "storage.space_limit_bytes"));
        }
        else if (kept > limit)
        {
            double[] keys = new double[sorted.Length];
            foreach (int i in regular)
            {
                double ageDays = (double)(nowTicks - sorted[i].End) / TimeSpan.TicksPerDay;
                keys[i] = sorted[i].Stream == (byte)StreamRole.Main ? ageDays * settings[sorted[i].Camera].MainScale : ageDays;
            }

            // The segments are in the order of the tie rule already, so the index settles a tie.
            regular.Sort((x, y) => keys[x] != keys[y] ? keys[y].CompareTo(keys[x]) : x.CompareTo(y));
            cutoff = 0;
            foreach (int i in regular)
            {
                if (kept <= limit)
                {
                    break;
                }

                deletions.Add(ToDeletion(segments, sorted[i], DeletionReason.SpacePressure));
                kept -= sorted[i].Bytes;
                cutoff = keys[i];
            }

            if (kept > limit)
            {
                // Every regular segment is gone, so regular footage reaches no further back than now.
                cutoff = Math.Min(0, cutoff.Value);
                eventFootage.Sort((x, y) => sorted[x].End != sorted[y].End ? sorted[x].End.CompareTo(sorted[y].End) : x.CompareTo(y));
                foreach (int i in eventFootage)
                {
                    if (kept <= limit)
                    {
                        break;
                    }

                    deletions.Add(ToDeletion(segments, sorted[i], DeletionReason.SpacePressure));
                    kept -= sorted[i].Bytes;
                    eventCutoff = (double)(nowTicks - sorted[i].End) / TimeSpan.TicksPerDay;
                }
            }
        }

        var summary = new RetentionSummary(Capped(total), Capped(kept), cutoff, eventCutoff, Reach(cameraIds, overrides, policy.Global, cutoff));
        return new RetentionPlan(deletions, alerts, summary);
    }

    private static RetentionPlan Invalid(string field) =>
        new([], [new RetentionAlert(RetentionAlertKind.PolicyInvalid, field)], EmptySummary);

    private static Deletion ToDeletion(IReadOnlyList<RecordedSegment> segments, in Segment segment, DeletionReason reason) =>
        new(segments[segment.Input].Id, segment.Bytes, segment.Class == Event ? FootageClass.Event : FootageClass.Regular, reason);

    /// <summary>The first bad value of the policy, or null. The overrides are checked in the order of their camera ids.</summary>
    private static string? InvalidPolicyField(RetentionPolicy policy, long? filesystem, out Dictionary<string, CameraRetention> overrides)
    {
        overrides = new Dictionary<string, CameraRetention>(StringComparer.Ordinal);
        if (policy.SpaceLimitBytes <= 0)
        {
            return "storage.space_limit_bytes";
        }

        if (filesystem is <= 0)
        {
            return "filesystem_capacity_bytes";
        }

        if (policy.Global is not { } global)
        {
            return "retention";
        }

        if (InvalidCameraField(global) is { } globalField)
        {
            return globalField;
        }

        if (policy.Cameras is not { } cameras)
        {
            return "cameras";
        }

        var entries = new List<KeyValuePair<string, CameraRetention>>(cameras);
        entries.Sort((x, y) => string.CompareOrdinal(x.Key, y.Key));
        foreach ((string id, CameraRetention camera) in entries)
        {
            if (id is null || !overrides.TryAdd(id, camera))
            {
                return "cameras";
            }

            if (camera is null)
            {
                return $"cameras[{id}]";
            }

            if (InvalidCameraField(camera) is { } field)
            {
                return $"cameras[{id}].{field}";
            }
        }

        return null;
    }

    private static string? InvalidCameraField(CameraRetention camera)
    {
        if (!IsDays(camera.TotalDays))
        {
            return "retention.total_days";
        }

        // Read only when tiered: with the feature off the value is unused and may hold anything.
        if (camera.Tiered && !(camera.HighQualityDays is { } high && IsDays(high) && high <= camera.TotalDays))
        {
            return "retention.high_quality_days";
        }

        return camera.EventDays is { } eventDays && !IsDays(eventDays) ? "retention.event_days" : null;
    }

    /// <summary>False for NaN too, which fails every comparison.</summary>
    private static bool IsDays(double days) => days >= 1 && days <= MaxDays;

    private static string? InvalidEventField(IReadOnlyList<RecordedEvent> events)
    {
        int bad = 0;
        for (int i = 0; i < events.Count; i++)
        {
            RecordedEvent e = events[i];
            bad |= e.CameraId is null ? BadCamera : 0;
            bad |= e.EndUtc is { } end && end.UtcTicks < e.StartUtc.UtcTicks ? BadEnd : 0;
            bad |= e.PreRoll < TimeSpan.Zero ? BadPreRoll : 0;
            bad |= e.PostRoll < TimeSpan.Zero ? BadPostRoll : 0;
        }

        // A fixed order of fields, so the answer does not depend on the order of the list.
        return (bad & BadCamera) != 0 ? "events.camera_id"
            : (bad & BadEnd) != 0 ? "events.end"
            : (bad & BadPreRoll) != 0 ? "events.pre_roll"
            : (bad & BadPostRoll) != 0 ? "events.post_roll"
            : null;
    }

    private static string? InvalidLockField(IReadOnlyList<LockedRange> locked)
    {
        int bad = 0;
        for (int i = 0; i < locked.Count; i++)
        {
            bad |= locked[i].CameraId is null ? BadCamera : 0;
            bad |= locked[i].EndUtc.UtcTicks < locked[i].StartUtc.UtcTicks ? BadEnd : 0;
        }

        return (bad & BadCamera) != 0 ? "locked.camera_id" : (bad & BadEnd) != 0 ? "locked.end" : null;
    }

    /// <summary>
    /// Checks the segments and puts them in the planner's own order: camera id, main before sub, start.
    /// Camera numbers follow the ordinal order of the ids, so nothing depends on the order of the input.
    /// </summary>
    private static string? Index(IReadOnlyList<RecordedSegment> segments, out Segment[] sorted, out string[] cameraIds)
    {
        sorted = new Segment[segments.Count];
        cameraIds = [];
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        int bad = 0;
        for (int i = 0; i < sorted.Length; i++)
        {
            RecordedSegment recorded = segments[i];
            if (recorded.Id.CameraId is not { } cameraId)
            {
                bad |= BadCamera;
                continue;
            }

            bad |= recorded.Id.Stream is StreamRole.Main or StreamRole.Sub ? 0 : BadStream;
            bad |= recorded.Duration < TimeSpan.Zero ? BadDuration : 0;
            bad |= recorded.SizeBytes < 0 ? BadSize : 0;

            if (!seen.TryGetValue(cameraId, out int camera))
            {
                camera = seen.Count;
                seen.Add(cameraId, camera);
            }

            long start = recorded.Id.StartUtc.UtcTicks;
            sorted[i] = new Segment
            {
                Start = start,
                End = AddCapped(start, Math.Max(0, recorded.Duration.Ticks)),
                Bytes = recorded.SizeBytes,
                Camera = camera,
                Input = i,
                Stream = (byte)recorded.Id.Stream,
            };
        }

        if (bad != 0)
        {
            return (bad & BadCamera) != 0 ? "segments.camera_id"
                : (bad & BadStream) != 0 ? "segments.stream"
                : (bad & BadDuration) != 0 ? "segments.duration"
                : "segments.size_bytes";
        }

        cameraIds = [.. seen.Keys];
        Array.Sort(cameraIds, StringComparer.Ordinal);
        int[] ordinal = new int[cameraIds.Length];
        for (int i = 0; i < cameraIds.Length; i++)
        {
            ordinal[seen[cameraIds[i]]] = i;
        }

        for (int i = 0; i < sorted.Length; i++)
        {
            sorted[i].Camera = ordinal[sorted[i].Camera];
        }

        sorted.AsSpan().Sort(static (x, y) =>
            x.Camera != y.Camera ? x.Camera.CompareTo(y.Camera)
            : x.Stream != y.Stream ? x.Stream.CompareTo(y.Stream)
            : x.Start.CompareTo(y.Start));

        // Counting a segment twice would overstate what is stored, and choosing one of the two would
        // depend on the order of the list.
        for (int i = 1; i < sorted.Length; i++)
        {
            if (sorted[i].Camera == sorted[i - 1].Camera && sorted[i].Stream == sorted[i - 1].Stream && sorted[i].Start == sorted[i - 1].Start)
            {
                return "segments.id";
            }
        }

        return null;
    }

    private static List<Range> LockedRanges(IReadOnlyList<LockedRange> locked, Dictionary<string, int> cameraIndex)
    {
        var ranges = new List<Range>();
        for (int i = 0; i < locked.Count; i++)
        {
            if (cameraIndex.TryGetValue(locked[i].CameraId, out int camera))
            {
                ranges.Add(new Range(camera, locked[i].StartUtc.UtcTicks, locked[i].EndUtc.UtcTicks));
            }
        }

        return ranges;
    }

    private static List<Range> EventRanges(IReadOnlyList<RecordedEvent> events, Dictionary<string, int> cameraIndex, long now)
    {
        var ranges = new List<Range>();
        for (int i = 0; i < events.Count; i++)
        {
            RecordedEvent e = events[i];
            if (!e.Counted || !cameraIndex.TryGetValue(e.CameraId, out int camera))
            {
                continue;
            }

            long start = e.StartUtc.UtcTicks;
            long from = start < e.PreRoll.Ticks ? 0 : start - e.PreRoll.Ticks;

            // An event in progress protects up to now. Should its start lie ahead of now, it protects up to that start.
            long to = e.EndUtc is { } end ? AddCapped(end.UtcTicks, e.PostRoll.Ticks) : Math.Max(now, start);
            ranges.Add(new Range(camera, from, to));
        }

        return ranges;
    }

    private static CameraReach[] Reach(
        string[] cameraIds,
        Dictionary<string, CameraRetention> overrides,
        CameraRetention global,
        double? cutoff)
    {
        var ids = new SortedSet<string>(cameraIds, StringComparer.Ordinal);
        ids.UnionWith(overrides.Keys);
        var reach = new CameraReach[ids.Count];
        int next = 0;
        foreach (string id in ids)
        {
            CameraRetention camera = overrides.GetValueOrDefault(id, global);
            double sub = cutoff is { } a ? Math.Clamp(a, 0, camera.TotalDays) : camera.TotalDays;
            double main = camera is { Tiered: true, HighQualityDays: { } high } ? sub * (high / camera.TotalDays) : sub;
            reach[next++] = new CameraReach(id, sub, main);
        }

        return reach;
    }

    private static long AddCapped(long value, long nonNegative) =>
        value > long.MaxValue - nonNegative ? long.MaxValue : value + nonNegative;

    private static long Capped(Int128 bytes) => (long)Int128.Min(bytes, long.MaxValue);

    private struct Segment
    {
        public long Start;
        public long End;
        public long Bytes;
        public int Camera;
        public int Input;
        public byte Stream;
        public byte Class;
    }

    private readonly record struct Range(int Camera, long From, long To);

    /// <summary>One camera's targets in ticks, and what a main segment's age is multiplied by on the pressure scale.</summary>
    private readonly record struct Targets(long SubTicks, long MainTicks, long EventTicks, double MainScale)
    {
        public static Targets Of(CameraRetention camera)
        {
            long total = Ticks(camera.TotalDays);
            double? high = camera.Tiered ? camera.HighQualityDays : null;
            return new Targets(
                total,
                high is { } days ? Ticks(days) : total,
                camera.EventDays is { } eventDays ? Ticks(eventDays) : total,
                high is { } scaled ? camera.TotalDays / scaled : 1);
        }

        // At most MaxDays, so far inside the range of a long.
        private static long Ticks(double days) => (long)(days * TimeSpan.TicksPerDay);
    }

    /// <summary>Closed ranges per camera, merged into disjoint ones in ascending order.</summary>
    private sealed class Ranges
    {
        private readonly int[] _first;
        private readonly long[] _from;
        private readonly long[] _to;

        private Ranges(int[] first, long[] from, long[] to)
        {
            _first = first;
            _from = from;
            _to = to;
        }

        public static Ranges Of(List<Range> ranges, int cameraCount)
        {
            ranges.Sort(static (x, y) =>
                x.Camera != y.Camera ? x.Camera.CompareTo(y.Camera)
                : x.From != y.From ? x.From.CompareTo(y.From)
                : x.To.CompareTo(y.To));

            int[] first = new int[cameraCount + 1];
            long[] from = new long[ranges.Count];
            long[] to = new long[ranges.Count];
            int count = 0;
            int camera = 0;
            foreach (Range range in ranges)
            {
                while (camera < range.Camera)
                {
                    first[++camera] = count;
                }

                if (count > first[camera] && range.From <= to[count - 1])
                {
                    to[count - 1] = Math.Max(to[count - 1], range.To);
                }
                else
                {
                    from[count] = range.From;
                    to[count] = range.To;
                    count++;
                }
            }

            while (camera < cameraCount)
            {
                first[++camera] = count;
            }

            return new Ranges(first, from, to);
        }

        /// <summary>Whether [start, end) of the camera shares time with one of its ranges.</summary>
        public bool Overlap(int camera, long start, long end)
        {
            int low = _first[camera];
            int last = _first[camera + 1];
            int high = last;
            while (low < high)
            {
                int middle = low + ((high - low) / 2);
                if (_to[middle] >= start)
                {
                    high = middle;
                }
                else
                {
                    low = middle + 1;
                }
            }

            return low < last && _from[low] < end;
        }
    }
}
