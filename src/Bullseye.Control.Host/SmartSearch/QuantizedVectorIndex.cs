using System.Numerics;
using System.Runtime.InteropServices;
using Bullseye.Control.Domain.SmartSearch;

namespace Bullseye.Control.Host.SmartSearch;

/// <summary>
/// One vector row of the index (1g D12): its owner (an object or a scene), the owner's camera, the model and version that made it, its
/// time and the span it describes. An object's crop is one moment (<paramref name="From"/> = <paramref name="To"/> = <paramref name="At"/>,
/// the crop's moment, D3); a scene spans from its start to the last moment a still picture extended it (D8).
/// </summary>
/// <param name="At">The row's time, <c>embeddings.created_ms</c>: what the resident cap keeps the newest of.</param>
public sealed record VectorRow(
    string OwnerKind,
    string OwnerId,
    string CameraId,
    string Model,
    string ModelVersion,
    DateTimeOffset At,
    DateTimeOffset From,
    DateTimeOffset To,
    IReadOnlyList<float> Vector);

/// <summary>
/// A ranked question to the index: the query vector, of one model and version (only rows of the same are compared), the cameras (all when
/// null), the time (a row counts when its span meets [<paramref name="From"/>, <paramref name="To"/>]) and how many owners to answer.
/// </summary>
public sealed record VectorQuery(
    IReadOnlyList<float> Vector,
    string Model,
    string ModelVersion,
    IReadOnlyCollection<string>? Cameras,
    DateTimeOffset From,
    DateTimeOffset To,
    int K)
{
    /// <summary>When given, only the owners it admits are ranked: the filter's other conditions, applied before top-k (D15).</summary>
    public Func<string, string, bool>? Owners { get; init; }
}

/// <summary>The vector index of 1g D12: rows in, owners out, an owner scored by its best row (<see cref="VectorRanking"/>).</summary>
public interface IVectorIndex
{
    /// <summary>Adds one row.</summary>
    void Add(VectorRow row);

    /// <summary>Removes every row of these owners of one kind.</summary>
    void Remove(string ownerKind, IReadOnlyCollection<string> ownerIds);

    /// <summary>The query's best owners, best first.</summary>
    IReadOnlyList<RankedOwner> Query(VectorQuery query);
}

/// <summary>
/// The in-memory index of 1g D12 (Task 1 V7: brute force, not <c>sqlite-vec</c>). Rows are kept per (model, version), each vector as int8
/// with its own scale (its largest component maps to 127), and scored by a brute-force dot product against the query in float: both are
/// unit vectors, so the dot is the cosine. A scan skips, before any arithmetic, the rows outside the asked cameras and time, and whole
/// chunks whose time is outside it.
/// <para>
/// <b>The resident cap.</b> The rows held take at most <c>residentBytes</c>, each counted at its vector, <see cref="RowOverhead"/> and its
/// owner id's string (camera ids are held once each): 894 bytes a SigLIP 2 row of 768 dimensions (896 measured), so a million take about 850 MiB. Past it the oldest rows go, and <see cref="ResidentFrom"/> rises to just after them: a row is held
/// exactly when its time is at or after it, and a row older than it is never taken. The caller reads the rows before it from the database
/// (<see cref="VectorSearch"/>).
/// </para>
/// Safe for use from several threads at once.
/// </summary>
public sealed class QuantizedVectorIndex(long residentBytes = QuantizedVectorIndex.DefaultResidentBytes) : IVectorIndex
{
    /// <summary>
    /// The memory the rows may take by default: 256 MiB, about 300,000 SigLIP 2 rows, a month of a busy box's crops and scenes. A
    /// constant (no setting holds it): the owner confirms it with Task 18's measurements.
    /// </summary>
    public const long DefaultResidentBytes = 256L * 1024 * 1024;

    /// <summary>The owner kinds of <c>embeddings</c>.</summary>
    public const string ObjectOwner = "object", SceneOwner = "scene";

    /// <summary>What a row takes besides its vector and its owner id: the scale (4), the time and span (24), the owner and camera references (16), and its kind and liveness (2).</summary>
    public const int RowOverhead = 4 + 24 + 16 + 2;

    /// <summary>The length of a global id (1d D30), an object's or a scene's.</summary>
    private const int GlobalIdLength = 26;

    private const int ChunkRows = 1024;

    private readonly Lock _gate = new();
    private readonly Dictionary<(string Model, string Version), Segment> _segments = [];
    private readonly Dictionary<string, string> _cameras = new(StringComparer.Ordinal);

    /// <summary>How many rows each owner has held, so a removal of owners that have none scans nothing.</summary>
    private readonly Dictionary<(bool Scene, string Id), int> _owners = [];
    private long _residentFromMs = long.MinValue;
    private long _bytes;
    private int _rows;
    private int _lastScanned;

    /// <summary>The memory one row of <paramref name="dim"/> dimensions is counted at, its owner's id of <paramref name="ownerIdLength"/> characters (a global id's by default).</summary>
    public static long BytesPerRow(int dim, int ownerIdLength = GlobalIdLength) => dim + RowOverhead + StringBytes(ownerIdLength);

    /// <summary>What a string of <paramref name="length"/> characters takes on the heap: its header and length, its UTF-16 text, rounded to 8.</summary>
    private static long StringBytes(int length) => (22 + (2L * length) + 7) & ~7L;

    private static long RowBytes(int dim, string owner) => dim + RowOverhead + StringBytes(owner.Length);

    /// <summary>The rows held.</summary>
    public int Rows
    {
        get
        {
            lock (_gate)
            {
                return _rows;
            }
        }
    }

    /// <summary>The memory the rows held are counted at.</summary>
    public long Bytes
    {
        get
        {
            lock (_gate)
            {
                return _bytes;
            }
        }
    }

    /// <summary>The time from which every row is held; null while none has had to go.</summary>
    public DateTimeOffset? ResidentFrom
    {
        get
        {
            lock (_gate)
            {
                return _residentFromMs == long.MinValue ? null : DateTimeOffset.FromUnixTimeMilliseconds(_residentFromMs);
            }
        }
    }

    /// <summary>How many rows the last query scored: those of its model and version, cameras and time.</summary>
    public int LastScanned => Volatile.Read(ref _lastScanned);

    /// <inheritdoc/>
    /// <exception cref="ArgumentException">The vector is empty, not finite, or of another length than its model and version's rows.</exception>
    public void Add(VectorRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        float[] unit = Unit(row.Vector, nameof(row));
        lock (_gate)
        {
            AddLocked(row, unit);
        }
    }

    /// <summary>
    /// Replaces every row of these owners of one kind with <paramref name="rows"/>, in one step: a query never sees the owners with no rows
    /// in between.
    /// </summary>
    /// <exception cref="ArgumentException">A row is empty, not finite, or of another length than its model and version's rows.</exception>
    public void Replace(string ownerKind, IReadOnlyCollection<string> ownerIds, IReadOnlyList<VectorRow> rows)
    {
        ArgumentNullException.ThrowIfNull(ownerKind);
        ArgumentNullException.ThrowIfNull(ownerIds);
        ArgumentNullException.ThrowIfNull(rows);
        float[][] units = [.. rows.Select(row => Unit(row.Vector, nameof(rows)))];
        lock (_gate)
        {
            RemoveLocked(ownerKind, ownerIds);
            for (int n = 0; n < rows.Count; n++)
            {
                AddLocked(rows[n], units[n]);
            }
        }
    }

    private void AddLocked(VectorRow row, float[] unit)
    {
        long at = row.At.ToUnixTimeMilliseconds();
        if (at < _residentFromMs)
        {
            return;
        }

        if (!_segments.TryGetValue((row.Model, row.ModelVersion), out Segment? segment))
        {
            segment = new Segment(unit.Length);
            _segments[(row.Model, row.ModelVersion)] = segment;
        }
        else if (segment.Dim != unit.Length)
        {
            throw new ArgumentException($"The rows of {row.Model} {row.ModelVersion} have {segment.Dim} dimensions, not {unit.Length}.", nameof(row));
        }

        // Cameras are few: each id is held once, whatever string the row came with.
        if (!_cameras.TryGetValue(row.CameraId, out string? camera))
        {
            camera = row.CameraId;
            _cameras[camera] = camera;
        }

        bool scene = row.OwnerKind == SceneOwner;
        segment.Append(unit, scene, row.OwnerId, camera, at, row.From.ToUnixTimeMilliseconds(), row.To.ToUnixTimeMilliseconds());
        CollectionsMarshal.GetValueRefOrAddDefault(_owners, (scene, row.OwnerId), out _)++;
        _rows++;
        _bytes += RowBytes(unit.Length, row.OwnerId);
        Evict();
    }

    /// <inheritdoc/>
    public void Remove(string ownerKind, IReadOnlyCollection<string> ownerIds)
    {
        ArgumentNullException.ThrowIfNull(ownerKind);
        ArgumentNullException.ThrowIfNull(ownerIds);
        lock (_gate)
        {
            RemoveLocked(ownerKind, ownerIds);
        }
    }

    private void RemoveLocked(string ownerKind, IReadOnlyCollection<string> ownerIds)
    {
        bool scene = ownerKind == SceneOwner;
        var ids = new HashSet<string>(ownerIds.Where(id => _owners.ContainsKey((scene, id))), StringComparer.Ordinal);
        if (ids.Count == 0)
        {
            return;
        }

        foreach (Segment segment in _segments.Values)
        {
            Kill(segment, (chunk, i) => chunk.Scene[i] == scene && ids.Contains(chunk.Owner[i]));
        }

        Tidy();
    }

    /// <inheritdoc/>
    public IReadOnlyList<RankedOwner> Query(VectorQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        float[] q = Unit(query.Vector, nameof(query));
        if (IsZero(q))
        {
            return [];
        }

        var ranking = new VectorRanking(query.K, query.Owners);
        Scan(query, q, ranking);
        return ranking.Top();
    }

    /// <summary>
    /// Scores the held rows of the query's model and version, cameras and time into <paramref name="ranking"/>; returns the time from
    /// which every row was held while it scanned (<see cref="ResidentFrom"/>), so the caller reads only what is older from the database.
    /// </summary>
    /// <exception cref="ArgumentException">The query is empty, not finite, or of another length than its model and version's rows.</exception>
    public DateTimeOffset? Scan(VectorQuery query, VectorRanking ranking)
    {
        ArgumentNullException.ThrowIfNull(query);
        return Scan(query, Unit(query.Vector, nameof(query)), ranking);
    }

    /// <summary>As <see cref="Scan(VectorQuery, VectorRanking)"/>, with the query's unit vector made once by the caller.</summary>
    internal DateTimeOffset? Scan(VectorQuery query, float[] q, VectorRanking ranking)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(q);
        ArgumentNullException.ThrowIfNull(ranking);
        HashSet<string>? cameras = query.Cameras is null ? null : new HashSet<string>(query.Cameras, StringComparer.Ordinal);
        long from = query.From.ToUnixTimeMilliseconds(), to = query.To.ToUnixTimeMilliseconds();
        int scanned = 0;
        lock (_gate)
        {
            if (_segments.TryGetValue((query.Model, query.ModelVersion), out Segment? segment))
            {
                if (segment.Dim != q.Length)
                {
                    throw new ArgumentException($"The rows of {query.Model} {query.ModelVersion} have {segment.Dim} dimensions, not {q.Length}.", nameof(query));
                }

                foreach (Chunk chunk in segment.Chunks)
                {
                    if (chunk.Live == 0 || chunk.MaxTo < from || chunk.MinFrom > to)
                    {
                        continue;
                    }

                    for (int i = 0; i < chunk.Count; i++)
                    {
                        if (chunk.Dead[i] || chunk.To[i] < from || chunk.From[i] > to || (cameras is not null && !cameras.Contains(chunk.Camera[i])))
                        {
                            continue;
                        }

                        scanned++;
                        float score = Dot(q, chunk.Vectors.AsSpan(i * segment.Dim, segment.Dim)) * chunk.Scale[i];
                        ranking.Offer(chunk.Scene[i] ? SceneOwner : ObjectOwner, chunk.Owner[i], chunk.Camera[i], score, chunk.From[i]);
                    }
                }
            }

            Volatile.Write(ref _lastScanned, scanned);
            return _residentFromMs == long.MinValue ? null : DateTimeOffset.FromUnixTimeMilliseconds(_residentFromMs);
        }
    }

    /// <summary>The models and versions of the rows held, those with a live row only, in name order.</summary>
    public IReadOnlyList<(string Model, string ModelVersion)> Pairs()
    {
        lock (_gate)
        {
            return [.. _segments.Where(segment => segment.Value.Chunks.Any(chunk => chunk.Live > 0)).Select(segment => segment.Key)
                .OrderBy(pair => pair.Model, StringComparer.Ordinal).ThenBy(pair => pair.Version, StringComparer.Ordinal)];
        }
    }

    /// <summary>
    /// The hours (each by its start, in unix milliseconds) of the cameras whose rows of one model and version meet [<paramref name="from"/>,
    /// <paramref name="to"/>]: a scene's every hour it spans, an object's crop the hour of its moment. What a search names as not searched.
    /// </summary>
    public IReadOnlySet<(string Camera, long HourMs)> Hours(string model, string modelVersion, IReadOnlyCollection<string>? cameras, DateTimeOffset from, DateTimeOffset to)
    {
        const long Hour = 3_600_000;
        long fromMs = from.ToUnixTimeMilliseconds(), toMs = to.ToUnixTimeMilliseconds();
        HashSet<string>? asked = cameras is null ? null : new HashSet<string>(cameras, StringComparer.Ordinal);
        var hours = new HashSet<(string, long)>();
        lock (_gate)
        {
            if (!_segments.TryGetValue((model, modelVersion), out Segment? segment))
            {
                return hours;
            }

            foreach (Chunk chunk in segment.Chunks)
            {
                if (chunk.Live == 0 || chunk.MaxTo < fromMs || chunk.MinFrom > toMs)
                {
                    continue;
                }

                for (int i = 0; i < chunk.Count; i++)
                {
                    if (chunk.Dead[i] || chunk.To[i] < fromMs || chunk.From[i] > toMs || (asked is not null && !asked.Contains(chunk.Camera[i])))
                    {
                        continue;
                    }

                    long first = Math.Max(chunk.From[i], fromMs), last = Math.Min(chunk.To[i], toMs);
                    for (long hour = first - (first % Hour); hour <= last; hour += Hour)
                    {
                        hours.Add((chunk.Camera[i], hour));
                    }
                }
            }
        }

        return hours;
    }

    /// <summary>Whether a vector is all zeros: a query of it is close to nothing.</summary>
    internal static bool IsZero(float[] vector) => Array.TrueForAll(vector, value => value == 0f);

    /// <summary>The vector made a unit one, as a copy; all zeros stays all zeros.</summary>
    internal static float[] Unit(IReadOnlyList<float> vector, string name)
    {
        ArgumentNullException.ThrowIfNull(vector, name);
        if (vector.Count == 0)
        {
            throw new ArgumentException("A vector has at least one dimension.", name);
        }

        double norm = 0;
        for (int n = 0; n < vector.Count; n++)
        {
            if (!float.IsFinite(vector[n]))
            {
                throw new ArgumentException("A vector holds finite numbers only.", name);
            }

            norm += (double)vector[n] * vector[n];
        }

        norm = Math.Sqrt(norm);
        var unit = new float[vector.Count];
        for (int n = 0; n < unit.Length; n++)
        {
            unit[n] = norm > 0 ? (float)(vector[n] / norm) : 0f;
        }

        return unit;
    }

    /// <summary>The dot product of a float query and an int8 row (the row's scale is applied by the caller).</summary>
    internal static float Dot(ReadOnlySpan<float> query, ReadOnlySpan<sbyte> row)
    {
        int n = 0;
        float sum = 0;
        if (Vector.IsHardwareAccelerated && row.Length >= Vector<sbyte>.Count)
        {
            int width = Vector<sbyte>.Count, floats = Vector<float>.Count;
            Vector<float> acc = Vector<float>.Zero;
            for (; n <= row.Length - width; n += width)
            {
                Vector.Widen(new Vector<sbyte>(row[n..]), out Vector<short> low, out Vector<short> high);
                Vector.Widen(low, out Vector<int> a, out Vector<int> b);
                Vector.Widen(high, out Vector<int> c, out Vector<int> d);
                acc += Vector.ConvertToSingle(a) * new Vector<float>(query[n..]);
                acc += Vector.ConvertToSingle(b) * new Vector<float>(query[(n + floats)..]);
                acc += Vector.ConvertToSingle(c) * new Vector<float>(query[(n + (2 * floats))..]);
                acc += Vector.ConvertToSingle(d) * new Vector<float>(query[(n + (3 * floats))..]);
            }

            sum = Vector.Sum(acc);
        }

        for (; n < row.Length; n++)
        {
            sum += query[n] * row[n];
        }

        return sum;
    }

    /// <summary>While the rows take more than the cap, the oldest time's rows go, and the held time starts after it.</summary>
    private void Evict()
    {
        if (_bytes <= residentBytes)
        {
            return;
        }

        while (_bytes > residentBytes && _rows > 0)
        {
            long oldest = long.MaxValue;
            foreach (Segment segment in _segments.Values)
            {
                foreach (Chunk chunk in segment.Chunks)
                {
                    if (chunk.Live > 0 && chunk.MinAt < oldest)
                    {
                        oldest = chunk.MinAt;
                    }
                }
            }

            foreach (Segment segment in _segments.Values)
            {
                Kill(segment, (chunk, i) => chunk.At[i] <= oldest, chunk => chunk.MinAt <= oldest);
            }

            _residentFromMs = Math.Max(_residentFromMs, oldest + 1);
        }

        Tidy();
    }

    /// <summary>Kills the live rows <paramref name="dies"/> names, in the chunks <paramref name="look"/> admits (all when null).</summary>
    private void Kill(Segment segment, Func<Chunk, int, bool> dies, Func<Chunk, bool>? look = null)
    {
        foreach (Chunk chunk in segment.Chunks)
        {
            if (chunk.Live == 0 || (look is not null && !look(chunk)))
            {
                continue;
            }

            int killed = 0;
            for (int i = 0; i < chunk.Count; i++)
            {
                if (!chunk.Dead[i] && dies(chunk, i))
                {
                    _bytes -= RowBytes(segment.Dim, chunk.Owner[i]);
                    (bool, string) owner = (chunk.Scene[i], chunk.Owner[i]);
                    if (--CollectionsMarshal.GetValueRefOrNullRef(_owners, owner) == 0)
                    {
                        _owners.Remove(owner);
                    }

                    chunk.Dead[i] = true;
                    chunk.Owner[i] = string.Empty;
                    chunk.Camera[i] = string.Empty;
                    killed++;
                }
            }

            if (killed > 0)
            {
                chunk.Live -= killed;
                _rows -= killed;
                chunk.Measure();
            }
        }
    }

    /// <summary>Drops empty chunks and segments, and packs a segment whose dead rows reach a quarter of its slots.</summary>
    private void Tidy()
    {
        foreach (((string, string) key, Segment segment) in _segments.ToList())
        {
            segment.Chunks.RemoveAll(chunk => chunk.Live == 0 && chunk.Count == ChunkRows);
            int slots = segment.Chunks.Sum(chunk => chunk.Count), live = segment.Chunks.Sum(chunk => chunk.Live);
            if (live == 0)
            {
                _segments.Remove(key);
            }
            else if (slots - live >= Math.Max(ChunkRows, slots / 4))
            {
                segment.Pack();
            }
        }
    }

    /// <summary>The rows of one model and version, in chunks of <see cref="ChunkRows"/> filled in the order they came.</summary>
    private sealed class Segment(int dim)
    {
        public int Dim { get; } = dim;

        public List<Chunk> Chunks { get; private set; } = [];

        public void Append(float[] unit, bool scene, string owner, string camera, long at, long from, long to)
        {
            if (Chunks.Count == 0 || Chunks[^1].Count == ChunkRows)
            {
                Chunks.Add(new Chunk(Dim));
            }

            Chunks[^1].Append(unit, scene, owner, camera, at, from, to);
        }

        /// <summary>Copies the live rows into fresh chunks, so dead ones take no memory.</summary>
        public void Pack()
        {
            var packed = new List<Chunk>();
            foreach (Chunk chunk in Chunks)
            {
                for (int i = 0; i < chunk.Count; i++)
                {
                    if (chunk.Dead[i])
                    {
                        continue;
                    }

                    if (packed.Count == 0 || packed[^1].Count == ChunkRows)
                    {
                        packed.Add(new Chunk(Dim));
                    }

                    packed[^1].CopyFrom(chunk, i);
                }
            }

            Chunks = packed;
        }
    }

    /// <summary>Up to <see cref="ChunkRows"/> rows, column by column, with the bounds of their times and spans.</summary>
    private sealed class Chunk(int dim)
    {
        public readonly sbyte[] Vectors = new sbyte[ChunkRows * dim];
        public readonly float[] Scale = new float[ChunkRows];
        public readonly long[] At = new long[ChunkRows];
        public readonly long[] From = new long[ChunkRows];
        public readonly long[] To = new long[ChunkRows];
        public readonly string[] Owner = new string[ChunkRows];
        public readonly string[] Camera = new string[ChunkRows];
        public readonly bool[] Scene = new bool[ChunkRows];
        public readonly bool[] Dead = new bool[ChunkRows];

        public int Count;
        public int Live;
        public long MinAt = long.MaxValue;
        public long MinFrom = long.MaxValue;
        public long MaxTo = long.MinValue;

        public void Append(float[] unit, bool scene, string owner, string camera, long at, long from, long to)
        {
            int i = Count++;
            float largest = 0;
            foreach (float value in unit)
            {
                largest = Math.Max(largest, Math.Abs(value));
            }

            float scale = largest / 127f;
            Span<sbyte> row = Vectors.AsSpan(i * dim, dim);
            for (int n = 0; n < dim; n++)
            {
                row[n] = scale == 0 ? (sbyte)0 : (sbyte)Math.Clamp(MathF.Round(unit[n] / scale), -127, 127);
            }

            Set(i, scale, scene, owner, camera, at, from, to);
        }

        public void CopyFrom(Chunk other, int j)
        {
            int i = Count++;
            other.Vectors.AsSpan(j * dim, dim).CopyTo(Vectors.AsSpan(i * dim, dim));
            Set(i, other.Scale[j], other.Scene[j], other.Owner[j], other.Camera[j], other.At[j], other.From[j], other.To[j]);
        }

        /// <summary>Works the bounds out again from the live rows, after some died.</summary>
        public void Measure()
        {
            MinAt = MinFrom = long.MaxValue;
            MaxTo = long.MinValue;
            for (int i = 0; i < Count; i++)
            {
                if (!Dead[i])
                {
                    Widen(At[i], From[i], To[i]);
                }
            }
        }

        private void Set(int i, float scale, bool scene, string owner, string camera, long at, long from, long to)
        {
            Scale[i] = scale;
            Scene[i] = scene;
            Owner[i] = owner;
            Camera[i] = camera;
            At[i] = at;
            From[i] = from;
            To[i] = to;
            Live++;
            Widen(at, from, to);
        }

        private void Widen(long at, long from, long to)
        {
            MinAt = Math.Min(MinAt, at);
            MinFrom = Math.Min(MinFrom, from);
            MaxTo = Math.Max(MaxTo, to);
        }
    }
}
