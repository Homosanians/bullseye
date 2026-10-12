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
/// stream of a tiered camera. The largest key goes first. This is "oldest first across all cameras" with
/// both windows of a tiered camera shrinking by the same fraction, and it knows no per-camera share.
/// The planner stops at the first deletion that brings the kept bytes to the limit or below. The key of
/// the last segment taken is the cutoff age A: no regular segment with a smaller key is deleted. Only when
/// no regular segment is left does event footage go, oldest first across cameras.
/// </para>
/// <para>
/// Ties. Segments with the same key (for event footage: the same end) go in a fixed order: the earlier
/// start first, then the lower camera id (ordinal), then main before sub. These three are the segment's
/// id, so the order is total and the plan never depends on the order of the input. Because the planner
/// stops at the first deletion that is enough, some segments of a tie at the cutoff may stay.
/// </para>
/// <para>
/// The limit is hard. When locked footage alone is over it, the limit cannot be met, but pressure does not
/// stop: everything else that may go is deleted, regular first, down to nothing if need be, and
/// <see cref="RetentionAlertKind.LockedExceedsLimit"/> gives the locked bytes and the limit.
/// </para>
/// <para>
/// Bad input, in three kinds.
/// A policy value that makes no sense, a missing policy, snapshot or list: the plan is empty and
/// <see cref="RetentionAlertKind.PolicyInvalid"/> names the field.
/// A segment row that makes no sense (no camera, unknown stream, negative duration, negative size, or the
/// same id as another row): the row is never planned for deletion and counts as kept with a size of zero
/// or more; everything else is planned as usual.
/// An event or lock row that makes no sense (end before start, negative pre-roll or post-roll, no camera):
/// what it protects cannot be known, so nothing of its camera is deleted in this plan, expired or not;
/// the other cameras are planned as usual and carry the pressure. A row that names no camera holds back
/// every camera. Both raise <see cref="RetentionAlertKind.SnapshotRowInvalid"/>. An event or lock on a
/// camera that has no stored segments is not an error. The planner does not throw.
/// </para>
/// <para>
/// Cost, for n segments, e events and locked ranges and c cameras: O(n log n + e log e) time, from one sort
/// of the segments, one of the ranges, a binary search per segment and, under pressure, one sort of the
/// candidates; O(n + e + c) memory: 16 bytes per segment, 12 more per candidate under pressure, and the
/// list of deletions.
/// </para>
/// </summary>
public static class RetentionPlanner
{
    /// <summary>The largest accepted number of days in a policy.</summary>
    public const double MaxDays = 100_000;

    /// <summary>The most <see cref="RetentionAlertKind.SnapshotRowInvalid"/> alerts one plan lists.</summary>
    public const int MaxRowAlerts = 100;

    // A segment's Meta: its fate in the low bits, then the stream, then the camera number, so that
    // comparing Meta before any fate is set compares camera first and stream second.
    private const int Candidate = 0;
    private const int Expired = 1;
    private const int Held = 2;
    private const int FateMask = 3;
    private const int EventBit = 4;
    private const int StreamShift = 3;
    private const int CameraShift = 4;

    private static readonly RetentionSummary EmptySummary = new(0, 0, null, null, [], 0);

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

        var rows = new RowAlerts();
        var heldCameras = new HashSet<string>(StringComparer.Ordinal);
        bool holdAll = CheckEvents(events, rows, heldCameras) | CheckLocks(locked, rows, heldCameras);
        Segment[] sorted = Index(segments, rows, out int count, out string[] cameraIds, out Int128 total);

        long nowTicks = now.UtcTicks;
        var cameraIndex = new Dictionary<string, int>(cameraIds.Length, StringComparer.Ordinal);
        var settings = new Targets[cameraIds.Length];
        bool[] held = new bool[cameraIds.Length];
        for (int i = 0; i < cameraIds.Length; i++)
        {
            cameraIndex.Add(cameraIds[i], i);
            settings[i] = Targets.Of(overrides.GetValueOrDefault(cameraIds[i], policy.Global));
            held[i] = holdAll || heldCameras.Contains(cameraIds[i]);
        }

        Ranges lockedRanges = Ranges.Of(LockedRanges(locked, cameraIndex), cameraIds.Length);
        Ranges eventRanges = Ranges.Of(EventRanges(events, cameraIndex, nowTicks), cameraIds.Length);

        // Rows left out of the array are kept, so they are in both sums already.
        Int128 kept = total;
        Int128 lockedBytes = 0;
        int expiredCount = 0;
        int regularCount = 0;
        int eventCount = 0;
        for (int i = 0; i < count; i++)
        {
            ref Segment segment = ref sorted[i];
            RecordedSegment recorded = segments[segment.Input];
            total += recorded.SizeBytes;
            kept += recorded.SizeBytes;
            if ((segment.Meta & FateMask) == Held)
            {
                continue;
            }

            int camera = segment.Meta >> CameraShift;
            long segmentEnd = AddCapped(segment.Start, recorded.Duration.Ticks);

            // A segment of no length is the instant at its start.
            long end = segmentEnd > segment.Start ? segmentEnd : AddCapped(segment.Start, 1);
            if (lockedRanges.Overlap(camera, segment.Start, end))
            {
                lockedBytes += recorded.SizeBytes;
                segment.Meta |= Held;
                continue;
            }

            if (held[camera])
            {
                segment.Meta |= Held;
                continue;
            }

            Targets targets = settings[camera];
            long target = recorded.Id.Stream == StreamRole.Main ? targets.MainTicks : targets.SubTicks;
            bool isEvent = eventRanges.Overlap(camera, segment.Start, end);
            if (isEvent)
            {
                segment.Meta |= EventBit;
                target = Math.Max(target, targets.EventTicks);
            }

            // Both instants are ticks since year 1, so the difference cannot overflow.
            if (nowTicks - segmentEnd >= target)
            {
                segment.Meta |= Expired;
                expiredCount++;
                kept -= recorded.SizeBytes;
            }
            else if (isEvent)
            {
                eventCount++;
            }
            else
            {
                regularCount++;
            }
        }

        var alerts = new List<RetentionAlert>();
        long limit = policy.SpaceLimitBytes;
        if (snapshot.FilesystemCapacityBytes is { } filesystem && filesystem < limit)
        {
            limit = filesystem;
            alerts.Add(new RetentionAlert(RetentionAlertKind.LimitUnreachable, "storage.space_limit_bytes"));
        }

        if (lockedBytes > limit)
        {
            alerts.Add(new RetentionAlert(RetentionAlertKind.LockedExceedsLimit, "storage.space_limit_bytes")
            {
                LockedBytes = Capped(lockedBytes),
                LimitBytes = limit,
            });
        }

        alerts.AddRange(rows.First());

        double? cutoff = null;
        double? eventCutoff = null;
        int[] regular = [];
        int[] eventFootage = [];
        int regularTaken = 0;
        int eventsTaken = 0;
        if (kept > limit)
        {
            regular = Ordered(segments, sorted, count, regularCount, 0, settings, nowTicks, out double[] keys);
            regularTaken = Take(segments, sorted, regular, limit, ref kept);

            // The keys were negated to sort the largest first.
            cutoff = regularTaken > 0 ? -keys[regularTaken - 1] : 0;
            if (kept > limit)
            {
                // Every regular segment is gone, so regular footage reaches no further back than now.
                cutoff = Math.Min(0, cutoff.Value);
                eventFootage = Ordered(segments, sorted, count, eventCount, EventBit, settings, nowTicks, out double[] ages);
                eventsTaken = Take(segments, sorted, eventFootage, limit, ref kept);
                if (eventsTaken > 0)
                {
                    eventCutoff = -ages[eventsTaken - 1] / TimeSpan.TicksPerDay;
                }
            }
        }

        var deletions = new Deletion[expiredCount + regularTaken + eventsTaken];
        int next = 0;
        for (int i = 0; i < count && next < expiredCount; i++)
        {
            if ((sorted[i].Meta & FateMask) == Expired)
            {
                deletions[next++] = ToDeletion(segments, sorted[i], DeletionReason.Expired);
            }
        }

        for (int i = 0; i < regularTaken; i++)
        {
            deletions[next++] = ToDeletion(segments, sorted[regular[i]], DeletionReason.SpacePressure);
        }

        for (int i = 0; i < eventsTaken; i++)
        {
            deletions[next++] = ToDeletion(segments, sorted[eventFootage[i]], DeletionReason.SpacePressure);
        }

        var summary = new RetentionSummary(
            Capped(total),
            Capped(kept),
            cutoff,
            eventCutoff,
            Reach(cameraIds, overrides, policy.Global, cutoff),
            rows.Count);
        return new RetentionPlan(deletions, alerts, summary);
    }

    private static RetentionPlan Invalid(string field) =>
        new([], [new RetentionAlert(RetentionAlertKind.PolicyInvalid, field)], EmptySummary);

    private static Deletion ToDeletion(IReadOnlyList<RecordedSegment> segments, in Segment segment, DeletionReason reason)
    {
        RecordedSegment recorded = segments[segment.Input];
        return new Deletion(recorded.Id, recorded.SizeBytes, (segment.Meta & EventBit) != 0 ? FootageClass.Event : FootageClass.Regular, reason);
    }

    /// <summary>
    /// The candidates of one class in the order they go under pressure. <paramref name="keys"/> runs
    /// parallel and ascending: for regular footage the negated key on the system-wide scale, for event
    /// footage the negated age in ticks. A run of equal keys is in the order of the tie rule.
    /// </summary>
    private static int[] Ordered(
        IReadOnlyList<RecordedSegment> segments,
        Segment[] sorted,
        int count,
        int size,
        int eventBit,
        Targets[] settings,
        long now,
        out double[] keys)
    {
        int[] items = new int[size];
        keys = new double[size];
        int next = 0;
        for (int i = 0; i < count && next < size; i++)
        {
            Segment segment = sorted[i];
            if ((segment.Meta & (FateMask | EventBit)) != (Candidate | eventBit))
            {
                continue;
            }

            RecordedSegment recorded = segments[segment.Input];
            long end = AddCapped(segment.Start, recorded.Duration.Ticks);
            if (eventBit != 0)
            {
                // The age in ticks, negated. Up to 28 years of age it is below 2^53, where a double is exact.
                keys[next] = -(double)(now - end);
            }
            else
            {
                double ageDays = (double)(now - end) / TimeSpan.TicksPerDay;
                double scale = recorded.Id.Stream == StreamRole.Main ? settings[segment.Meta >> CameraShift].MainScale : 1;
                keys[next] = -(ageDays * scale);
            }

            items[next++] = i;
        }

        Array.Sort(keys, items);

        // The segments are ordered by camera, stream and start, so within equal starts the index settles the rest of the tie.
        Comparison<int> tie = (x, y) => sorted[x].Start != sorted[y].Start ? sorted[x].Start.CompareTo(sorted[y].Start) : x.CompareTo(y);
        for (int from = 0; from < size;)
        {
            int to = from + 1;
            while (to < size && keys[to] == keys[from])
            {
                to++;
            }

            if (to - from > 1)
            {
                items.AsSpan(from, to - from).Sort(tie);
            }

            from = to;
        }

        return items;
    }

    /// <summary>How many of the ordered candidates must go: it stops at the first that brings the kept bytes to the limit.</summary>
    private static int Take(IReadOnlyList<RecordedSegment> segments, Segment[] sorted, int[] ordered, long limit, ref Int128 kept)
    {
        int taken = 0;
        while (taken < ordered.Length && kept > limit)
        {
            kept -= segments[sorted[ordered[taken++]].Input].SizeBytes;
        }

        return taken;
    }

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

    /// <summary>Reports the bad event rows and the cameras they hold back. True when one names no camera.</summary>
    private static bool CheckEvents(IReadOnlyList<RecordedEvent> events, RowAlerts rows, HashSet<string> heldCameras)
    {
        bool holdAll = false;
        for (int i = 0; i < events.Count; i++)
        {
            RecordedEvent e = events[i];
            string? field = e.CameraId is null ? "events.camera_id"
                : e.EndUtc is { } end && end.UtcTicks < e.StartUtc.UtcTicks ? "events.end"
                : e.PreRoll < TimeSpan.Zero ? "events.pre_roll"
                : e.PostRoll < TimeSpan.Zero ? "events.post_roll"
                : null;
            if (field is not null)
            {
                holdAll |= Hold(field, e.CameraId, rows, heldCameras);
            }
        }

        return holdAll;
    }

    private static bool CheckLocks(IReadOnlyList<LockedRange> locked, RowAlerts rows, HashSet<string> heldCameras)
    {
        bool holdAll = false;
        for (int i = 0; i < locked.Count; i++)
        {
            LockedRange range = locked[i];
            string? field = range.CameraId is null ? "locked.camera_id"
                : range.EndUtc.UtcTicks < range.StartUtc.UtcTicks ? "locked.end"
                : null;
            if (field is not null)
            {
                holdAll |= Hold(field, range.CameraId, rows, heldCameras);
            }
        }

        return holdAll;
    }

    private static bool Hold(string field, string? cameraId, RowAlerts rows, HashSet<string> heldCameras)
    {
        rows.Add(new RetentionAlert(RetentionAlertKind.SnapshotRowInvalid, field) { CameraId = cameraId });
        if (cameraId is null)
        {
            return true;
        }

        heldCameras.Add(cameraId);
        return false;
    }

    private static bool IsValid(in RecordedEvent e) =>
        e.CameraId is not null && !(e.EndUtc is { } end && end.UtcTicks < e.StartUtc.UtcTicks) && e.PreRoll >= TimeSpan.Zero && e.PostRoll >= TimeSpan.Zero;

    /// <summary>
    /// Puts the well-formed segments in the planner's own order: camera id, main before sub, start.
    /// Camera numbers follow the ordinal order of the ids, so nothing depends on the order of the input.
    /// A malformed row is reported and left out; rows that share an id are reported, kept in and marked as held.
    /// <paramref name="leftOutBytes"/> is the size, zero or more, of the rows left out.
    /// </summary>
    private static Segment[] Index(
        IReadOnlyList<RecordedSegment> segments,
        RowAlerts rows,
        out int count,
        out string[] cameraIds,
        out Int128 leftOutBytes)
    {
        var sorted = new Segment[segments.Count];
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        leftOutBytes = 0;
        count = 0;
        for (int i = 0; i < sorted.Length; i++)
        {
            RecordedSegment recorded = segments[i];
            string? field = recorded.Id.CameraId is null ? "segments.camera_id"
                : recorded.Id.Stream is not (StreamRole.Main or StreamRole.Sub) ? "segments.stream"
                : recorded.Duration < TimeSpan.Zero ? "segments.duration"
                : recorded.SizeBytes < 0 ? "segments.size_bytes"
                : null;
            if (field is not null)
            {
                rows.Add(RowAlert(field, recorded.Id));
                leftOutBytes += Math.Max(0, recorded.SizeBytes);
                continue;
            }

            string cameraId = recorded.Id.CameraId!;
            if (!seen.TryGetValue(cameraId, out int camera))
            {
                camera = seen.Count;
                seen.Add(cameraId, camera);
            }

            sorted[count++] = new Segment
            {
                Start = recorded.Id.StartUtc.UtcTicks,
                Input = i,
                Meta = (camera << CameraShift) | ((int)recorded.Id.Stream << StreamShift),
            };
        }

        cameraIds = [.. seen.Keys];
        Array.Sort(cameraIds, StringComparer.Ordinal);
        int[] ordinal = new int[cameraIds.Length];
        for (int i = 0; i < cameraIds.Length; i++)
        {
            ordinal[seen[cameraIds[i]]] = i;
        }

        Span<Segment> valid = sorted.AsSpan(0, count);
        for (int i = 0; i < valid.Length; i++)
        {
            valid[i].Meta = (ordinal[valid[i].Meta >> CameraShift] << CameraShift) | (valid[i].Meta & ((1 << CameraShift) - 1));
        }

        valid.Sort(static (x, y) => x.Meta != y.Meta ? x.Meta.CompareTo(y.Meta) : x.Start.CompareTo(y.Start));

        // Counting a segment twice would overstate what is stored, and choosing one of the rows would
        // depend on the order of the list. So neither is planned, and both count as kept.
        for (int i = 1; i < valid.Length; i++)
        {
            if (valid[i].Meta >> StreamShift == valid[i - 1].Meta >> StreamShift && valid[i].Start == valid[i - 1].Start)
            {
                if ((valid[i - 1].Meta & FateMask) != Held)
                {
                    valid[i - 1].Meta |= Held;
                    rows.Add(RowAlert("segments.id", segments[valid[i - 1].Input].Id));
                }

                valid[i].Meta |= Held;
                rows.Add(RowAlert("segments.id", segments[valid[i].Input].Id));
            }
        }

        return sorted;
    }

    private static RetentionAlert RowAlert(string field, SegmentId id) =>
        new(RetentionAlertKind.SnapshotRowInvalid, field) { CameraId = id.CameraId, Segment = id };

    private static List<Range> LockedRanges(IReadOnlyList<LockedRange> locked, Dictionary<string, int> cameraIndex)
    {
        var ranges = new List<Range>();
        for (int i = 0; i < locked.Count; i++)
        {
            LockedRange range = locked[i];
            if (range.CameraId is not null
                && range.EndUtc.UtcTicks >= range.StartUtc.UtcTicks
                && cameraIndex.TryGetValue(range.CameraId, out int camera))
            {
                ranges.Add(new Range(camera, range.StartUtc.UtcTicks, range.EndUtc.UtcTicks));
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
            if (!e.Counted || !IsValid(e) || !cameraIndex.TryGetValue(e.CameraId, out int camera))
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

    /// <summary>Sixteen bytes per segment; the end and the size are read from the input row when needed.</summary>
    private struct Segment
    {
        public long Start;
        public int Input;
        public int Meta;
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

    /// <summary>
    /// The invalid rows of a snapshot: all are counted, and the first <see cref="MaxRowAlerts"/> in a fixed
    /// order (field, camera id, stream, start) are kept, whatever order they arrive in.
    /// </summary>
    private sealed class RowAlerts
    {
        private readonly List<RetentionAlert> _alerts = [];

        public int Count { get; private set; }

        public void Add(RetentionAlert alert)
        {
            Count++;
            _alerts.Add(alert);
            if (_alerts.Count >= 16 * MaxRowAlerts)
            {
                First();
            }
        }

        public List<RetentionAlert> First()
        {
            _alerts.Sort(Compare);
            if (_alerts.Count > MaxRowAlerts)
            {
                _alerts.RemoveRange(MaxRowAlerts, _alerts.Count - MaxRowAlerts);
            }

            return _alerts;
        }

        private static int Compare(RetentionAlert x, RetentionAlert y)
        {
            int byField = string.CompareOrdinal(x.Field, y.Field);
            if (byField != 0)
            {
                return byField;
            }

            int byCamera = string.CompareOrdinal(x.CameraId, y.CameraId);
            if (byCamera != 0)
            {
                return byCamera;
            }

            int byStream = ((int?)x.Segment?.Stream ?? -1).CompareTo((int?)y.Segment?.Stream ?? -1);
            return byStream != 0
                ? byStream
                : (x.Segment?.StartUtc.UtcTicks ?? -1).CompareTo(y.Segment?.StartUtc.UtcTicks ?? -1);
        }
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
