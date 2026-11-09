using Bullseye.Media.Retention;

namespace Bullseye.Media.Host;

/// <summary>A kept range that left the event footage set, and until when it still protects: [start, end], open when end is null.</summary>
public readonly record struct DroppedRange(string CameraId, DateTimeOffset Start, DateTimeOffset? End, DateTimeOffset Until);

/// <summary>
/// The kept ranges that recently left the event footage set, for the cameras in Events only: each keeps protecting until the longest hold
/// window has passed since it left, so that a set that comes empty or shrunk (as one sent just after the control plane started might) can
/// cut nothing until a whole hold window has passed without the range coming back. A range that comes back leaves this; one that leaves
/// again starts a new window.
/// <para>
/// Bounded by the distinct ranges that left within a window, never by how many sets were sent: a range is one entry however many sets
/// drop it, and the same range dropped again keeps its first expiry. Past <see cref="MaxRanges"/> entries, each camera's entries are
/// merged into one range over all of them, which protects more, never less. Not thread-safe: the core holds its own lock around it.
/// </para>
/// </summary>
public sealed class DroppedRanges
{
    /// <summary>The most entries kept, as many as one event footage set may hold.</summary>
    public const int MaxRanges = EventFootageSet.MaxRanges;

    private readonly Dictionary<(string Camera, long Start, long End), long> _until = [];
    private readonly int _max;
    private IReadOnlyList<RecordedEvent>? _live;

    public DroppedRanges(IEnumerable<DroppedRange>? start = null, int max = MaxRanges)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);
        _max = max;
        foreach (DroppedRange range in start ?? [])
        {
            _until.TryAdd(Key(range.CameraId, range.Start, range.End), range.Until.UtcTicks);
        }

        Bound();
    }

    /// <summary>How many ranges are held now, expired ones included until the next <see cref="Replaced"/> or <see cref="Live"/>.</summary>
    public int Count => _until.Count;

    /// <summary>
    /// The set <paramref name="old"/> was replaced by <paramref name="next"/> at <paramref name="now"/>: the ranges of the cameras that
    /// <paramref name="holds"/> names that are in the old set and not in the new one are held until <paramref name="until"/>, and every
    /// range of the new set leaves what is held.
    /// </summary>
    public void Replaced(IReadOnlyList<RecordedEvent> old, IReadOnlyList<RecordedEvent> next, Func<string, bool> holds, DateTimeOffset now, DateTimeOffset until)
    {
        ArgumentNullException.ThrowIfNull(old);
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(holds);
        Prune(now.UtcTicks);
        HashSet<(string, long, long)> kept = [.. next.Select(Key)];
        foreach ((string, long, long) key in kept)
        {
            _until.Remove(key);
        }

        foreach (RecordedEvent range in old)
        {
            (string, long, long) key = Key(range);
            if (holds(range.CameraId) && !kept.Contains(key))
            {
                _until.TryAdd(key, until.UtcTicks);
            }
        }

        Bound();
        _live = null;
    }

    /// <summary>The ranges that still protect at <paramref name="now"/>, as the planner reads kept events. The same list until something changes.</summary>
    public IReadOnlyList<RecordedEvent> Live(DateTimeOffset now)
    {
        if (Prune(now.UtcTicks) || _live is null)
        {
            _live = [.. _until.Keys.Select(key => new RecordedEvent(
                key.Camera,
                new DateTimeOffset(key.Start, TimeSpan.Zero),
                key.End == long.MaxValue ? null : new DateTimeOffset(key.End, TimeSpan.Zero),
                Counted: true,
                TimeSpan.Zero,
                TimeSpan.Zero))];
        }

        return _live;
    }

    /// <summary>What is held, for saving beside the set.</summary>
    public IReadOnlyList<DroppedRange> Snapshot() =>
        [.. _until.Select(entry => new DroppedRange(
            entry.Key.Camera,
            new DateTimeOffset(entry.Key.Start, TimeSpan.Zero),
            entry.Key.End == long.MaxValue ? null : new DateTimeOffset(entry.Key.End, TimeSpan.Zero),
            new DateTimeOffset(entry.Value, TimeSpan.Zero)))];

    private static (string Camera, long Start, long End) Key(RecordedEvent range) => Key(range.CameraId, range.StartUtc, range.EndUtc);

    private static (string Camera, long Start, long End) Key(string camera, DateTimeOffset start, DateTimeOffset? end) =>
        (camera, start.UtcTicks, end?.UtcTicks ?? long.MaxValue);

    private bool Prune(long now)
    {
        int before = _until.Count;
        foreach (KeyValuePair<(string Camera, long Start, long End), long> entry in _until.Where(entry => entry.Value <= now).ToList())
        {
            _until.Remove(entry.Key);
        }

        bool changed = _until.Count != before;
        if (changed)
        {
            _live = null;
        }

        return changed;
    }

    /// <summary>Past the bound, each camera's entries become one range over all of them, held until the latest of their expiries.</summary>
    private void Bound()
    {
        if (_until.Count <= _max)
        {
            return;
        }

        var merged = _until
            .GroupBy(entry => entry.Key.Camera, StringComparer.Ordinal)
            .Select(camera => (Key: (camera.Key, camera.Min(entry => entry.Key.Start), camera.Max(entry => entry.Key.End)), Until: camera.Max(entry => entry.Value)))
            .ToList();
        _until.Clear();
        foreach (((string, long, long) key, long until) in merged)
        {
            _until[key] = until;
        }
    }
}
