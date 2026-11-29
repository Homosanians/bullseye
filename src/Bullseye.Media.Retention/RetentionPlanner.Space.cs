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
/// <item>The footage of removed cameras goes, oldest first across them, before anything of a camera that is still there: a removed camera
/// has no budget, so all it holds is over it.</item>
/// <item>The oldest footage of every stream over its own budget goes, each stream giving up at most what it holds over
/// its budget, the streams merged oldest first (ties: the lower camera id, main before sub), until the limit is met.</item>
/// <item>If the limit is still not met, because the rates moved, footage goes oldest first across cameras, every main
/// stream before any sub stream.</item>
/// </list>
/// <para>
/// Within a stream, protected event footage (<see cref="EventFootageRules"/>) goes last, after all of the stream's other
/// footage: in days mode the event footage younger than its stream's days, in share mode the event footage within the stream's cap
/// (the oldest beyond it counts as regular footage). It is paid for from its own stream, and deleting it raises
/// <see cref="RetentionAlertKind.EventTargetNotMet"/>. With the mode off, or for a stream the quality leaves out, event footage is
/// regular footage. A removed camera's footage is never protected: it goes first for space, its newest hour included. The newest hour of
/// the sub stream of a camera that is still there is never deleted for space. Locked and held footage, and the segment being written (never in a snapshot), are never taken.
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
        long Now);

    private sealed record SpaceOutcome(List<(int Index, DeletionReason Reason)> Taken, IReadOnlyList<StreamBudget> Streams, IReadOnlyList<RetentionAlert> Alerts);

    private struct StreamStats
    {
        public Int128 Used;
        public Int128 Expired;
        public long Oldest;
        public long NewestEnd;
        public long WindowBytes;
        public long WindowFirst;
        public long WindowCovered;
        public bool Any;
        public bool HasWindow;

        /// <summary>The start of the stream's window (<see cref="SpaceBudgets.WindowStart"/>), in ticks; set before the first segment.</summary>
        public long WindowFrom;

        public void Observe(long start, long end, long size)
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
            if (end > WindowFrom)
            {
                WindowBytes += size;
                WindowCovered += Math.Max(0, end - start);
                WindowFirst = HasWindow ? Math.Min(WindowFirst, start) : start;
                HasWindow = true;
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
                    BytesWindow = stats.WindowBytes,
                    SpanWindow = stats.HasWindow ? TimeSpan.FromTicks(Math.Clamp(input.Now - stats.WindowFirst, 0, input.Now - stats.WindowFrom)) : TimeSpan.Zero,
                    CoveredWindow = TimeSpan.FromTicks(Math.Clamp(stats.WindowCovered, 0, input.Now - stats.WindowFrom)),
                    OldestUtc = Utc(stats.Oldest),
                    NewestEndUtc = Utc(stats.NewestEnd),
                });
            }
        }

        SpaceBudgetResult budgets = SpaceBudgets.Compute(figures, input.Policy, input.Limit, Utc(input.Now));
        var taken = new List<(int Index, DeletionReason Reason)>();
        var takenBytes = new Dictionary<(string, StreamRole), long>();
        if (kept > input.Limit)
        {
            Victims?[] victims = Candidates(input, budgets, figures);
            var queue = new PriorityQueue<Victims, Rank>();

            // First the footage of removed cameras, which has no budget, oldest first across them; then each stream of a camera that is
            // still there over its own budget gives up what it holds over it, oldest footage first.
            foreach (bool removed in (bool[])[true, false])
            {
                foreach (Victims? stream in victims)
                {
                    if (stream is not null && stream.Removed == removed && stream.Remaining > 0)
                    {
                        stream.Offer(queue, 0);
                    }
                }

                Drain(queue, input, ref kept, DeletionReason.OverBudget, taken, takenBytes);
                Victims.Clear(queue);
            }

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

        // Protected event footage that went: what is still marked after the caps turned the rest into regular footage.
        IEnumerable<int> protectedTaken = taken.Select(item => item.Index).Where(index => (input.Sorted[index].Meta & EventBit) != 0);
        return new SpaceOutcome(taken, streams, TargetAlerts(input.Segments, input.Sorted, input.CameraIds, input.Policy, input.Now, protectedTaken));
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
            int index = stream.Take();
            long size = input.Segments[input.Sorted[index].Input].SizeBytes;
            kept -= size;
            taken.Add((index, reason));
            (string, StreamRole) id = (stream.CameraId, stream.Stream);
            takenBytes[id] = takenBytes.GetValueOrDefault(id) + size;
            stream.Offer(queue, rank.Pass);
        }
    }

    /// <summary>
    /// For every stream with rows in the snapshot, the order its footage may go in. Applies the share caps, which turn the oldest
    /// protected event footage beyond a stream's cap into regular footage, and leaves out what may not go.
    /// </summary>
    private static Victims?[] Candidates(SpaceInput input, SpaceBudgetResult budgets, List<StreamFigure> figures)
    {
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
                victims[key] = StreamVictims(input, key, camera, role, from, to, budget, figure, budgets);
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
        SpaceBudgetResult budgets)
    {
        Segment[] sorted = input.Sorted;
        IReadOnlyList<RecordedSegment> segments = input.Segments;

        // A removed camera has no settings left, so none of its event footage is protected, and it writes no more, so it has no newest
        // hour to keep: its footage goes first for space, all of it.
        bool removed = IsRemoved(input.Policy, camera);

        // The newest hour of the sub stream of a camera that is still there stays: a segment that ends inside it is not offered.
        long newestEnd = figure.NewestEndUtc?.UtcTicks ?? input.Stats[key].NewestEnd;
        long protectedFrom = role == StreamRole.Sub && !removed ? newestEnd - SubMinimum.Ticks : long.MaxValue;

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

        // In share mode the protected event footage holds at most the stream's cap; the oldest beyond it ages out like the rest.
        int demoted = 0;
        if (removed)
        {
            demoted = events.Count;
        }
        else if (settings.EventMode == EventFootageMode.Share)
        {
            (long mainCap, long subCap) = EventFootageRules.ShareCaps(
                settings,
                budgets.Find(camera, StreamRole.Main)?.BudgetBytes ?? 0,
                budgets.Find(camera, StreamRole.Sub)?.BudgetBytes ?? 0);
            long cap = role == StreamRole.Main ? mainCap : subCap;
            Int128 held = figure.EventBytes is { } measured ? Math.Max(measured, (long)eventBytes) : eventBytes;
            while (held > cap && demoted < events.Count)
            {
                held -= segments[sorted[events[demoted++]].Input].SizeBytes;
            }
        }

        if (demoted > 0)
        {
            foreach (int index in events.GetRange(0, demoted))
            {
                sorted[index].Meta &= ~EventBit;
            }

            regular.AddRange(events.GetRange(0, demoted));
            regular.Sort();
            events.RemoveRange(0, demoted);
        }

        return new Victims(key, camera, role, [.. regular], [.. events], segments, sorted)
        {
            Removed = removed,
            Remaining = Math.Max(0, budget.UsedBytes - budget.BudgetBytes),
        };
    }

    /// <summary>
    /// Whether a camera was removed: the configuration that runs does not have it. Its footage has no budget and no newest hour kept, and
    /// goes first for space. With no list of configured cameras, none is.
    /// </summary>
    public static bool IsRemoved(RetentionPolicy policy, string camera) =>
        policy.ConfiguredCameras is { } configured && !configured.Contains(camera);

    /// <summary>
    /// The footage of one stream that may go, in the order it goes: its regular footage oldest first, then its protected event footage
    /// (<paramref name="events"/>) oldest first, once the stream has nothing else to give.
    /// </summary>
    private sealed class Victims(
        int key,
        string camera,
        StreamRole stream,
        int[] regular,
        int[] events,
        IReadOnlyList<RecordedSegment> segments,
        Segment[] sorted)
    {
        private int _regular;
        private int _events;

        public int Key { get; } = key;

        public string CameraId { get; } = camera;

        public StreamRole Stream { get; } = stream;

        /// <summary>The stream's camera was removed: its footage goes before that of any camera that is still there.</summary>
        public bool Removed { get; init; }

        /// <summary>How many more bytes the stream may give up.</summary>
        public long Remaining { get; set; }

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

            if (_regular < regular.Length)
            {
                index = regular[_regular];
            }
            else if (_events < events.Length)
            {
                // Protected event footage, last, once the stream has nothing else to give.
                index = events[_events];
            }
            else
            {
                return false;
            }

            end = AddCapped(sorted[index].Start, segments[sorted[index].Input].Duration.Ticks);
            return true;
        }

        public int Take()
        {
            if (!TryPeek(out _, out int index))
            {
                throw new InvalidOperationException("The stream has nothing more to give.");
            }

            if (_regular < regular.Length)
            {
                _regular++;
            }
            else
            {
                _events++;
            }

            if (Remaining != long.MaxValue)
            {
                Remaining -= segments[sorted[index].Input].SizeBytes;
            }

            return index;
        }
    }
}
