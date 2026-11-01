namespace Bullseye.Control.Domain.SystemHealth;

/// <summary>How fine a series is: 5 s points for an hour, 1-minute points for a day, 5-minute points for a week.</summary>
public enum Tier
{
    Fine,
    Minute,
    FiveMinutes,
}

/// <summary>One point of a series; a null value means the figure was not read.</summary>
public readonly record struct MetricPoint(long UnixMs, double? Value);

/// <summary>
/// The system figures over time, in memory: a fine ring fed every sample, a minute ring folded from it
/// at each wall-clock minute, and a five-minute ring folded from the minutes. Losses and pressure fold
/// to their worst point, everything else to its mean; null points are ignored, and a bucket with only
/// nulls is null. Times arrive as arguments. Thread-safe.
/// </summary>
public sealed class MetricHistory
{
    public const int FineCapacity = 720;
    public const int MinuteCapacity = 1440;
    public const int FiveMinuteCapacity = 2016;

    private const long MinuteMs = 60_000;
    private const long FiveMinutesMs = 300_000;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Ring> _fine = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Ring> _minute = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Ring> _fiveMinutes = new(StringComparer.Ordinal);
    private readonly Bucket _openMinute = new(MinuteMs);
    private readonly Bucket _openFiveMinutes = new(FiveMinutesMs);

    /// <summary>Raised, outside the lock, with a closed minute's start and its value per key.</summary>
    public event Action<long, IReadOnlyDictionary<string, double?>>? MinuteClosed;

    /// <summary>Every key with a point in any tier.</summary>
    public IEnumerable<string> Keys
    {
        get
        {
            lock (_gate)
            {
                return _fine.Keys.Union(_minute.Keys).Union(_fiveMinutes.Keys).ToArray();
            }
        }
    }

    /// <summary>Adds a sample. Known keys absent from it get a null point; the first sample of a later minute closes the open one.</summary>
    public void Add(long unixMs, IReadOnlyDictionary<string, double?> values)
    {
        (long Start, Dictionary<string, double?> Values)? closed = null;
        lock (_gate)
        {
            long bucket = Bucket.IndexOf(unixMs, MinuteMs);
            if (_openMinute.IsOpen && bucket > _openMinute.Index)
            {
                closed = _openMinute.Close();
                AppendMinute(closed.Value.Start, closed.Value.Values);
            }

            foreach (string key in values.Keys)
            {
                if (!_fine.ContainsKey(key))
                {
                    _fine[key] = new Ring(FineCapacity);
                }
            }

            _openMinute.OpenAt(Math.Max(bucket, _openMinute.Index));
            foreach ((string key, Ring ring) in _fine)
            {
                double? value = values.TryGetValue(key, out double? v) ? v : null;
                ring.Append(new MetricPoint(unixMs, value));
                _openMinute.Fold(key, value);
            }
        }

        if (closed is { } minute)
        {
            MinuteClosed?.Invoke(minute.Start, minute.Values);
        }
    }

    /// <summary>Puts a persisted minute back into the minute ring and folds it into the five-minute ring, without raising <see cref="MinuteClosed"/>.</summary>
    public void LoadMinute(long unixMs, IReadOnlyDictionary<string, double?> values)
    {
        lock (_gate)
        {
            AppendMinute(Bucket.IndexOf(unixMs, MinuteMs) * MinuteMs, values);
        }
    }

    /// <summary>The points of one series with a time after <paramref name="sinceUnixMs"/>, oldest first; empty for an unknown key.</summary>
    public IReadOnlyList<MetricPoint> Read(string key, Tier tier, long sinceUnixMs)
    {
        lock (_gate)
        {
            return RingsOf(tier).TryGetValue(key, out Ring? ring) ? ring.After(sinceUnixMs) : [];
        }
    }

    /// <summary>Drops every series whose key matches, from every tier and from the open buckets.</summary>
    public void Forget(Func<string, bool> drop)
    {
        lock (_gate)
        {
            foreach (Dictionary<string, Ring> rings in new[] { _fine, _minute, _fiveMinutes })
            {
                foreach (string key in rings.Keys.Where(drop).ToArray())
                {
                    rings.Remove(key);
                }
            }

            _openMinute.Forget(drop);
            _openFiveMinutes.Forget(drop);
        }
    }

    private Dictionary<string, Ring> RingsOf(Tier tier) => tier switch
    {
        Tier.Fine => _fine,
        Tier.Minute => _minute,
        Tier.FiveMinutes => _fiveMinutes,
        _ => throw new ArgumentOutOfRangeException(nameof(tier), tier, null),
    };

    private void AppendMinute(long start, IReadOnlyDictionary<string, double?> values)
    {
        long bucket = Bucket.IndexOf(start, FiveMinutesMs);
        if (_openFiveMinutes.IsOpen && bucket > _openFiveMinutes.Index)
        {
            (long fiveStart, Dictionary<string, double?> fiveValues) = _openFiveMinutes.Close();
            AppendTo(_fiveMinutes, FiveMinuteCapacity, fiveStart, fiveValues);
        }

        AppendTo(_minute, MinuteCapacity, start, values);
        _openFiveMinutes.OpenAt(Math.Max(bucket, _openFiveMinutes.Index));
        foreach ((string key, double? value) in values)
        {
            _openFiveMinutes.Fold(key, value);
        }
    }

    private static void AppendTo(Dictionary<string, Ring> rings, int capacity, long unixMs, IReadOnlyDictionary<string, double?> values)
    {
        foreach ((string key, double? value) in values)
        {
            if (!rings.TryGetValue(key, out Ring? ring))
            {
                ring = new Ring(capacity);
                rings[key] = ring;
            }

            ring.Append(new MetricPoint(unixMs, value));
        }
    }

    /// <summary>The points of one wall-clock bucket being folded, per key.</summary>
    private sealed class Bucket(long lengthMs)
    {
        private readonly Dictionary<string, Fold> _folds = new(StringComparer.Ordinal);

        public long Index { get; private set; } = long.MinValue;

        public bool IsOpen => Index != long.MinValue;

        public static long IndexOf(long unixMs, long lengthMs) => unixMs >= 0 ? unixMs / lengthMs : ((unixMs + 1) / lengthMs) - 1;

        public void OpenAt(long index) => Index = index;

        public void Fold(string key, double? value)
        {
            Fold fold = _folds.GetValueOrDefault(key);
            if (value is double v)
            {
                fold = new Fold(fold.Sum + v, fold.Count + 1, fold.Count == 0 ? v : Math.Max(fold.Max, v));
            }

            _folds[key] = fold;
        }

        public (long Start, Dictionary<string, double?> Values) Close()
        {
            var values = new Dictionary<string, double?>(_folds.Count, StringComparer.Ordinal);
            foreach ((string key, Fold fold) in _folds)
            {
                values[key] = fold.Count == 0 ? null : SeriesKey.FoldsToMax(key) ? fold.Max : fold.Sum / fold.Count;
            }

            long start = Index * lengthMs;
            _folds.Clear();
            Index = long.MinValue;
            return (start, values);
        }

        public void Forget(Func<string, bool> drop)
        {
            foreach (string key in _folds.Keys.Where(drop).ToArray())
            {
                _folds.Remove(key);
            }
        }
    }

    private readonly record struct Fold(double Sum, int Count, double Max);

    /// <summary>A fixed-capacity ring of points that grows its array up to the capacity, so idle keys stay small.</summary>
    private sealed class Ring(int capacity)
    {
        private MetricPoint[] _items = new MetricPoint[Math.Min(capacity, 16)];
        private int _head;
        private int _count;

        public void Append(MetricPoint point)
        {
            if (_count == _items.Length && _count < capacity)
            {
                var grown = new MetricPoint[Math.Min(capacity, _items.Length * 2)];
                for (int i = 0; i < _count; i++)
                {
                    grown[i] = _items[(_head + i) % _items.Length];
                }

                _items = grown;
                _head = 0;
            }

            if (_count < _items.Length)
            {
                _items[(_head + _count) % _items.Length] = point;
                _count++;
            }
            else
            {
                _items[_head] = point;
                _head = (_head + 1) % _items.Length;
            }
        }

        public List<MetricPoint> After(long sinceUnixMs)
        {
            var points = new List<MetricPoint>();
            for (int i = 0; i < _count; i++)
            {
                MetricPoint point = _items[(_head + i) % _items.Length];
                if (point.UnixMs > sinceUnixMs)
                {
                    points.Add(point);
                }
            }

            return points;
        }
    }
}
