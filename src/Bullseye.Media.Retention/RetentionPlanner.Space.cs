using Bullseye.Media.Domain;

namespace Bullseye.Media.Retention;

/// <summary>
/// The space strategy. It shares the planner's front end (row checks, locks, held cameras, the effective
/// limit, expiry by <c>retention.max_days</c>) and replaces space pressure.
/// <para>
/// Budgets come from <see cref="SpaceBudgets"/>. Nothing is deleted for budget while what is kept fits the limit: a
/// stream over its budget on a disk with room to spare keeps its footage (the proportion is restored when the disk
/// fills, and switching to this strategy on a half-empty disk deletes nothing at that moment). Once the kept bytes
/// pass the limit:
/// </para>
/// <list type="number">
/// <item>The oldest footage of every stream over its own budget goes, each stream giving up at most what it holds over
/// its budget, the streams merged oldest first (ties: the lower camera id, main before sub), until the limit is met.</item>
/// <item>If the limit is still not met, because the rates moved, footage goes oldest first across cameras, every main
/// stream before any sub stream.</item>
/// </list>
/// <para>
/// Within a stream, footage that overlaps a counted event goes after footage that does not, unless the oldest event
/// segment is more than twice as old as the oldest other segment. Event footage older than <c>retention.event_days</c>
/// (when set) is treated as ordinary footage, and so is the oldest event footage beyond <c>retention.event_share</c> of
/// the stream's budget. Main-stream event footage younger than <c>retention.event_hq_min_days</c> goes only once its
/// camera has no ordinary footage left, main or sub, that could go instead; the "twice as old" exception never takes it,
/// and deleting it raises <see cref="RetentionAlertKind.EventMinimumNotMet"/>. The newest hour of a sub stream is never
/// deleted for space. Locked and held footage, and the segment being written (never in a snapshot), are never taken.
/// </para>
/// </summary>
public static partial class RetentionPlanner
{
    /// <summary>The newest part of every sub stream that space never takes.</summary>
    public static readonly TimeSpan SubMinimum = TimeSpan.FromHours(1);

    private static DateTimeOffset Utc(long ticks) => new(Math.Clamp(ticks, 0, DateTime.MaxValue.Ticks), TimeSpan.Zero);

    private readonly record struct SpaceInput(
        IReadOnlyList<RecordedSegment> Segments,
        Segment[] Sorted,
        int Count,
        string[] CameraIds,
        StreamStats[] Stats,
        IReadOnlyList<StreamFigure>? Given,
        RetentionPolicy Policy,
        long Limit,
        long Now,
        IReadOnlySet<string>? PartlyShown);

    private sealed record SpaceOutcome(List<(int Index, DeletionReason Reason)> Taken, IReadOnlyList<StreamBudget> Streams, IReadOnlyList<RetentionAlert> Alerts);

    private struct StreamStats
    {
        public Int128 Used;
        public Int128 Expired;
        public long Oldest;
        public long NewestEnd;
        public long Bytes24;
        public long First24;
        public bool Any;
        public bool Has24;

        public void Observe(long start, long end, long size, long now)
        {
            if (Any)
            {
                Oldest = Math.Min(Oldest, start);
                NewestEnd = Math.Max(NewestEnd, end);
            }
            else
            {
                Oldest = start;
                NewestEnd = end;
                Any = true;
            }

            Used += size;
            if (end > now - TimeSpan.TicksPerDay)
            {
                Bytes24 += size;
                First24 = Has24 ? Math.Min(First24, start) : start;
                Has24 = true;
            }
        }
    }

    private static SpaceOutcome PlanSpace(SpaceInput input, ref Int128 kept)
    {
        Segment[] sorted = input.Sorted;
        IReadOnlyList<RecordedSegment> segments = input.Segments;

        // The figures after expiry: what the budgets are made of.
        var figures = new List<StreamFigure>();
        if (input.Given is { } given)
        {
            var cameraNumber = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < input.CameraIds.Length; i++)
            {
                cameraNumber[input.CameraIds[i]] = i;
            }

            foreach (StreamFigure figure in given)
            {
                Int128 expired = figure.CameraId is not null && cameraNumber.TryGetValue(figure.CameraId, out int camera)
                    ? input.Stats[(camera * 2) + (int)figure.Stream].Expired
                    : 0;
                figures.Add(figure with { UsedBytes = (long)Int128.Max(0, figure.UsedBytes - expired) });
            }
        }
        else
        {
            for (int key = 0; key < input.Stats.Length; key++)
            {
                StreamStats stats = input.Stats[key];
                if (!stats.Any)
                {
                    continue;
                }

                figures.Add(new StreamFigure(input.CameraIds[key / 2], (StreamRole)(key % 2))
                {
                    UsedBytes = Capped(Int128.Max(0, stats.Used - stats.Expired)),
                    Bytes24h = stats.Bytes24,
                    Span24h = stats.Has24 ? TimeSpan.FromTicks(Math.Clamp(input.Now - stats.First24, 0, TimeSpan.TicksPerDay)) : TimeSpan.Zero,
                    OldestUtc = Utc(stats.Oldest),
                    NewestEndUtc = Utc(stats.NewestEnd),
                });
            }
        }

        SpaceBudgetResult budgets = SpaceBudgets.Compute(figures, input.Policy, input.Limit);
        var taken = new List<(int Index, DeletionReason Reason)>();
        var takenBytes = new Dictionary<(string, StreamRole), long>();
        var underMinimum = new HashSet<int>();
        if (kept > input.Limit)
        {
            Victims?[] victims = Candidates(input, budgets, figures, underMinimum);
            var queue = new PriorityQueue<Victims, Rank>();

            // First, each stream over its own budget gives up what it holds over it, oldest footage first.
            foreach (Victims? stream in victims)
            {
                if (stream is not null && stream.Remaining > 0)
                {
                    stream.Offer(queue, 0);
                }
            }

            Drain(queue, input, ref kept, DeletionReason.OverBudget, taken, takenBytes);

            // Then, the rates having moved, the oldest footage across cameras, every main stream before any sub stream.
            foreach (StreamRole role in (StreamRole[])[StreamRole.Main, StreamRole.Sub])
            {
                if (kept <= input.Limit)
                {
                    break;
                }

                Victims.Clear(queue);
                foreach (Victims? stream in victims)
                {
                    if (stream is not null && (stream.Key & 1) == (int)role)
                    {
                        stream.Remaining = long.MaxValue;
                        stream.Offer(queue, role == StreamRole.Main ? 0 : 1);
                    }
                }

                Drain(queue, input, ref kept, DeletionReason.SpacePressure, taken, takenBytes);
            }
        }

        var streams = new List<StreamBudget>(budgets.Streams.Count);
        foreach (StreamBudget budget in budgets.Streams)
        {
            long gone = takenBytes.GetValueOrDefault((budget.CameraId, budget.Stream));
            streams.Add(gone == 0 ? budget : budget with { UsedBytes = Math.Max(0, budget.UsedBytes - gone) });
        }

        return new SpaceOutcome(taken, streams, MinimumAlerts(input, taken, underMinimum));
    }

    /// <summary>
    /// One alert for every camera whose main-stream event footage under the minimum is deleted, with how far back its high-quality
    /// event footage still reaches: the age of the newest such segment that goes. Ordered by camera id.
    /// </summary>
    private static List<RetentionAlert> MinimumAlerts(SpaceInput input, List<(int Index, DeletionReason Reason)> taken, HashSet<int> underMinimum)
    {
        var alerts = new List<RetentionAlert>();
        if (underMinimum.Count == 0)
        {
            return alerts;
        }

        var reach = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach ((int index, _) in taken)
        {
            if (underMinimum.Contains(index))
            {
                string camera = input.CameraIds[input.Sorted[index].Meta >> CameraShift];
                long age = input.Now - AddCapped(input.Sorted[index].Start, input.Segments[input.Sorted[index].Input].Duration.Ticks);
                reach[camera] = reach.TryGetValue(camera, out long before) ? Math.Min(before, age) : age;
            }
        }

        foreach ((string camera, long age) in reach)
        {
            alerts.Add(new RetentionAlert(RetentionAlertKind.EventMinimumNotMet, "retention.event_hq_min_days")
            {
                CameraId = camera,
                MinimumDays = SettingsOf(input.Policy, camera).EventHqMinDays,
                EventReachDays = Math.Max(0, (double)age / TimeSpan.TicksPerDay),
            });
        }

        return alerts;
    }

    private static CameraRetention SettingsOf(RetentionPolicy policy, string camera) =>
        policy.Cameras.TryGetValue(camera, out CameraRetention? own) ? own : policy.Global;

    /// <summary>
    /// The order of the queue: the pass first (in the sub pass, a main stream whose young events were freed comes ahead of every
    /// sub stream), then the end of the stream's next segment, then the stream (the lower camera id, main before sub).
    /// </summary>
    private readonly record struct Rank(int Pass, long End, int Key) : IComparable<Rank>
    {
        public int CompareTo(Rank other) =>
            Pass != other.Pass ? Pass.CompareTo(other.Pass)
            : End != other.End ? End.CompareTo(other.End)
            : Key.CompareTo(other.Key);
    }

    private static void Drain(
        PriorityQueue<Victims, Rank> queue,
        SpaceInput input,
        ref Int128 kept,
        DeletionReason reason,
        List<(int Index, DeletionReason Reason)> taken,
        Dictionary<(string, StreamRole), long> takenBytes)
    {
        while (kept > input.Limit && queue.TryDequeue(out Victims? stream, out Rank rank))
        {
            stream.Queued = false;
            int index = stream.Take(out bool freed);
            long size = input.Segments[input.Sorted[index].Input].SizeBytes;
            kept -= size;
            taken.Add((index, reason));
            (string, StreamRole) id = (stream.CameraId, stream.Stream);
            takenBytes[id] = takenBytes.GetValueOrDefault(id) + size;
            stream.Offer(queue, rank.Pass);

            // The camera's last regular footage went: its young main events may go now, as main footage, ahead of the sub streams.
            if (freed && stream.Camera.Main is { } main && main != stream)
            {
                main.Offer(queue, 0);
            }
        }
    }

    /// <summary>
    /// For every stream with rows in the snapshot, the order its footage may go in. Applies the event cap, which turns the
    /// oldest event footage beyond half the budget into ordinary footage, and leaves out what may not go.
    /// </summary>
    private static Victims?[] Candidates(SpaceInput input, SpaceBudgetResult budgets, List<StreamFigure> figures, HashSet<int> underMinimum)
    {
        var cameras = new CameraLeft[input.CameraIds.Length];
        for (int i = 0; i < cameras.Length; i++)
        {
            // A camera the window does not show whole may have regular footage outside it, which never runs out here.
            cameras[i] = new CameraLeft { Regular = input.PartlyShown?.Contains(input.CameraIds[i]) == true ? 1 : 0 };
        }

        Segment[] sorted = input.Sorted;
        var victims = new Victims?[input.CameraIds.Length * 2];
        var byStream = new Dictionary<(string, StreamRole), StreamFigure>();
        foreach (StreamFigure figure in figures)
        {
            byStream[(figure.CameraId, figure.Stream)] = figure;
        }

        for (int from = 0; from < input.Count;)
        {
            int key = sorted[from].Meta >> StreamShift;
            int to = from + 1;
            while (to < input.Count && sorted[to].Meta >> StreamShift == key)
            {
                to++;
            }

            string camera = input.CameraIds[key / 2];
            var role = (StreamRole)(key % 2);
            if (budgets.Find(camera, role) is { } budget && byStream.TryGetValue((camera, role), out StreamFigure? figure))
            {
                victims[key] = StreamVictims(input, key, camera, role, from, to, budget, figure, cameras[key / 2], underMinimum);
            }

            from = to;
        }

        return victims;
    }

    private static Victims StreamVictims(
        SpaceInput input,
        int key,
        string camera,
        StreamRole role,
        int from,
        int to,
        StreamBudget budget,
        StreamFigure figure,
        CameraLeft left,
        HashSet<int> underMinimum)
    {
        Segment[] sorted = input.Sorted;
        IReadOnlyList<RecordedSegment> segments = input.Segments;

        // The newest hour of a sub stream stays: a segment that ends inside it is not offered.
        long newestEnd = figure.NewestEndUtc?.UtcTicks ?? input.Stats[key].NewestEnd;
        long protectedFrom = role == StreamRole.Sub ? newestEnd - SubMinimum.Ticks : long.MaxValue;

        var regular = new List<int>();
        var events = new List<int>();
        Int128 eventBytes = 0;
        for (int i = from; i < to; i++)
        {
            if ((sorted[i].Meta & FateMask) != Candidate)
            {
                continue;
            }

            RecordedSegment recorded = segments[sorted[i].Input];
            if (role == StreamRole.Sub && AddCapped(sorted[i].Start, recorded.Duration.Ticks) > protectedFrom)
            {
                continue;
            }

            if ((sorted[i].Meta & EventBit) != 0)
            {
                events.Add(i);
                eventBytes += recorded.SizeBytes;
            }
            else
            {
                regular.Add(i);
            }
        }

        CameraRetention settings = SettingsOf(input.Policy, camera);
        // No minimum, or a sub stream: nothing is young, not even footage stamped after now by a clock that runs ahead.
        long minimum = role == StreamRole.Main && settings.EventHqMinDays > 0 ? (long)Math.Round(settings.EventHqMinDays * TimeSpan.TicksPerDay) : 0;
        if (minimum > 0)
        {
            foreach (int index in events)
            {
                if (input.Now - End(index) < minimum)
                {
                    underMinimum.Add(index);
                }
            }
        }

        // Event footage older than event_days counts as regular footage; nothing expires by it here.
        Int128 held = figure.EventBytes is { } measured ? Math.Max(measured, (long)eventBytes) : eventBytes;
        int demoted = 0;
        if (settings.EventDays is { } eventDays)
        {
            long eventTicks = (long)Math.Round(eventDays * TimeSpan.TicksPerDay);
            while (demoted < events.Count && input.Now - End(events[demoted]) >= eventTicks)
            {
                held -= Demote(events[demoted++]);
            }
        }

        // Event footage holds at most the event share of the budget; the oldest beyond that ages out like the rest.
        long cap = (long)((Int128)budget.BudgetBytes * settings.EventShare / 100);
        while (held > cap && demoted < events.Count)
        {
            held -= Demote(events[demoted++]);
        }

        if (demoted > 0)
        {
            regular.AddRange(events.GetRange(0, demoted));
            regular.Sort();
            events.RemoveRange(0, demoted);
        }

        // The events left that are younger than the minimum go only once the camera has no regular footage that could go instead.
        int young = events.Count;
        while (minimum > 0 && young > 0 && input.Now - End(events[young - 1]) < minimum)
        {
            young--;
        }

        left.Regular += regular.Count;
        var victims = new Victims(key, camera, role, [.. regular], [.. events.GetRange(0, young)], [.. events.GetRange(young, events.Count - young)], left, segments, sorted, input.Now)
        {
            Remaining = Math.Max(0, budget.UsedBytes - budget.BudgetBytes),
        };
        if (role == StreamRole.Main)
        {
            left.Main = victims;
        }

        return victims;

        long End(int index) => AddCapped(sorted[index].Start, segments[sorted[index].Input].Duration.Ticks);

        long Demote(int index)
        {
            sorted[index].Meta &= ~EventBit;
            return segments[sorted[index].Input].SizeBytes;
        }
    }

    /// <summary>What one camera still has that may go: its regular footage in both streams, and its main stream.</summary>
    private sealed class CameraLeft
    {
        public int Regular { get; set; }

        public Victims? Main { get; set; }
    }

    /// <summary>
    /// The footage of one stream that may go, in the order it goes: oldest first, event footage deferred, and a main stream's young
    /// event footage (<paramref name="young"/>) last, held back while its camera has regular footage left.
    /// </summary>
    private sealed class Victims(
        int key,
        string camera,
        StreamRole stream,
        int[] regular,
        int[] events,
        int[] young,
        CameraLeft left,
        IReadOnlyList<RecordedSegment> segments,
        Segment[] sorted,
        long now)
    {
        private int _regular;
        private int _events;
        private int _young;

        public int Key { get; } = key;

        public string CameraId { get; } = camera;

        public StreamRole Stream { get; } = stream;

        /// <summary>How many more bytes the stream may give up.</summary>
        public long Remaining { get; set; }

        /// <summary>What the stream's camera still has that may go.</summary>
        public CameraLeft Camera { get; } = left;

        /// <summary>Whether the stream is in the queue now, so that it is never in it twice.</summary>
        public bool Queued { get; set; }

        public static void Clear(PriorityQueue<Victims, Rank> queue)
        {
            while (queue.TryDequeue(out Victims? stream, out _))
            {
                stream.Queued = false;
            }
        }

        /// <summary>Puts the stream in the queue at its next segment, unless it is there already or has nothing more to give.</summary>
        public void Offer(PriorityQueue<Victims, Rank> queue, int pass)
        {
            if (!Queued && TryPeek(out long end, out _))
            {
                queue.Enqueue(this, new Rank(pass, end, Key));
                Queued = true;
            }
        }

        /// <summary>The next segment to go and when it ends; false when the stream has nothing more to give.</summary>
        public bool TryPeek(out long end, out int index)
        {
            end = 0;
            index = -1;
            if (Remaining <= 0)
            {
                return false;
            }

            bool hasRegular = _regular < regular.Length;
            bool hasEvents = _events < events.Length;
            if (!hasRegular && !hasEvents)
            {
                // Young event footage, last, once the camera has nothing regular left that could go instead.
                if (_young < young.Length && Camera.Regular == 0)
                {
                    index = young[_young];
                    end = End(index);
                    return true;
                }

                return false;
            }

            // The oldest event segment goes first only when it is more than twice as old as the oldest other segment.
            bool eventFirst = hasEvents && (!hasRegular || now - End(events[_events]) > 2 * (now - End(regular[_regular])));
            index = eventFirst ? events[_events] : regular[_regular];
            end = End(index);
            return true;
        }

        /// <summary>Takes the next segment. <paramref name="freed"/>: it was the last regular footage of the camera that may go.</summary>
        public int Take(out bool freed)
        {
            freed = false;
            if (!TryPeek(out _, out int index))
            {
                throw new InvalidOperationException("The stream has nothing more to give.");
            }

            if (_events < events.Length && events[_events] == index)
            {
                _events++;
            }
            else if (_regular < regular.Length && regular[_regular] == index)
            {
                _regular++;
                freed = --Camera.Regular == 0;
            }
            else
            {
                _young++;
            }

            if (Remaining != long.MaxValue)
            {
                Remaining -= segments[sorted[index].Input].SizeBytes;
            }

            return index;
        }

        private long End(int index) => AddCapped(sorted[index].Start, segments[sorted[index].Input].Duration.Ticks);
    }
}
