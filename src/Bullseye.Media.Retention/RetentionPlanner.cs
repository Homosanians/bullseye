using System.Numerics;
using Bullseye.Media.Domain;

namespace Bullseye.Media.Retention;

/// <summary>
/// Decides which segments to delete. It is a pure function of its three arguments: it reads no clock
/// and no disk, and it deletes nothing itself. An executor carries the plan out.
/// <para>
/// Classes. A segment covers [start, start + duration); one of no length counts as the instant at its start.
/// It is <b>locked</b> when it overlaps a locked range of its camera, and locked footage is never in a plan.
/// Otherwise it is <b>event</b> footage when it overlaps the protected range of a counted event of its camera,
/// by any amount and as a whole, and its camera's event footage mode protects it (<see cref="EventFootageRules"/>,
/// off protects nothing; days while younger than its stream's days; share within its stream's cap).
/// Everything else is <b>regular</b>, event footage that is not protected included.
/// </para>
/// <para>
/// Boundaries. A locked range [start, end] and an event's protected range [start − pre-roll, end + post-roll]
/// are closed: both their first and their last instant belong to them. A segment's end does not belong to
/// the segment. So a range whose last instant is a segment's first instant overlaps that segment, and a
/// range that begins exactly where a segment ends does not. An event still in progress has no upper end:
/// it covers everything from its start minus pre-roll on, also a segment stamped after "now".
/// </para>
/// <para>
/// Expiry. Age runs from the segment's end, and a segment whose age is exactly its target is expired.
/// The target of regular footage is its regular cell: under the days strategy <c>total_days</c> for the sub
/// stream, and for the main stream <c>high_quality_days</c> when <c>tiered</c>, else <c>total_days</c>; under
/// the space strategy <c>max_days</c>, or no age when it is unset. The stream's regular cap
/// (<c>cap_regular_hq</c>, <c>cap_regular_lq</c>) shortens it, under both strategies. The target of covered
/// event footage is the longer of its regular cell and its event cell: under the days strategy its stream's
/// event days in days mode (<c>event_hq_days</c>, <c>event_lq_days</c>) or its regular days with no regular cap
/// in share mode, and <c>max_days</c> under the space strategy, shortened by its stream's event cap (<c>cap_event_hq</c>, <c>cap_event_lq</c>). So an event never
/// goes before the regular footage of its stream, a regular cap never cuts event footage, and <c>max_days</c>
/// bounds every cell (<see cref="EventFootageRules.RegularTarget"/>, <see cref="EventFootageRules.Target"/>).
/// With every cap unset the targets are those of before the caps. Days become ticks by rounding.
/// A camera in Events only (<see cref="CameraRetention.EventsOnlyHold"/>) cuts footage that no counted event's
/// range overlaps, and that starts at or after it became Events only, at the hold window, under both strategies,
/// when that comes before its target.
/// </para>
/// <para>
/// Space pressure. The effective limit is the smaller of the configured limit and the filesystem figure.
/// While what is left after expiry is over it, regular segments go in the order of one system-wide scale:
/// a segment's key is its age, multiplied by <c>total_days / high_quality_days</c> for the main stream of
/// a tiered camera. The largest key goes first. This is "oldest first across all cameras" with both
/// windows of a tiered camera shrinking by the same fraction, and it knows no per-camera share.
/// The planner stops at the first deletion that brings the kept bytes to the limit or below. The key of
/// the last segment taken is the cutoff age A: no regular segment with a smaller key is deleted. Only when
/// no regular segment is left does event footage go, oldest first across cameras, and that raises
/// <see cref="RetentionAlertKind.EventTargetNotMet"/>. In share mode a stream's cap is its share of what the
/// stream keeps, and the oldest protected event footage beyond it is regular footage.
/// </para>
/// <para>
/// Ties. Keys are compared exactly, as fractions of whole ticks, so rounding never decides an order.
/// Segments with the same key (for event footage: the same end) go in a fixed order: the earlier start
/// first, then the lower camera id (ordinal), then main before sub. These three are the segment's id, so
/// the order is total and the plan never depends on the order of the input. Because the planner stops at
/// the first deletion that is enough, some segments of a tie at the cutoff may stay.
/// </para>
/// <para>
/// The limit is hard. When locked footage alone is over it, the limit cannot be met, but pressure does not
/// stop: everything else that may go is deleted, regular first, down to nothing if need be, and
/// <see cref="RetentionAlertKind.LockedExceedsLimit"/> gives the locked bytes and the limit. Whenever what
/// is kept is still over the limit, for this or any other reason, <see cref="RetentionAlertKind.LimitNotMet"/>
/// says by how much and how many bytes could not be planned.
/// </para>
/// <para>
/// Bad input, in three kinds.
/// A policy value that makes no sense, a missing policy, snapshot or list: the plan is empty and
/// <see cref="RetentionAlertKind.PolicyInvalid"/> names the field.
/// A segment row that makes no sense (no camera, unknown stream, negative duration, negative size): the row
/// is never planned for deletion, and neither is any other row with the same id, well-formed or not. Two
/// well-formed rows with the same id are treated the same way. The rows of one id count as kept once, at
/// the largest size any of them gives, zero or more, and as locked when a lock overlaps any of them that
/// has a length. Everything else is planned as usual.
/// A lock row, or an event row that counts, that makes no sense (end before start, negative pre-roll or
/// post-roll, no camera): what it protects cannot be known, so nothing of its camera is deleted in this
/// plan, expired or not; the other cameras are planned as usual and carry the pressure. Such a row that
/// names no camera holds back every camera. An event row that does not count protects nothing, so when it
/// makes no sense it is reported and ignored. All of these raise <see cref="RetentionAlertKind.SnapshotRowInvalid"/>.
/// An event or lock on a camera that has no stored segments is not an error.
/// A filesystem figure of zero or less is treated as absent and reported. The planner does not throw.
/// </para>
/// <para>
/// Cost, for n segments, e events and locked ranges and c cameras: O(n log n + e log e) time, from one sort
/// of the segments, one of the ranges, a binary search per segment and, under pressure, one sort of the
/// candidates; O(n + e + c) memory: 16 bytes per segment, 12 more per candidate under pressure, and the
/// list of deletions.
/// </para>
/// </summary>
public static partial class RetentionPlanner
{
    /// <summary>The largest accepted number of days in a policy.</summary>
    public const double MaxDays = RetentionLimits.MaxDays;

    /// <summary>The most <see cref="RetentionAlertKind.SnapshotRowInvalid"/> alerts one plan lists.</summary>
    public const int MaxRowAlerts = 100;

    // A segment's Meta: its fate in the low bits, then the event bit, the stream, and the camera number.
    private const int Candidate = 0;
    private const int Expired = 1;
    private const int Held = 2;
    private const int Malformed = 3;
    private const int FateMask = 3;
    private const int EventBit = 4;
    private const int StreamShift = 3;
    private const int CameraShift = 4;

    /// <summary>Keys closer than this, relative to their size, are compared exactly. Far above the error of a double.</summary>
    private const double NearlyEqual = 1e-12;

    private const string LimitField = "storage.space_limit_bytes";

    private static readonly RetentionSummary EmptySummary = new(0, 0, null, null, [], 0, 0);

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

        if (InvalidPolicyField(policy, out Dictionary<string, CameraRetention> overrides) is { } policyField)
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
        bool spaceStrategy = policy.Strategy == RetentionStrategy.Space;
        var cameraIndex = new Dictionary<string, int>(cameraIds.Length, StringComparer.Ordinal);
        var settings = new Targets[cameraIds.Length];
        var retentions = new CameraRetention[cameraIds.Length];
        CameraRetention unconfigured = EventFootageRules.Unconfigured(policy.Global);
        bool[] held = new bool[cameraIds.Length];
        var stats = new StreamStats[spaceStrategy ? cameraIds.Length * 2 : 0];
        for (int i = 0; i < cameraIds.Length; i++)
        {
            cameraIndex.Add(cameraIds[i], i);
            retentions[i] = overrides.TryGetValue(cameraIds[i], out CameraRetention? own) ? own : unconfigured;
            settings[i] = Targets.Of(retentions[i], policy.Strategy);
            held[i] = holdAll || heldCameras.Contains(cameraIds[i]);
            if (spaceStrategy)
            {
                long from = SpaceBudgets.WindowStart(retentions[i], now).UtcTicks;
                stats[i * 2].WindowFrom = from;
                stats[(i * 2) + 1].WindowFrom = from;
            }
        }

        // Under the days strategy a share of the space needs what each stream keeps, to cap its protected event footage by.
        bool daysShare = !spaceStrategy && retentions.Any(camera => camera.EventMode == EventFootageMode.Share);
        Int128[] keptByStream = daysShare ? new Int128[cameraIds.Length * 2] : [];

        // Under the space strategy the snapshot may be a window of the footage: what is outside it is kept and counts.
        long outside = spaceStrategy && snapshot.Streams is not null ? Math.Max(0, snapshot.OutsideBytes) : 0;
        total += outside;

        Ranges lockedRanges = Ranges.Of(LockedRanges(locked, cameraIndex), cameraIds.Length);
        Ranges eventRanges = Ranges.Of(EventRanges(events, cameraIndex), cameraIds.Length);

        // The rows left out of the array are kept and cannot be planned, so they are in these sums already.
        Int128 kept = total;
        Int128 unplannable = total;
        Int128 lockedBytes = 0;
        int expiredCount = 0;
        int regularCount = 0;
        int eventCount = 0;
        for (int i = 0; i < count;)
        {
            int runEnd = i + 1;
            while (runEnd < count && sorted[runEnd].Meta >> StreamShift == sorted[i].Meta >> StreamShift && sorted[runEnd].Start == sorted[i].Start)
            {
                runEnd++;
            }

            ref Segment segment = ref sorted[i];
            int camera = segment.Meta >> CameraShift;
            if (runEnd - i > 1 || (segment.Meta & FateMask) == Malformed)
            {
                // One id with a malformed row, or with several rows: none is planned, and the id counts once.
                long bytes = HoldRows(segments, sorted.AsSpan(i, runEnd - i), camera, lockedRanges, rows, out bool isLocked);
                total += bytes;
                kept += bytes;
                unplannable += bytes;
                lockedBytes += isLocked ? bytes : 0;
                if (spaceStrategy)
                {
                    stats[segment.Meta >> StreamShift].Used += bytes;
                }

                i = runEnd;
                continue;
            }

            i = runEnd;
            RecordedSegment recorded = segments[segment.Input];
            total += recorded.SizeBytes;
            kept += recorded.SizeBytes;
            long segmentEnd = AddCapped(segment.Start, recorded.Duration.Ticks);
            if (spaceStrategy)
            {
                stats[segment.Meta >> StreamShift].Observe(segment.Start, segmentEnd, recorded.SizeBytes);
            }

            long end = ExclusiveEnd(segment.Start, segmentEnd);
            if (lockedRanges.Overlap(camera, segment.Start, end))
            {
                lockedBytes += recorded.SizeBytes;
                unplannable += recorded.SizeBytes;
                segment.Meta |= Held;
                continue;
            }

            if (held[camera])
            {
                unplannable += recorded.SizeBytes;
                segment.Meta |= Held;
                continue;
            }

            Targets targets = settings[camera];
            StreamRole role = recorded.Id.Stream;
            long target = role == StreamRole.Main ? targets.MainTicks : targets.SubTicks;

            // Both instants are ticks since year 1, so the difference cannot overflow.
            long age = nowTicks - segmentEnd;

            // Event footage the mode covers: protected while its days or its share hold; otherwise regular footage.
            // Footage no event overlaps is cut at the hold window when the camera records Events only.
            bool overlapsEvent = eventRanges.Overlap(camera, segment.Start, end);
            bool covered = overlapsEvent && EventFootageRules.Covers(retentions[camera], role);
            bool isEvent = false;
            if (!overlapsEvent)
            {
                target = EventFootageRules.Held(retentions[camera], target, segment.Start);
            }
            else if (covered)
            {
                target = EventFootageRules.Target(retentions[camera], role, target, policy.Strategy);
                isEvent = EventFootageRules.Protects(retentions[camera], role, age);
            }

            if (age >= target)
            {
                // It aged out by the event target: it goes as event footage, which the bit says only for the deletion's class.
                segment.Meta |= Expired | (covered ? EventBit : 0);
                expiredCount++;
                kept -= recorded.SizeBytes;
                if (spaceStrategy)
                {
                    stats[segment.Meta >> StreamShift].Expired += recorded.SizeBytes;
                }
            }
            else
            {
                if (isEvent)
                {
                    segment.Meta |= EventBit;
                    eventCount++;
                }
                else
                {
                    regularCount++;
                }

                if (daysShare)
                {
                    keptByStream[segment.Meta >> StreamShift] += recorded.SizeBytes;
                }
            }
        }

        if (daysShare)
        {
            // The oldest protected event footage beyond its stream's share counts as regular footage.
            int demoted = CapDaysShare(segments, sorted, count, retentions, keptByStream, snapshot.Streams, cameraIds);
            eventCount -= demoted;
            regularCount += demoted;
        }

        var alerts = new List<RetentionAlert>();
        long limit = policy.SpaceLimitBytes;
        if (snapshot.FilesystemCapacityBytes is { } filesystem)
        {
            if (filesystem <= 0)
            {
                // No filesystem holds zero bytes or less: the figure is wrong, so the configured limit stands alone.
                alerts.Add(new RetentionAlert(RetentionAlertKind.FilesystemFigureInvalid, "filesystem_capacity_bytes"));
            }
            else if (filesystem < limit)
            {
                limit = filesystem;
                alerts.Add(new RetentionAlert(RetentionAlertKind.LimitUnreachable, LimitField));
            }
        }

        if (lockedBytes > limit)
        {
            alerts.Add(new RetentionAlert(RetentionAlertKind.LockedExceedsLimit, LimitField)
            {
                LockedBytes = Capped(lockedBytes),
                LimitBytes = limit,
            });
        }

        double? cutoff = null;
        double? eventCutoff = null;
        int[] regular = [];
        int[] eventFootage = [];
        int regularTaken = 0;
        int eventsTaken = 0;
        SpaceOutcome? spaceOutcome = null;
        if (spaceStrategy)
        {
            spaceOutcome = PlanSpace(new SpaceInput(segments, sorted, count, cameraIds, stats, snapshot.Streams, policy, limit, nowTicks), ref kept);
        }
        else if (kept > limit)
        {
            var order = new PressureOrder(segments, sorted, settings, nowTicks);
            regular = order.Of(count, regularCount, 0);
            regularTaken = Take(segments, sorted, regular, limit, ref kept);
            if (regularTaken > 0)
            {
                // Never negative: footage stamped after now has no reach.
                cutoff = Math.Max(0, order.KeyDays(regular[regularTaken - 1]));
            }

            if (kept > limit)
            {
                eventFootage = order.Of(count, eventCount, EventBit);
                eventsTaken = Take(segments, sorted, eventFootage, limit, ref kept);
                if (eventsTaken > 0)
                {
                    eventCutoff = Math.Max(0, order.KeyDays(eventFootage[eventsTaken - 1]));
                }

                if (regularTaken + eventsTaken > 0)
                {
                    // No regular segment that may go is left, so regular footage reaches no further back than now.
                    cutoff = 0;
                }
            }
        }

        if (spaceOutcome is not null)
        {
            alerts.AddRange(spaceOutcome.Alerts);
        }
        else if (eventsTaken > 0)
        {
            // Protected event footage went for space: nothing else that may go was left.
            alerts.AddRange(TargetAlerts(segments, sorted, cameraIds, policy, nowTicks, eventFootage.AsSpan(0, eventsTaken).ToArray()));
        }

        if (kept > limit)
        {
            alerts.Add(new RetentionAlert(RetentionAlertKind.LimitNotMet, LimitField)
            {
                LimitBytes = limit,
                OverLimitBytes = Capped(kept - limit),
                UnplannableBytes = Capped(unplannable),
            });
        }

        alerts.AddRange(rows.First());

        var deletions = new Deletion[expiredCount + regularTaken + eventsTaken + (spaceOutcome?.Taken.Count ?? 0)];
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

        if (spaceOutcome is not null)
        {
            foreach ((int index, DeletionReason reason) in spaceOutcome.Taken)
            {
                deletions[next++] = ToDeletion(segments, sorted[index], reason);
            }
        }

        var summary = new RetentionSummary(
            Capped(total),
            Capped(kept),
            cutoff,
            eventCutoff,
            Reach(cameraIds, overrides, policy.Global, cutoff),
            rows.Count,
            limit)
        {
            Streams = spaceOutcome?.Streams ?? [],
            LockedBytes = Capped(lockedBytes),
        };
        return new RetentionPlan(deletions, alerts, summary);
    }

    /// <summary>
    /// The segments a lock covers, each once, by the rule the plan keeps them by: [start, end) of a segment shares an instant with
    /// a closed range of its camera. Ranges that are not ranges, and rows of no size, lock nothing.
    /// </summary>
    public static IReadOnlyList<RecordedSegment> LockedSegments(IReadOnlyList<RecordedSegment> segments, IReadOnlyList<LockedRange> locked)
    {
        ArgumentNullException.ThrowIfNull(segments);
        ArgumentNullException.ThrowIfNull(locked);
        (Dictionary<string, int> cameraIndex, Ranges ranges) = LockIndex(locked);
        var seen = new HashSet<SegmentId>();
        var found = new List<RecordedSegment>();
        for (int i = 0; i < segments.Count; i++)
        {
            RecordedSegment segment = segments[i];
            if (segment.SizeBytes > 0 && segment.Id.CameraId is { } camera && cameraIndex.TryGetValue(camera, out int index) && Locks(ranges, index, segment) && seen.Add(segment.Id))
            {
                found.Add(segment);
            }
        }

        return found;
    }

    /// <summary>The bytes of <see cref="LockedSegments"/>.</summary>
    public static long LockedBytes(IReadOnlyList<RecordedSegment> segments, IReadOnlyList<LockedRange> locked) =>
        Capped(LockedSegments(segments, locked).Aggregate(Int128.Zero, (sum, segment) => sum + segment.SizeBytes));

    /// <summary>
    /// The locked segments only the locks keep: those the plan of the same snapshot and policy without its locks
    /// deletes, by regular and event retention alike. It is a report: the plan made with the locks is made apart and decides what
    /// goes. A lock row that is not valid stays in, so a camera it holds back keeps its footage for that and not for its cases.
    /// Empty with no locks, and for a snapshot or policy the plan refuses.
    /// </summary>
    public static IReadOnlyList<RecordedSegment> KeptOnlyByLocks(RetentionSnapshot snapshot, RetentionPolicy policy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(policy);
        if (snapshot.Locked is not { Count: > 0 } locked || snapshot.Segments is not { } segments)
        {
            return [];
        }

        LockedRange[] invalid = [.. locked.Where(range => range.CameraId is null || range.EndUtc.UtcTicks < range.StartUtc.UtcTicks)];
        RetentionPlan free = Plan(snapshot with { Locked = invalid }, policy, now);
        if (free.Deletions.Count == 0)
        {
            return [];
        }

        HashSet<SegmentId> deleted = [.. free.Deletions.Select(deletion => deletion.Segment)];
        return [.. LockedSegments(segments, locked).Where(segment => deleted.Contains(segment.Id))];
    }

    /// <summary>
    /// The segments that are event footage to the camera's event mode: a counted event's range touches them and the
    /// mode keeps the stream's event footage. What space takes of them goes as event footage, apart from the regular.
    /// </summary>
    public static IReadOnlySet<SegmentId> EventFootage(IReadOnlyList<RecordedSegment> segments, IReadOnlyList<RecordedEvent> events, RetentionPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(segments);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(policy);
        var cameraIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (RecordedEvent e in events)
        {
            if (e.CameraId is { } camera)
            {
                cameraIndex.TryAdd(camera, cameraIndex.Count);
            }
        }

        Ranges ranges = Ranges.Of(EventRanges(events, cameraIndex), cameraIndex.Count);
        var found = new HashSet<SegmentId>();
        foreach (RecordedSegment segment in segments)
        {
            if (segment.Id.CameraId is { } camera
                && cameraIndex.TryGetValue(camera, out int index)
                && EventFootageRules.Covers(policy.Cameras.GetValueOrDefault(camera, policy.Global), segment.Id.Stream)
                && Locks(ranges, index, segment))
            {
                found.Add(segment.Id);
            }
        }

        return found;
    }

    /// <summary>The bytes of <see cref="KeptOnlyByLocks"/>.</summary>
    public static long CasesOnlyBytes(RetentionSnapshot snapshot, RetentionPolicy policy, DateTimeOffset now) =>
        Capped(KeptOnlyByLocks(snapshot, policy, now).Aggregate(Int128.Zero, (sum, segment) => sum + segment.SizeBytes));

    private static (Dictionary<string, int> CameraIndex, Ranges Ranges) LockIndex(IReadOnlyList<LockedRange> locked)
    {
        var cameraIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (LockedRange range in locked)
        {
            if (range.CameraId is { } camera)
            {
                cameraIndex.TryAdd(camera, cameraIndex.Count);
            }
        }

        return (cameraIndex, Ranges.Of(LockedRanges(locked, cameraIndex), cameraIndex.Count));
    }

    private static bool Locks(Ranges ranges, int camera, RecordedSegment segment)
    {
        long start = segment.Id.StartUtc.UtcTicks;
        long end = segment.Duration.Ticks >= 0 ? AddCapped(start, segment.Duration.Ticks) : start;
        return ranges.Overlap(camera, start, ExclusiveEnd(start, end));
    }

    /// <summary>
    /// Under the days strategy, for every stream whose camera keeps a share of the space: turns the oldest protected event footage beyond
    /// the stream's cap into regular footage. A stream's space is what it keeps, or the stream's figure when the snapshot is a window; the
    /// event footage it holds is what the window shows, or the figure's when that is more. Returns how many segments were turned.
    /// </summary>
    private static int CapDaysShare(
        IReadOnlyList<RecordedSegment> segments,
        Segment[] sorted,
        int count,
        CameraRetention[] retentions,
        Int128[] keptByStream,
        IReadOnlyList<StreamFigure>? given,
        string[] cameraIds)
    {
        long[] space = [.. keptByStream.Select(Capped)];
        long[] measured = new long[keptByStream.Length];
        if (given is not null)
        {
            var cameraNumber = new Dictionary<string, int>(cameraIds.Length, StringComparer.Ordinal);
            for (int i = 0; i < cameraIds.Length; i++)
            {
                cameraNumber[cameraIds[i]] = i;
            }

            foreach (StreamFigure figure in given)
            {
                if (figure.CameraId is not null && cameraNumber.TryGetValue(figure.CameraId, out int camera))
                {
                    int key = (camera * 2) + (int)figure.Stream;
                    space[key] = Math.Max(space[key], figure.UsedBytes);
                    measured[key] = Math.Max(0, figure.EventBytes ?? 0);
                }
            }
        }

        int demoted = 0;
        for (int from = 0; from < count;)
        {
            int key = sorted[from].Meta >> StreamShift;
            int to = from + 1;
            while (to < count && sorted[to].Meta >> StreamShift == key)
            {
                to++;
            }

            CameraRetention camera = retentions[key / 2];
            if (camera.EventMode == EventFootageMode.Share)
            {
                (long mainCap, long subCap) = EventFootageRules.ShareCaps(camera, space[key & ~1], space[key | 1]);
                long cap = (key & 1) == (int)StreamRole.Main ? mainCap : subCap;
                Int128 held = 0;
                for (int i = from; i < to; i++)
                {
                    held += IsProtected(sorted[i]) ? segments[sorted[i].Input].SizeBytes : 0;
                }

                held = Int128.Max(held, measured[key]);
                for (int i = from; i < to && held > cap; i++)
                {
                    if (IsProtected(sorted[i]))
                    {
                        sorted[i].Meta &= ~EventBit;
                        held -= segments[sorted[i].Input].SizeBytes;
                        demoted++;
                    }
                }
            }

            from = to;
        }

        return demoted;

        static bool IsProtected(in Segment segment) => (segment.Meta & FateMask) == Candidate && (segment.Meta & EventBit) != 0;
    }

    /// <summary>
    /// One <see cref="RetentionAlertKind.EventTargetNotMet"/> for every camera and stream whose protected event footage is among
    /// <paramref name="taken"/> (indices into <paramref name="sorted"/>), with how far back the stream's event footage still reaches: the
    /// age of the newest such segment that goes. Ordered by camera id, main before sub.
    /// </summary>
    private static List<RetentionAlert> TargetAlerts(
        IReadOnlyList<RecordedSegment> segments,
        Segment[] sorted,
        string[] cameraIds,
        RetentionPolicy policy,
        long now,
        IEnumerable<int> taken)
    {
        var reach = new SortedDictionary<(string Camera, StreamRole Stream), long>(Comparer<(string Camera, StreamRole Stream)>.Create(
            (x, y) => string.CompareOrdinal(x.Camera, y.Camera) is var byCamera and not 0 ? byCamera : x.Stream.CompareTo(y.Stream)));
        foreach (int index in taken)
        {
            RecordedSegment recorded = segments[sorted[index].Input];
            (string, StreamRole) stream = (cameraIds[sorted[index].Meta >> CameraShift], recorded.Id.Stream);
            long age = now - AddCapped(sorted[index].Start, recorded.Duration.Ticks);
            reach[stream] = reach.TryGetValue(stream, out long before) ? Math.Min(before, age) : age;
        }

        var alerts = new List<RetentionAlert>(reach.Count);
        foreach (((string camera, StreamRole stream), long age) in reach)
        {
            CameraRetention settings = policy.Cameras.TryGetValue(camera, out CameraRetention? own) ? own : policy.Global;
            bool days = settings.EventMode == EventFootageMode.Days;
            bool main = stream == StreamRole.Main;
            double eventDays = main ? settings.EventHighQualityDays : settings.EventLowQualityDays;

            // Days protects event footage within its event cell: the event days, or the event cap when that is shorter, and then the
            // alert asks for the cap and names it, the setting to change.
            bool capped = days && (main ? settings.EventHighQualityCap : settings.EventLowQualityCap) is { } cap && cap.Ticks < EventFootageRules.Ticks(eventDays);
            string field = !days ? "retention.event_space_percent"
                : capped ? (main ? "retention.cap_event_hq" : "retention.cap_event_lq")
                : main ? "retention.event_hq_days" : "retention.event_lq_days";
            alerts.Add(new RetentionAlert(RetentionAlertKind.EventTargetNotMet, field)
            {
                CameraId = camera,
                Stream = stream,
                MinimumDays = !days ? null : capped ? (main ? settings.EventHighQualityCap : settings.EventLowQualityCap)!.Value.TotalDays : eventDays,
                EventReachDays = Math.Max(0, (double)age / TimeSpan.TicksPerDay),
            });
        }

        return alerts;
    }

    private static RetentionPlan Invalid(string field) =>
        new([], [new RetentionAlert(RetentionAlertKind.PolicyInvalid, field)], EmptySummary);

    private static Deletion ToDeletion(IReadOnlyList<RecordedSegment> segments, in Segment segment, DeletionReason reason)
    {
        RecordedSegment recorded = segments[segment.Input];
        return new Deletion(recorded.Id, recorded.SizeBytes, (segment.Meta & EventBit) != 0 ? FootageClass.Event : FootageClass.Regular, reason);
    }

    /// <summary>A segment of no length is the instant at its start.</summary>
    private static long ExclusiveEnd(long start, long end) => end > start ? end : AddCapped(start, 1);

    /// <summary>
    /// Marks the rows of one bad id as held and reports those that are well-formed themselves (the malformed
    /// ones were reported when they were read). Returns what the id counts for: the largest size any row
    /// gives, zero or more. It is locked when a lock overlaps any row that has a length.
    /// </summary>
    private static long HoldRows(
        IReadOnlyList<RecordedSegment> segments,
        Span<Segment> run,
        int camera,
        Ranges lockedRanges,
        RowAlerts rows,
        out bool isLocked)
    {
        long bytes = 0;
        isLocked = false;
        for (int i = 0; i < run.Length; i++)
        {
            RecordedSegment recorded = segments[run[i].Input];
            bytes = Math.Max(bytes, recorded.SizeBytes);
            if ((run[i].Meta & FateMask) != Malformed)
            {
                rows.Add(RowAlert("segments.id", recorded.Id));
            }

            if (recorded.Duration >= TimeSpan.Zero)
            {
                long end = ExclusiveEnd(run[i].Start, AddCapped(run[i].Start, recorded.Duration.Ticks));
                isLocked |= lockedRanges.Overlap(camera, run[i].Start, end);
            }

            run[i].Meta = (run[i].Meta & ~FateMask) | Held;
        }

        return bytes;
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
    private static string? InvalidPolicyField(RetentionPolicy policy, out Dictionary<string, CameraRetention> overrides)
    {
        overrides = new Dictionary<string, CameraRetention>(StringComparer.Ordinal);
        if (policy.SpaceLimitBytes <= 0)
        {
            return LimitField;
        }

        if (policy.Global is not { } global)
        {
            return "retention";
        }

        if (InvalidCameraField(global, policy.Strategy) is { } globalField)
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

            if (InvalidCameraField(camera, policy.Strategy) is { } field)
            {
                return $"cameras[{id}].{field}";
            }
        }

        return null;
    }

    private static string? InvalidCameraField(CameraRetention camera, RetentionStrategy strategy)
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

        if (InvalidEventField(camera) is { } eventField)
        {
            return eventField;
        }

        if (camera.EventsOnlyHold is { } hold && hold < TimeSpan.Zero)
        {
            return "events.hold_window";
        }

        // Read under both strategies, so checked under both.
        if (InvalidCapField(camera) is { } capField)
        {
            return capField;
        }

        // Read under the space strategy only, as high_quality_days is read when tiered: otherwise a stale value is harmless.
        if (strategy == RetentionStrategy.Space)
        {
            if (camera.HighQualityShare is < RetentionLimits.MinHighQualityShare or > RetentionLimits.MaxHighQualityShare)
            {
                return "retention.high_quality_share";
            }

            if (camera.MaxDays is { } cap && !(cap >= 1 && cap <= RetentionLimits.MaxCapDays))
            {
                return "retention.max_days";
            }
        }

        return null;
    }

    /// <summary>
    /// The first bad event footage value, under either strategy. Only what the mode reads is checked, as
    /// <c>high_quality_days</c> is only when tiered: a stale value of another mode is harmless.
    /// </summary>
    private static string? InvalidEventField(CameraRetention camera)
    {
        if (!Enum.IsDefined(camera.EventMode))
        {
            return "retention.event_mode";
        }

        if (camera.EventMode == EventFootageMode.Off)
        {
            return null;
        }

        if (!Enum.IsDefined(camera.EventQuality))
        {
            return "retention.event_quality";
        }

        if (camera.EventMode == EventFootageMode.Days)
        {
            // False for NaN too.
            return !(camera.EventHighQualityDays >= 1 && camera.EventHighQualityDays <= RetentionLimits.MaxCapDays) ? "retention.event_hq_days"
                : !(camera.EventLowQualityDays >= 1 && camera.EventLowQualityDays <= RetentionLimits.MaxCapDays) ? "retention.event_lq_days"
                : null;
        }

        if (camera.EventSpacePercent is < RetentionLimits.MinEventSpacePercent or > RetentionLimits.MaxEventSpacePercent)
        {
            return "retention.event_space_percent";
        }

        return camera is { EventQuality: EventFootageQuality.Split, EventQualityOwn: true }
            && camera.EventHighQualityShare is < RetentionLimits.MinHighQualityShare or > RetentionLimits.MaxHighQualityShare
            ? "retention.event_hq_share"
            : null;
    }

    /// <summary>False for NaN too, which fails every comparison.</summary>
    private static bool IsDays(double days) => days >= 1 && days <= MaxDays;

    /// <summary>The first cell cap that is set and outside one hour to 3650 days; an unset cap is no cap and is fine.</summary>
    private static string? InvalidCapField(CameraRetention camera) =>
        !IsCap(camera.RegularHighQualityCap) ? "retention.cap_regular_hq"
        : !IsCap(camera.RegularLowQualityCap) ? "retention.cap_regular_lq"
        : !IsCap(camera.EventHighQualityCap) ? "retention.cap_event_hq"
        : !IsCap(camera.EventLowQualityCap) ? "retention.cap_event_lq"
        : null;

    private static bool IsCap(TimeSpan? cap) =>
        cap is not { } c || (c >= TimeSpan.FromHours(RetentionLimits.MinCapHours) && c <= TimeSpan.FromHours(RetentionLimits.MaxCapHours));

    private static string? InvalidField(in RecordedEvent e) =>
        e.CameraId is null ? "events.camera_id"
        : e.EndUtc is { } end && end.UtcTicks < e.StartUtc.UtcTicks ? "events.end"
        : e.PreRoll < TimeSpan.Zero ? "events.pre_roll"
        : e.PostRoll < TimeSpan.Zero ? "events.post_roll"
        : null;

    /// <summary>
    /// Reports the bad event rows. One that counts holds back its camera; true when such a row names no
    /// camera. One that does not count protects nothing whatever its values, so it is only reported.
    /// </summary>
    private static bool CheckEvents(IReadOnlyList<RecordedEvent> events, RowAlerts rows, HashSet<string> heldCameras)
    {
        bool holdAll = false;
        for (int i = 0; i < events.Count; i++)
        {
            RecordedEvent e = events[i];
            if (InvalidField(e) is { } field)
            {
                rows.Add(RowAlert(field, e.CameraId, e.StartUtc));
                holdAll |= e.Counted && Hold(e.CameraId, heldCameras);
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
                rows.Add(RowAlert(field, range.CameraId, range.StartUtc));
                holdAll |= Hold(range.CameraId, heldCameras);
            }
        }

        return holdAll;
    }

    /// <summary>Holds back the camera of a bad row. True when the row names none, and so holds back all.</summary>
    private static bool Hold(string? cameraId, HashSet<string> heldCameras)
    {
        if (cameraId is null)
        {
            return true;
        }

        heldCameras.Add(cameraId);
        return false;
    }

    /// <summary>
    /// Puts the segment rows in the planner's own order: camera id, main before sub, start. Camera numbers
    /// follow the ordinal order of the ids, so nothing depends on the order of the input.
    /// A row with a negative duration or size is reported and marked; it stays in the array, next to any
    /// other row with its id. A row without a camera or with an unknown stream can share its id only with
    /// rows of the same kind; it is reported and left out, and <paramref name="leftOutBytes"/> counts each
    /// such id once at its largest size, zero or more.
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
        Dictionary<SegmentId, long>? leftOut = null;
        leftOutBytes = 0;
        count = 0;
        for (int i = 0; i < sorted.Length; i++)
        {
            RecordedSegment recorded = segments[i];
            if (recorded.Id.CameraId is not { } cameraId || recorded.Id.Stream is not (StreamRole.Main or StreamRole.Sub))
            {
                rows.Add(RowAlert(recorded.Id.CameraId is null ? "segments.camera_id" : "segments.stream", recorded.Id));
                leftOut ??= [];
                long size = Math.Max(0, recorded.SizeBytes);
                long counted = leftOut.GetValueOrDefault(recorded.Id, 0);
                if (size > counted)
                {
                    leftOut[recorded.Id] = size;
                    leftOutBytes += size - counted;
                }

                continue;
            }

            string? field = recorded.Duration < TimeSpan.Zero ? "segments.duration"
                : recorded.SizeBytes < 0 ? "segments.size_bytes"
                : null;
            if (field is not null)
            {
                rows.Add(RowAlert(field, recorded.Id));
            }

            if (!seen.TryGetValue(cameraId, out int camera))
            {
                camera = seen.Count;
                seen.Add(cameraId, camera);
            }

            sorted[count++] = new Segment
            {
                Start = recorded.Id.StartUtc.UtcTicks,
                Input = i,
                Meta = (camera << CameraShift) | ((int)recorded.Id.Stream << StreamShift) | (field is null ? Candidate : Malformed),
            };
        }

        cameraIds = [.. seen.Keys];
        Array.Sort(cameraIds, StringComparer.Ordinal);
        int[] ordinal = new int[cameraIds.Length];
        for (int i = 0; i < cameraIds.Length; i++)
        {
            ordinal[seen[cameraIds[i]]] = i;
        }

        Span<Segment> all = sorted.AsSpan(0, count);
        for (int i = 0; i < all.Length; i++)
        {
            all[i].Meta = (ordinal[all[i].Meta >> CameraShift] << CameraShift) | (all[i].Meta & ((1 << CameraShift) - 1));
        }

        // Camera, then stream, then start: rows with the same id end up next to each other.
        all.Sort(static (x, y) =>
            x.Meta >> StreamShift != y.Meta >> StreamShift ? (x.Meta >> StreamShift).CompareTo(y.Meta >> StreamShift)
            : x.Start.CompareTo(y.Start));
        return sorted;
    }

    private static RetentionAlert RowAlert(string field, SegmentId id) =>
        new(RetentionAlertKind.SnapshotRowInvalid, field) { CameraId = id.CameraId, Segment = id };

    private static RetentionAlert RowAlert(string field, string? cameraId, DateTimeOffset start) =>
        new(RetentionAlertKind.SnapshotRowInvalid, field) { CameraId = cameraId, StartUtc = start };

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

    private static List<Range> EventRanges(IReadOnlyList<RecordedEvent> events, Dictionary<string, int> cameraIndex)
    {
        var ranges = new List<Range>();
        for (int i = 0; i < events.Count; i++)
        {
            RecordedEvent e = events[i];
            if (!e.Counted || InvalidField(e) is not null || !cameraIndex.TryGetValue(e.CameraId, out int camera))
            {
                continue;
            }

            long start = e.StartUtc.UtcTicks;
            long from = start < e.PreRoll.Ticks ? 0 : start - e.PreRoll.Ticks;

            // An event in progress has no upper end.
            long to = e.EndUtc is { } end ? AddCapped(end.UtcTicks, e.PostRoll.Ticks) : long.MaxValue;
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
            double? sub = cutoff is { } a ? Math.Clamp(a, 0, camera.TotalDays) : null;
            double? main = camera is { Tiered: true, HighQualityDays: { } high } ? sub * (high / camera.TotalDays) : sub;

            // A stream's regular cap ends its regular footage sooner, whatever the pressure: main from the uncapped reach first, then
            // each stream no longer than its own cap.
            reach[next++] = new CameraReach(id, Capped(sub, camera.RegularLowQualityCap), Capped(main, camera.RegularHighQualityCap));
        }

        return reach;

        static double? Capped(double? days, TimeSpan? cap) => days is { } d && cap is { } c ? Math.Min(d, c.TotalDays) : days;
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

    /// <summary>
    /// One camera's targets in ticks. On the pressure scale a main segment's age is multiplied by
    /// <paramref name="MainNumerator"/> / <paramref name="MainDenominator"/>: total over high-quality ticks
    /// in lowest terms when tiered, else one over one.
    /// </summary>
    private readonly record struct Targets(long SubTicks, long MainTicks, long MainNumerator, long MainDenominator)
    {
        public static Targets Of(CameraRetention camera, RetentionStrategy strategy)
        {
            // The regular cells, caps included; a covered event's target is worked out per segment from these.
            long sub = EventFootageRules.RegularTarget(camera, StreamRole.Sub, strategy);
            long main = EventFootageRules.RegularTarget(camera, StreamRole.Main, strategy);
            if (strategy == RetentionStrategy.Space)
            {
                // Pressure under the space strategy goes by budgets, not by this scale.
                return new Targets(sub, main, 1, 1);
            }

            // The pressure scale stays that of the uncapped days: a cap is an age pass only.
            long total = Ticks(camera.TotalDays);
            long? high = camera.Tiered && camera.HighQualityDays is { } days ? Ticks(days) : null;
            long divisor = high is { } h ? Gcd(total, h) : 1;
            return new Targets(
                sub,
                main,
                high is null ? 1 : total / divisor,
                high is null ? 1 : high.Value / divisor);
        }

        private static long Gcd(long a, long b)
        {
            while (b != 0)
            {
                (a, b) = (b, a % b);
            }

            return a;
        }

        // At most MaxDays, so far inside the range of a long. Rounded: the product of a fraction of a day
        // and the ticks in a day may fall a hair below the whole tick it stands for.
        private static long Ticks(double days) => (long)Math.Round(days * TimeSpan.TicksPerDay);
    }

    /// <summary>
    /// The order in which candidates go under pressure. A regular segment's key is its age times its
    /// camera's fraction; an event segment's key is its age. Larger keys go first; equal keys go by the
    /// tie rule. Keys are sorted as doubles first, and every stretch of keys too close for a double to
    /// tell apart is then put in order by exact arithmetic.
    /// </summary>
    private sealed class PressureOrder(IReadOnlyList<RecordedSegment> segments, Segment[] sorted, Targets[] settings, long now)
    {
        private Comparison<int>? _compare;

        /// <summary>The candidates with or without the event bit, <paramref name="size"/> of them, first to go first.</summary>
        public int[] Of(int count, int size, int eventBit)
        {
            int[] items = new int[size];
            double[] keys = new double[size];
            int next = 0;
            for (int i = 0; i < count && next < size; i++)
            {
                if ((sorted[i].Meta & (FateMask | EventBit)) == (Candidate | eventBit))
                {
                    Key(i, out long age, out long numerator, out long denominator);

                    // Negated, so that an ascending sort puts the largest key first.
                    keys[next] = -(age * ((double)numerator / denominator));
                    items[next++] = i;
                }
            }

            Array.Sort(keys, items);
            for (int from = 0; from < size;)
            {
                int to = from + 1;
                while (to < size && keys[to] - keys[to - 1] <= NearlyEqual * Math.Max(Math.Abs(keys[to]), Math.Abs(keys[to - 1])))
                {
                    to++;
                }

                if (to - from > 1)
                {
                    items.AsSpan(from, to - from).Sort(_compare ??= Compare);
                }

                from = to;
            }

            return items;
        }

        /// <summary>The key of a candidate in days.</summary>
        public double KeyDays(int item)
        {
            Key(item, out long age, out long numerator, out long denominator);
            return age * ((double)numerator / denominator) / TimeSpan.TicksPerDay;
        }

        private void Key(int item, out long age, out long numerator, out long denominator)
        {
            Segment segment = sorted[item];
            RecordedSegment recorded = segments[segment.Input];
            age = now - AddCapped(segment.Start, recorded.Duration.Ticks);
            numerator = 1;
            denominator = 1;
            if ((segment.Meta & EventBit) == 0 && recorded.Id.Stream == StreamRole.Main)
            {
                Targets targets = settings[segment.Meta >> CameraShift];
                numerator = targets.MainNumerator;
                denominator = targets.MainDenominator;
            }
        }

        /// <summary>Negative when <paramref name="x"/> goes first: the larger key, then the earlier start, then camera and stream.</summary>
        private int Compare(int x, int y)
        {
            Key(x, out long ageX, out long numeratorX, out long denominatorX);
            Key(y, out long ageY, out long numeratorY, out long denominatorY);

            // ageX × nX / dX against ageY × nY / dY, cross-multiplied; the denominators are positive.
            // Whole days give small fractions, and then the products fit 128 bits: 63 + 31 + 31.
            int byKey = numeratorX == numeratorY && denominatorX == denominatorY
                ? ageY.CompareTo(ageX)
                : Math.Max(Math.Max(numeratorX, denominatorX), Math.Max(numeratorY, denominatorY)) <= int.MaxValue
                    ? ((Int128)ageY * numeratorY * denominatorX).CompareTo((Int128)ageX * numeratorX * denominatorY)
                    : ((BigInteger)ageY * numeratorY * denominatorX).CompareTo((BigInteger)ageX * numeratorX * denominatorY);
            if (byKey != 0)
            {
                return byKey;
            }

            // The segments are ordered by camera, stream and start, so within equal starts the index settles the rest.
            return sorted[x].Start != sorted[y].Start ? sorted[x].Start.CompareTo(sorted[y].Start) : x.CompareTo(y);
        }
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
            return byStream != 0 ? byStream : Start(x).CompareTo(Start(y));
        }

        private static long Start(RetentionAlert alert) => (alert.Segment?.StartUtc ?? alert.StartUtc)?.UtcTicks ?? -1;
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

        /// <summary>Whether [start, end) of the camera shares an instant with one of its closed ranges.</summary>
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
