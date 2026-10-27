namespace Bullseye.Control.Domain.Events;

/// <summary>What happened to a folded event.</summary>
public enum PulseChange
{
    Started,
    Ended,
}

/// <summary>An event to start or to end. <paramref name="At"/> is the first pulse's time for a start, the last pulse's time plus the end timeout for an end.</summary>
public sealed record PulseAction(PulseChange Change, string Source, string Kind, string Key, DateTimeOffset At);

/// <summary>
/// Folds the pulses of one camera (a message for each occurrence, with no start and no end) into events: pulses of one
/// (source, kind, key) are one event until its end timeout passes with no new pulse, so a busy scene is one event, not
/// hundreds. One folder per camera; it is not thread safe.
/// </summary>
public sealed class PulseFolder
{
    /// <summary>The most events a folder holds open. A camera that names a new key in every message is not allowed to grow it without end.</summary>
    public const int MaxOpen = 128;

    private readonly Dictionary<(string Source, string Kind, string Key), Open> _open = [];

    /// <summary>How many events are open.</summary>
    public int Count => _open.Count;

    /// <summary>How many pulses were not folded because <see cref="MaxOpen"/> events were open.</summary>
    public long Refused { get; private set; }

    /// <summary>When the first open event ends if no pulse comes; null when none is open.</summary>
    public DateTimeOffset? NextEnd => _open.Count == 0 ? null : _open.Values.Min(open => open.Last + open.EndAfter);

    /// <summary>One pulse at <paramref name="at"/>. Returns what to do now, in order: the end of an event the pulse came too late for, then the start of a new one.</summary>
    public IReadOnlyList<PulseAction> Pulse(string source, string kind, string key, DateTimeOffset at, TimeSpan endAfter)
    {
        ArgumentException.ThrowIfNullOrEmpty(source);
        ArgumentException.ThrowIfNullOrEmpty(kind);
        ArgumentException.ThrowIfNullOrEmpty(key);
        var identity = (source, kind, key);
        if (_open.TryGetValue(identity, out Open? existing))
        {
            if (at < existing.Last + existing.EndAfter)
            {
                existing.Last = at > existing.Last ? at : existing.Last;
                existing.EndAfter = endAfter;
                return [];
            }

            _open[identity] = new Open(at, endAfter);
            return
            [
                new PulseAction(PulseChange.Ended, source, kind, key, existing.Last + existing.EndAfter),
                new PulseAction(PulseChange.Started, source, kind, key, at),
            ];
        }

        if (_open.Count >= MaxOpen)
        {
            Refused++;
            return [];
        }

        _open[identity] = new Open(at, endAfter);
        return [new PulseAction(PulseChange.Started, source, kind, key, at)];
    }

    /// <summary>Ends what has been quiet for its end timeout as of <paramref name="now"/>, oldest end first.</summary>
    public IReadOnlyList<PulseAction> Advance(DateTimeOffset now)
    {
        List<PulseAction>? ended = null;
        foreach (((string source, string kind, string key), Open open) in _open)
        {
            DateTimeOffset end = open.Last + open.EndAfter;
            if (now >= end)
            {
                (ended ??= []).Add(new PulseAction(PulseChange.Ended, source, kind, key, end));
            }
        }

        if (ended is null)
        {
            return [];
        }

        foreach (PulseAction action in ended)
        {
            _open.Remove((action.Source, action.Kind, action.Key));
        }

        return [.. ended.OrderBy(action => action.At)];
    }

    /// <summary>True when an event of this identity is open in the folder.</summary>
    public bool IsOpen(string source, string kind, string key) => _open.ContainsKey((source, kind, key));

    /// <summary>Forgets one open event without ending it (its topic said it is gone): the caller closes it itself. False when none was open.</summary>
    public bool End(string source, string kind, string key) => _open.Remove((source, kind, key));

    /// <summary>Forgets every open event without ending it: the caller closes them itself.</summary>
    public void Clear() => _open.Clear();

    private sealed class Open(DateTimeOffset last, TimeSpan endAfter)
    {
        public DateTimeOffset Last { get; set; } = last;

        public TimeSpan EndAfter { get; set; } = endAfter;
    }
}
