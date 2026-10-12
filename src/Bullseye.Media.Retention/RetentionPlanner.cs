using Bullseye.Media.Domain;

namespace Bullseye.Media.Retention;

/// <summary>
/// Decides which segments to delete. It is a pure function of its three arguments: it reads no clock
/// and no disk, and it deletes nothing itself. An executor carries the plan out, in list order.
/// <para>
/// A plan has two parts. First the scheduled deletions: every segment whose retention has passed,
/// whatever room is left. Then, only while what remains is over the high-water mark, the forced ones.
/// </para>
/// <para>
/// Scheduled, as the spec's "How they combine" list has it:
/// <list type="bullet">
/// <item>A segment is protected when it overlaps a counted event of its own camera, padding included.
/// The segment is the half-open range [start, start + duration); the padded event is the closed range
/// [start − pre-roll, end + post-roll]. Any overlap protects the whole segment.</item>
/// <item>A protected segment is kept for the longest of its tier (N for main, M for sub) and the retention
/// of every event type that overlaps it. It is reported as <see cref="DeletionRule.ExpiredEventClass"/>
/// when an event class was the longest, and as <see cref="DeletionRule.ExpiredTier"/> otherwise (a tie goes to the tier).</item>
/// <item>An unprotected segment is kept for its tier, or in Events only for the hold window alone.</item>
/// <item>Age runs from the segment's end. A segment whose age is exactly its retention is expired.</item>
/// <item>Scheduled deletions are listed by camera id, then main before sub, then oldest first.</item>
/// </list>
/// </para>
/// <para>
/// Forced, where the spec leaves the detail open:
/// <list type="bullet">
/// <item>The volume is under pressure while the remaining segments add up to more than the high-water mark.
/// The planner stops at the first deletion that brings them to the mark or below.</item>
/// <item>Four classes go in this order, each emptied on every camera before the next is touched:
/// main no event protects, sub no event protects, event-protected footage over its camera's cap,
/// event-protected footage inside the cap. So the pressure order beats fairness across classes.</item>
/// <item>Inside a class, fairness picks the camera: the one furthest over its guaranteed share, counted in
/// bytes (all it still holds minus share × capacity), a tie going to the lower camera id. That camera gives
/// its oldest segment of the class (main before sub at the same start), and the pick is made again.</item>
/// <item>The entry says <see cref="DeletionRule.Fairness"/> when the camera was over its share at that moment,
/// and <see cref="DeletionRule.SpacePressure"/> when it was at or under it and gave only because the volume needed it.</item>
/// <item>The event cap never deletes by itself. A camera's newest protected segments, up to cap × capacity bytes,
/// are inside the cap; from the first one that does not fit, all older ones are over it.</item>
/// <item>Any forced deletion means a target was missed; one of protected footage also raises
/// <see cref="RetentionAlert.EventProtectedFootageDeleted"/>.</item>
/// </list>
/// </para>
/// <para>
/// Values that make no sense are clamped, not rejected: a negative size, duration, padding, retention,
/// capacity or mark counts as zero, and a share or cap outside 0 to 1 as the nearer bound.
/// </para>
/// </summary>
public static class RetentionPlanner
{
    private const int NonEventMain = 0;
    private const int NonEventSub = 1;
    private const int EventOverCap = 2;
    private const int EventInsideCap = 3;
    private const int ClassCount = 4;

    public static RetentionPlan Plan(RetentionSnapshot snapshot, RetentionPolicy policy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(policy);

        SortedDictionary<string, CameraFootage> cameras = Group(snapshot.Segments, policy);
        MarkProtected(cameras, snapshot.Events);

        var deletions = new List<Deletion>();
        Int128 freed = 0;
        Int128 used = 0;

        var expired = new List<(Segment Segment, DeletionRule Rule)>();
        foreach (CameraFootage camera in cameras.Values)
        {
            var kept = new List<Segment>(camera.Segments.Count);
            foreach (Segment segment in camera.Segments)
            {
                if (ExpiredBy(segment, camera.Settings, now.UtcTicks) is { } rule)
                {
                    expired.Add((segment, rule));
                    freed += segment.Size;
                }
                else
                {
                    kept.Add(segment);
                    camera.Used += segment.Size;
                    used += segment.Size;
                }
            }

            camera.Segments = kept;
        }

        expired.Sort((x, y) => CompareAcrossCameras(x.Segment, y.Segment));
        deletions.AddRange(expired.Select(e => new Deletion(e.Segment.Id, e.Rule)));

        long mark = Math.Max(0, policy.HighWaterMarkBytes);
        bool forced = false;
        bool eventFootageGoes = false;
        if (used > mark)
        {
            long capacity = Math.Max(0, policy.CapacityBytes);
            foreach (CameraFootage camera in cameras.Values)
            {
                camera.Guaranteed = Fraction(capacity, camera.Settings.VolumeShare);
                camera.Classify(Fraction(capacity, camera.Settings.EventCap));
            }

            for (int cls = 0; cls < ClassCount; cls++)
            {
                while (used > mark && FurthestOverShare(cameras.Values, cls) is { } camera)
                {
                    Segment segment = camera.Classes[cls].Dequeue();
                    DeletionRule rule = camera.Used > camera.Guaranteed ? DeletionRule.Fairness : DeletionRule.SpacePressure;
                    deletions.Add(new Deletion(segment.Id, rule));
                    camera.Used -= segment.Size;
                    used -= segment.Size;
                    freed += segment.Size;
                    forced = true;
                    eventFootageGoes |= cls >= EventOverCap;
                }
            }
        }

        var alerts = new List<RetentionAlert>();
        if (forced)
        {
            alerts.Add(RetentionAlert.RetentionTargetNotMet);
        }

        if (eventFootageGoes)
        {
            alerts.Add(RetentionAlert.EventProtectedFootageDeleted);
        }

        return new RetentionPlan(deletions, new RetentionSummary((long)Int128.Min(freed, long.MaxValue), forced, alerts));
    }

    /// <summary>One list per camera, without repeats, oldest first and main before sub.</summary>
    private static SortedDictionary<string, CameraFootage> Group(IReadOnlyList<RecordedSegment> segments, RetentionPolicy policy)
    {
        var cameras = new SortedDictionary<string, CameraFootage>(StringComparer.Ordinal);
        var seen = new HashSet<SegmentId>();
        foreach (RecordedSegment recorded in segments)
        {
            if (!seen.Add(recorded.Id))
            {
                continue;
            }

            string cameraId = recorded.Id.CameraId ?? string.Empty;
            if (!cameras.TryGetValue(cameraId, out CameraFootage? camera))
            {
                CameraRetention settings = policy.Cameras.TryGetValue(cameraId, out CameraRetention? own) ? own : policy.Global;
                camera = new CameraFootage(settings);
                cameras.Add(cameraId, camera);
            }

            long start = recorded.Id.StartUtc.UtcTicks;
            long duration = Math.Max(0, recorded.Duration.Ticks);
            camera.Segments.Add(new Segment(recorded.Id, cameraId, start, AddCapped(start, duration), Math.Max(0, recorded.SizeBytes)));
        }

        foreach (CameraFootage camera in cameras.Values)
        {
            camera.Segments.Sort(CompareWithinCamera);
        }

        return cameras;
    }

    private static void MarkProtected(SortedDictionary<string, CameraFootage> cameras, IReadOnlyList<RecordedEvent> events)
    {
        foreach (RecordedEvent recorded in events)
        {
            if (recorded.Type is null || !cameras.TryGetValue(recorded.CameraId ?? string.Empty, out CameraFootage? camera))
            {
                continue;
            }

            CameraRetention settings = camera.Settings;
            if (!settings.CountedEvents.Contains(recorded.Type))
            {
                continue;
            }

            settings.EventTypes.TryGetValue(recorded.Type, out EventTypeRetention? type);
            long eventStart = recorded.StartUtc.UtcTicks;
            long eventEnd = Math.Max(eventStart, recorded.EndUtc.UtcTicks);
            long from = eventStart - Math.Max(0, (type?.PreRoll ?? settings.PreRoll).Ticks);
            long to = AddCapped(eventEnd, Math.Max(0, (type?.PostRoll ?? settings.PostRoll).Ticks));
            long retention = type?.Retention is { } set ? Math.Max(0, set.Ticks) : Segment.NoEventClass;

            // Segments are sorted by start, and none is longer than the longest, so only those that
            // start after (from − longest) and no later than the padded end can overlap.
            List<Segment> segments = camera.Segments;
            long longest = camera.LongestSegment();
            long earliestStart = from < long.MinValue + longest ? long.MinValue : from - longest;
            for (int i = FirstStartingAfter(segments, earliestStart); i < segments.Count && segments[i].Start <= to; i++)
            {
                Segment segment = segments[i];
                if (from < segment.End)
                {
                    segment.IsProtected = true;
                    segment.EventRetention = Math.Max(segment.EventRetention, retention);
                }
            }
        }
    }

    /// <summary>The rule under which the segment's time is up, or null while it is to be kept.</summary>
    private static DeletionRule? ExpiredBy(Segment segment, CameraRetention settings, long now)
    {
        long tier = Math.Max(0, (segment.Id.Stream == StreamRole.Main ? settings.MainRetention : settings.SubRetention).Ticks);
        long retention = tier;
        DeletionRule rule = DeletionRule.ExpiredTier;
        if (segment.IsProtected)
        {
            if (segment.EventRetention > tier)
            {
                retention = segment.EventRetention;
                rule = DeletionRule.ExpiredEventClass;
            }
        }
        else if (settings.Mode == RecordingMode.EventsOnly)
        {
            retention = Math.Max(0, settings.HoldWindow.Ticks);
            rule = DeletionRule.UnprotectedPastHoldWindow;
        }

        // Both instants are ticks since year 1, so the difference cannot overflow.
        return now - segment.End >= retention ? rule : null;
    }

    /// <summary>Of the cameras that still hold a segment of the class, the one furthest over its share.</summary>
    private static CameraFootage? FurthestOverShare(IEnumerable<CameraFootage> camerasById, int cls)
    {
        CameraFootage? furthest = null;
        foreach (CameraFootage camera in camerasById)
        {
            // Strictly greater: on a tie the earlier camera id stays.
            if (camera.Classes[cls].Count > 0 && (furthest is null || camera.Used - camera.Guaranteed > furthest.Used - furthest.Guaranteed))
            {
                furthest = camera;
            }
        }

        return furthest;
    }

    private static int FirstStartingAfter(List<Segment> segments, long start)
    {
        int low = 0;
        int high = segments.Count;
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            if (segments[middle].Start > start)
            {
                high = middle;
            }
            else
            {
                low = middle + 1;
            }
        }

        return low;
    }

    private static int CompareWithinCamera(Segment x, Segment y)
    {
        int byStart = x.Start.CompareTo(y.Start);
        return byStart != 0 ? byStart : ((int)x.Id.Stream).CompareTo((int)y.Id.Stream);
    }

    private static int CompareAcrossCameras(Segment x, Segment y)
    {
        int byCamera = string.CompareOrdinal(x.CameraId, y.CameraId);
        if (byCamera != 0)
        {
            return byCamera;
        }

        int byStream = ((int)x.Id.Stream).CompareTo((int)y.Id.Stream);
        return byStream != 0 ? byStream : x.Start.CompareTo(y.Start);
    }

    private static long AddCapped(long value, long nonNegative) =>
        value > long.MaxValue - nonNegative ? long.MaxValue : value + nonNegative;

    private static long Fraction(long capacity, double fraction)
    {
        if (double.IsNaN(fraction) || fraction <= 0)
        {
            return 0;
        }

        return fraction >= 1 ? capacity : (long)(capacity * fraction);
    }

    private sealed class Segment(SegmentId id, string cameraId, long start, long end, long size)
    {
        public const long NoEventClass = -1;

        public SegmentId Id { get; } = id;

        public string CameraId { get; } = cameraId;

        public long Start { get; } = start;

        public long End { get; } = end;

        public long Size { get; } = size;

        public bool IsProtected { get; set; }

        public long EventRetention { get; set; } = NoEventClass;
    }

    private sealed class CameraFootage(CameraRetention settings)
    {
        private long _longest = -1;

        public CameraRetention Settings { get; } = settings;

        public List<Segment> Segments { get; set; } = [];

        public Int128 Used { get; set; }

        public long Guaranteed { get; set; }

        public Queue<Segment>[] Classes { get; } = [new(), new(), new(), new()];

        public long LongestSegment()
        {
            if (_longest < 0)
            {
                _longest = 0;
                foreach (Segment segment in Segments)
                {
                    _longest = Math.Max(_longest, segment.End - segment.Start);
                }
            }

            return _longest;
        }

        /// <summary>Sorts what is left into the four pressure classes, each oldest first.</summary>
        public void Classify(long eventCap)
        {
            // Newest first: the newest protected footage fills the cap, and all older is over it.
            long insideCap = 0;
            int firstInsideCap = Segments.Count;
            for (int i = Segments.Count - 1; i >= 0; i--)
            {
                Segment segment = Segments[i];
                if (!segment.IsProtected)
                {
                    continue;
                }

                if (segment.Size > eventCap - insideCap)
                {
                    break;
                }

                insideCap += segment.Size;
                firstInsideCap = i;
            }

            for (int i = 0; i < Segments.Count; i++)
            {
                Segment segment = Segments[i];
                int cls = segment.IsProtected
                    ? (i >= firstInsideCap ? EventInsideCap : EventOverCap)
                    : (segment.Id.Stream == StreamRole.Main ? NonEventMain : NonEventSub);
                Classes[cls].Enqueue(segment);
            }
        }
    }
}
