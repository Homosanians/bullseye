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
/// segment is more than twice as old as the oldest other segment. Event footage never holds more than half of the
/// stream's budget: the oldest of the rest is treated as ordinary footage. The newest hour of a sub stream is never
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
        long Now);

    private sealed record SpaceOutcome(List<(int Index, DeletionReason Reason)> Taken, IReadOnlyList<StreamBudget> Streams);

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
        if (kept > input.Limit)
        {
            Victims?[] victims = Candidates(input, budgets, figures);
            var queue = new PriorityQueue<Victims, (long End, int Key)>();

            // First, each stream over its own budget gives up what it holds over it, oldest footage first.
            foreach (Victims? stream in victims)
            {
                if (stream is not null && stream.Remaining > 0 && stream.TryPeek(out long end, out _))
                {
                    queue.Enqueue(stream, (end, stream.Key));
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

                queue.Clear();
                foreach (Victims? stream in victims)
                {
                    if (stream is not null && (stream.Key & 1) == (int)role)
                    {
                        stream.Remaining = long.MaxValue;
                        if (stream.TryPeek(out long end, out _))
                        {
                            queue.Enqueue(stream, (end, stream.Key));
                        }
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

        return new SpaceOutcome(taken, streams);
    }

    private static void Drain(
        PriorityQueue<Victims, (long End, int Key)> queue,
        SpaceInput input,
        ref Int128 kept,
        DeletionReason reason,
        List<(int Index, DeletionReason Reason)> taken,
        Dictionary<(string, StreamRole), long> takenBytes)
    {
        while (kept > input.Limit && queue.TryDequeue(out Victims? stream, out _))
        {
            int index = stream.Take();
            long size = input.Segments[input.Sorted[index].Input].SizeBytes;
            kept -= size;
            taken.Add((index, reason));
            (string, StreamRole) id = (stream.CameraId, stream.Stream);
            takenBytes[id] = takenBytes.GetValueOrDefault(id) + size;
            if (stream.TryPeek(out long end, out _))
            {
                queue.Enqueue(stream, (end, stream.Key));
            }
        }
    }

    /// <summary>
    /// For every stream with rows in the snapshot, the order its footage may go in. Applies the event cap, which turns the
    /// oldest event footage beyond half the budget into ordinary footage, and leaves out what may not go.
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
                victims[key] = StreamVictims(input, key, camera, role, from, to, budget, figure);
            }

            from = to;
        }

        return victims;
    }

    private static Victims StreamVictims(SpaceInput input, int key, string camera, StreamRole role, int from, int to, StreamBudget budget, StreamFigure figure)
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

        // Event footage holds at most half of the budget; the oldest beyond that ages out like the rest.
        Int128 held = figure.EventBytes is { } measured ? Math.Max(measured, (long)eventBytes) : eventBytes;
        long cap = budget.BudgetBytes / 2;
        int demoted = 0;
        while (held > cap && demoted < events.Count)
        {
            int index = events[demoted++];
            sorted[index].Meta &= ~EventBit;
            held -= segments[sorted[index].Input].SizeBytes;
        }

        if (demoted > 0)
        {
            regular.AddRange(events.GetRange(0, demoted));
            regular.Sort();
            events.RemoveRange(0, demoted);
        }

        return new Victims(key, camera, role, [.. regular], [.. events], segments, sorted, input.Now)
        {
            Remaining = Math.Max(0, budget.UsedBytes - budget.BudgetBytes),
        };
    }

    /// <summary>The footage of one stream that may go, in the order it goes: oldest first, event footage deferred.</summary>
    private sealed class Victims(int key, string camera, StreamRole stream, int[] regular, int[] events, IReadOnlyList<RecordedSegment> segments, Segment[] sorted, long now)
    {
        private int _regular;
        private int _events;

        public int Key { get; } = key;

        public string CameraId { get; } = camera;

        public StreamRole Stream { get; } = stream;

        /// <summary>How many more bytes the stream may give up.</summary>
        public long Remaining { get; set; }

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
                return false;
            }

            // The oldest event segment goes first only when it is more than twice as old as the oldest other segment.
            bool eventFirst = hasEvents && (!hasRegular || now - End(events[_events]) > 2 * (now - End(regular[_regular])));
            index = eventFirst ? events[_events] : regular[_regular];
            end = End(index);
            return true;
        }

        public int Take()
        {
            if (!TryPeek(out _, out int index))
            {
                throw new InvalidOperationException("The stream has nothing more to give.");
            }

            if (_events < events.Length && events[_events] == index)
            {
                _events++;
            }
            else
            {
                _regular++;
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
