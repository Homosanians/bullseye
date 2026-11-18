using System.Text.Json;
using Bullseye.Control.Domain.SmartSearch;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.SmartSearch;

/// <summary>One of an object's image vectors, with the model and version that made it and whether it was read from the sub stream.</summary>
public sealed record ObjectCrop(string Model, string ModelVersion, float[] Vector, bool FromSub);

/// <summary>
/// The image vectors of one module (its objects' crops and its scenes, <c>embeddings</c> kind <c>image</c>) searched by vector (1g D12):
/// a <see cref="QuantizedVectorIndex"/> of the newest rows, and the older hours read from the database.
/// <list type="bullet">
/// <item><b>Off costs nothing.</b> The index is built on the first query while the module is on, never before; while it is off a query
/// answers nothing, and the index is dropped at the first call that finds it off.</item>
/// <item><b>Built newest first</b> until the resident cap is reached; every older row is then read from the database by the queries
/// whose time reaches before <see cref="QuantizedVectorIndex.ResidentFrom"/> (and, for scenes, whose span reaches into theirs).</item>
/// <item><b>Kept current</b> by its writers: <see cref="Refresh"/> after an owner's vectors were written or changed (an ingest, a
/// re-index, a scene extended), <see cref="Remove"/> after its owners were deleted (the events purge), <see cref="Swept"/> after the
/// scene sweep. A call made while the index is not built does nothing: the build reads the database as it is then.</item>
/// <item>An owner whose rows are partly held and partly older scores once, by its best row of either.</item>
/// </list>
/// Safe for use from several threads at once; a build and the writers' calls are serialised, so no interleaving leaves a row behind.
/// </summary>
/// <param name="module">The module whose vectors these are, by its manifest id (core code never names one).</param>
/// <param name="moduleOn">Whether the module is on now: on for a camera or globally, licensed, its models present.</param>
public sealed class VectorSearch(LogDatabase logs, string module, Func<bool> moduleOn, long residentBytes = QuantizedVectorIndex.DefaultResidentBytes)
{
    private const string Kind = SceneStore.VectorKind;

    /// <summary>The <c>embeddings.stream</c> of a vector read from the sub stream; any other (or none) is the main stream's.</summary>
    private const string SubStream = "sub";

    /// <summary>A row with its owner's camera and span: an object's camera through <c>objects</c>, a scene's through <c>smart_search_scenes</c>.</summary>
    private const string RowSelect = """
        SELECT e.owner_kind, e.owner_id, coalesce(o.camera_id, s.camera_id), e.model, e.model_version, e.created_ms,
               coalesce(s.from_ms, e.created_ms), coalesce(s.to_ms, e.created_ms), e.vector
        FROM embeddings e
        LEFT JOIN objects o ON e.owner_kind = 'object' AND o.id = e.owner_id
        LEFT JOIN smart_search_scenes s ON e.owner_kind = 'scene' AND s.id = e.owner_id
        """;

    private readonly string _module = string.IsNullOrEmpty(module) ? throw new ArgumentException("A module id is needed.", nameof(module)) : module;
    private readonly Lock _gate = new();
    private QuantizedVectorIndex? _index;
    private int _builds;
    private int _coldRowsRead;

    /// <summary>The module whose vectors these are, by its manifest id.</summary>
    public string Module => _module;

    /// <summary>Whether the index is in memory.</summary>
    public bool IsBuilt => Volatile.Read(ref _index) is not null;

    /// <summary>How many times the index was built.</summary>
    public int Builds => Volatile.Read(ref _builds);

    /// <summary>The rows in memory.</summary>
    public int ResidentRows => Volatile.Read(ref _index)?.Rows ?? 0;

    /// <summary>How many rows the last query read from the database: those older than the index holds.</summary>
    public int ColdRowsRead => Volatile.Read(ref _coldRowsRead);

    /// <summary>The module's figure of the rows in memory (a gauge, its manifest's metrics), <see cref="ResidentRows"/>, read by the AI load.</summary>
    public const string ResidentRowsFigure = "index_rows";

    /// <summary>The query's best owners, best first, from the index and the older hours; none while the module is off.</summary>
    /// <exception cref="ArgumentException">The query vector is empty, not finite, or of another length than its model's rows.</exception>
    public IReadOnlyList<RankedOwner> Query(VectorQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        float[] q = QuantizedVectorIndex.Unit(query.Vector, nameof(query));
        if (QuantizedVectorIndex.IsZero(q))
        {
            return [];
        }

        QuantizedVectorIndex index;
        lock (_gate)
        {
            if (!moduleOn())
            {
                Drop();
                return [];
            }

            index = _index ??= Build();
        }

        // The int8 scores pick the candidates; the answer's scores, which its words are read from, are float32. An int8 score is within
        // about 0.005 of the float one, so the best twice k (at least k + RescoreMargin) are held and scored again, and the best k answered.
        var ranking = new VectorRanking(Math.Max(query.K * 2, query.K + RescoreMargin), query.Owners);
        DateTimeOffset? residentFrom = index.Scan(query, q, ranking);
        Volatile.Write(ref _coldRowsRead, residentFrom is { } line ? ReadOlder(query, [q], line, ranking) : 0);
        return Rescore(query, [q], ranking.Top());
    }

    /// <summary>
    /// The query's best owners of each kind, best first and scored in float, each kind with its very best and the spread of its scores in the
    /// query's cameras and time, whatever the other conditions say (<see cref="ScopedRanking"/>); none while the module is off. An owner's
    /// rows count once, by its best.
    /// </summary>
    /// <exception cref="ArgumentException">The query vector is empty, not finite, or of another length than its model's rows.</exception>
    public IReadOnlyList<KindAnswer> QueryByKind(VectorQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        float[] q = QuantizedVectorIndex.Unit(query.Vector, nameof(query));
        if (QuantizedVectorIndex.IsZero(q) || Index() is not { } index)
        {
            return [];
        }

        var ranking = new ScopedRanking(Math.Max(query.K * 2, query.K + RescoreMargin), query.Owners);
        DateTimeOffset? residentFrom = index.Scan(query, q, ranking);
        Volatile.Write(ref _coldRowsRead, residentFrom is { } line ? ReadOlder(query, [q], line, ranking) : 0);
        VectorQuery whole = query with { K = Math.Max(query.K, RelativeFloor.BestFew) };
        return
        [
            .. ranking.Kinds.Order(StringComparer.Ordinal).Select(kind => new KindAnswer(
                kind, ranking.Spread(kind), Rescore(query, [q], ranking.Best(kind)), Rescore(whole, [q], ranking.Top(kind)))),
        ];
    }

    /// <summary>
    /// The objects most like an example, by its own crops (<paramref name="crops"/>, of the query's model and version): each crop is compared
    /// separately and an owner scores its best pair, never a mean of either side's. Objects only, and never the example itself, which
    /// neither answers nor counts as the best (<see cref="ExampleSink"/>); so too any object outside <paramref name="allowed"/>, when given.
    /// Rows of either stream are compared. Null while the module is off or no crop can be compared.
    /// </summary>
    /// <exception cref="ArgumentException">A crop is empty, not finite, or of another length than its model's rows.</exception>
    public KindAnswer? QueryByExample(VectorQuery query, IReadOnlyList<IReadOnlyList<float>> crops, string example, IReadOnlySet<string>? allowed = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(crops);
        ArgumentNullException.ThrowIfNull(example);
        float[][] qs = [.. crops.Select(crop => QuantizedVectorIndex.Unit(crop, nameof(crops))).Where(q => !QuantizedVectorIndex.IsZero(q))];
        if (qs.Length == 0 || Index() is not { } index)
        {
            return null;
        }

        var ranking = new ScopedRanking(Math.Max(query.K * 2, query.K + RescoreMargin), query.Owners);
        var sink = new ExampleSink(ranking, example, QuantizedVectorIndex.ObjectOwner, allowed);
        DateTimeOffset? line = null;
        foreach (float[] q in qs)
        {
            // The resident line only rises: rows between two scans' lines are read twice at worst, and an owner keeps its best.
            if (index.Scan(query, q, sink) is { } held && (line is null || held > line))
            {
                line = held;
            }
        }

        Volatile.Write(ref _coldRowsRead, line is { } older ? ReadOlder(query, qs, older, sink) : 0);
        VectorQuery whole = query with { K = Math.Max(query.K, RelativeFloor.BestFew) };
        const string Objects = QuantizedVectorIndex.ObjectOwner;
        return new KindAnswer(Objects, ranking.Spread(Objects), Rescore(query, qs, ranking.Best(Objects)), Rescore(whole, qs, ranking.Top(Objects)));
    }

    /// <summary>
    /// An object's own image vectors, of every model and version it has them of, newest first, read whether the module is on or not and
    /// whatever a search's time; none when it has none.
    /// </summary>
    public IReadOnlyList<ObjectCrop> CropsOf(string objectId)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        var crops = new List<ObjectCrop>();
        using SqliteConnection connection = logs.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT model, model_version, vector, stream FROM embeddings INDEXED BY embeddings_by_owner
            WHERE owner_kind = 'object' AND owner_id = $id AND kind = $kind AND module = $module
            ORDER BY created_ms DESC, id;
            """;
        command.Parameters.AddWithValue("$id", objectId);
        command.Parameters.AddWithValue("$kind", Kind);
        command.Parameters.AddWithValue("$module", _module);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            crops.Add(new ObjectCrop(reader.GetString(0), reader.GetString(1), EmbeddingVectors.Decode((byte[])reader.GetValue(2)),
                !reader.IsDBNull(3) && reader.GetString(3) == SubStream));
        }

        return crops;
    }

    /// <summary>
    /// The models and versions the module's vectors are of, held in the index (built now if it is not); none while the module is off. Rows
    /// older than the resident cap are not looked at: a version held only there is not named.
    /// </summary>
    public IReadOnlyList<(string Model, string ModelVersion)> Pairs() => Index()?.Pairs() ?? [];

    /// <summary>The camera hours of the vectors of one model and version in the index (<see cref="QuantizedVectorIndex.Hours"/>); none while the module is off.</summary>
    public IReadOnlySet<(string Camera, long HourMs)> Hours(string model, string modelVersion, IReadOnlyCollection<string>? cameras, DateTimeOffset from, DateTimeOffset to) =>
        Index()?.Hours(model, modelVersion, cameras, from, to) ?? new HashSet<(string, long)>();

    private QuantizedVectorIndex? Index()
    {
        lock (_gate)
        {
            if (!moduleOn())
            {
                Drop();
                return null;
            }

            return _index ??= Build();
        }
    }

    /// <summary>How many candidates beyond k are scored again in float, at least.</summary>
    public const int RescoreMargin = 10;

    /// <summary>
    /// The candidates scored again in float32 from their stored vectors (their rows of the query's model, version, cameras and time), each
    /// by its best row; the best <see cref="VectorQuery.K"/> of them, best first. A candidate whose rows went meanwhile is not answered.
    /// </summary>
    public IReadOnlyList<RankedOwner> Rescore(VectorQuery query, IReadOnlyList<RankedOwner> candidates)
    {
        ArgumentNullException.ThrowIfNull(query);
        return Rescore(query, [QuantizedVectorIndex.Unit(query.Vector, nameof(query))], candidates);
    }

    /// <summary>As the public one, each row scored against every query vector: an owner keeps its best pair.</summary>
    private IReadOnlyList<RankedOwner> Rescore(VectorQuery query, float[][] qs, IReadOnlyList<RankedOwner> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        qs = [.. qs.Where(q => !QuantizedVectorIndex.IsZero(q))];
        if (candidates.Count == 0 || qs.Length == 0)
        {
            return [];
        }

        var ranking = new VectorRanking(query.K);
        using SqliteConnection connection = logs.Connect();
        using SqliteCommand command = connection.CreateCommand();
        string cameras = query.Cameras is null ? string.Empty : " AND camera IN (SELECT value FROM json_each($cameras))";
        command.CommandText = $"""
            SELECT * FROM (
                SELECT 'object' AS owner_kind, e.owner_id, o.camera_id AS camera, e.created_ms AS at_ms, e.vector, e.dim
                FROM embeddings e INDEXED BY embeddings_by_owner JOIN objects o ON o.id = e.owner_id
                WHERE e.owner_kind = 'object' AND e.owner_id IN (SELECT value FROM json_each($objects)) AND e.kind = $kind
                    AND e.module = $module AND e.model = $model AND e.model_version = $version AND e.created_ms >= $from AND e.created_ms <= $to
                UNION ALL
                SELECT 'scene', e.owner_id, s.camera_id, s.from_ms, e.vector, e.dim
                FROM embeddings e INDEXED BY embeddings_by_owner JOIN smart_search_scenes s ON s.id = e.owner_id
                WHERE e.owner_kind = 'scene' AND e.owner_id IN (SELECT value FROM json_each($scenes)) AND e.kind = $kind
                    AND e.module = $module AND e.model = $model AND e.model_version = $version AND s.from_ms <= $to AND s.to_ms >= $from)
            WHERE 1 = 1{cameras};
            """;
        command.Parameters.AddWithValue("$objects", JsonSerializer.Serialize(candidates.Where(c => c.OwnerKind == QuantizedVectorIndex.ObjectOwner).Select(c => c.OwnerId)));
        command.Parameters.AddWithValue("$scenes", JsonSerializer.Serialize(candidates.Where(c => c.OwnerKind == QuantizedVectorIndex.SceneOwner).Select(c => c.OwnerId)));
        command.Parameters.AddWithValue("$kind", Kind);
        command.Parameters.AddWithValue("$module", _module);
        command.Parameters.AddWithValue("$model", query.Model);
        command.Parameters.AddWithValue("$version", query.ModelVersion);
        command.Parameters.AddWithValue("$from", query.From.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$to", query.To.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$cameras", JsonSerializer.Serialize(query.Cameras ?? []));
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (reader.GetInt32(5) == qs[0].Length)
            {
                Offer(ranking, qs, reader);
            }
        }

        return ranking.Top();
    }

    /// <summary>
    /// Offers a row of <c>(owner_kind, owner_id, camera, at_ms, vector, dim)</c> once per query vector, the row decoded once: the sink keeps
    /// an owner's best.
    /// </summary>
    private static void Offer(IScoreSink sink, float[][] qs, SqliteDataReader reader)
    {
        string kind = reader.GetString(0), owner = reader.GetString(1), camera = reader.GetString(2);
        long at = reader.GetInt64(3);
        float[] row = QuantizedVectorIndex.Unit(EmbeddingVectors.Decode((byte[])reader.GetValue(4)), "row");
        foreach (float[] q in qs)
        {
            sink.Offer(kind, owner, camera, Dot(q, row), at);
        }
    }

    /// <summary>
    /// The cosine of a unit query and a stored vector, in float32: the one computation of a score from a stored vector, which the filters'
    /// <c>bullseye_cosine</c> (<see cref="FilterSqlFunctions"/>) calls as well, so a <c>describes</c> condition's two forms see the same number.
    /// </summary>
    internal static float Cosine(float[] q, byte[] vector) => Dot(q, QuantizedVectorIndex.Unit(EmbeddingVectors.Decode(vector), "row"));

    private static float Dot(float[] q, float[] row)
    {
        float score = 0;
        for (int n = 0; n < q.Length; n++)
        {
            score += q[n] * row[n];
        }

        return score;
    }

    /// <summary>
    /// The cosine of two stored vectors (the <c>embeddings.vector</c> encoding), the query brought to unit length as <see cref="Query"/> brings
    /// it; null when either cannot be read, either is all zeros, or their lengths differ.
    /// </summary>
    public static double? CosineOfStored(byte[]? vector, byte[]? query)
    {
        if (vector is null || query is null || vector.Length != query.Length)
        {
            return null;
        }

        try
        {
            float[] q = QuantizedVectorIndex.Unit(EmbeddingVectors.Decode(query), nameof(query));
            return QuantizedVectorIndex.IsZero(q) ? null : Cosine(q, vector);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// The best float32 score of one object's image vectors of the query's model and version (its best crop, never an average; 1g D3), as
    /// <see cref="Rescore"/> scores a candidate; null when it has none. Read whether the module is on or not: a filter's in-memory form asks it
    /// of a stored read, as its query form asks the database.
    /// </summary>
    public double? BestOf(string objectId, IReadOnlyList<float> query, string model, string modelVersion)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        var asked = new VectorQuery(query, model, modelVersion, null, DateTimeOffset.MinValue, DateTimeOffset.MaxValue, 1);
        IReadOnlyList<RankedOwner> scored = Rescore(asked, [new RankedOwner(QuantizedVectorIndex.ObjectOwner, objectId, string.Empty, 0, DateTimeOffset.MinValue)]);
        return scored.Count > 0 ? scored[0].Score : null;
    }

    /// <summary>
    /// Reads these owners' rows again from the database, after they were written or changed, and puts them in the index in place of the
    /// ones it held, in one step (a query never sees the owners missing); nothing while the index is not built.
    /// </summary>
    public void Refresh(string ownerKind, IReadOnlyCollection<string> ownerIds)
    {
        ArgumentNullException.ThrowIfNull(ownerKind);
        ArgumentNullException.ThrowIfNull(ownerIds);
        lock (_gate)
        {
            if (Current() is not { } index || ownerIds.Count == 0)
            {
                return;
            }

            var rows = new List<VectorRow>();
            using SqliteConnection connection = logs.Connect();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = $"""
                {RowSelect}
                WHERE e.owner_kind = $ownerKind AND e.owner_id IN (SELECT value FROM json_each($owners)) AND e.kind = $kind AND e.module = $module;
                """;
            command.Parameters.AddWithValue("$ownerKind", ownerKind);
            command.Parameters.AddWithValue("$owners", JsonSerializer.Serialize(ownerIds));
            command.Parameters.AddWithValue("$kind", Kind);
            command.Parameters.AddWithValue("$module", _module);
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (Row(reader) is { } row)
                {
                    rows.Add(row);
                }
            }

            index.Replace(ownerKind, ownerIds, rows);
        }
    }

    /// <summary>Drops these owners' rows, after they were deleted.</summary>
    public void Remove(string ownerKind, IReadOnlyCollection<string> ownerIds)
    {
        ArgumentNullException.ThrowIfNull(ownerKind);
        ArgumentNullException.ThrowIfNull(ownerIds);
        lock (_gate)
        {
            Current()?.Remove(ownerKind, ownerIds);
        }
    }

    /// <summary>
    /// Drops the index when the module has gone off: called when the settings or the cameras change, so an index of a module switched
    /// off (whose data may then be deleted) is never kept until its next use.
    /// </summary>
    public void Recheck()
    {
        lock (_gate)
        {
            Current();
        }
    }

    /// <summary>
    /// After a scene sweep: its scenes are gone; its objects lost the vectors older than the cutoff but may keep newer ones, so theirs are read again.
    /// </summary>
    public void Swept(SceneSweepResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        Remove(QuantizedVectorIndex.SceneOwner, result.Scenes);
        Refresh(QuantizedVectorIndex.ObjectOwner, result.ObjectOwners);
    }

    /// <summary>The index when it is built and the module still on; dropped and null when the module has gone off.</summary>
    private QuantizedVectorIndex? Current()
    {
        if (_index is null)
        {
            return null;
        }

        if (!moduleOn())
        {
            Drop();
            return null;
        }

        return _index;
    }

    private void Drop() => Volatile.Write(ref _index, null);

    /// <summary>Reads the module's rows newest first until the cap is reached: every row not read is older than what the index holds.</summary>
    private QuantizedVectorIndex Build()
    {
        var index = new QuantizedVectorIndex(residentBytes);
        using SqliteConnection connection = logs.Connect();
        using SqliteCommand command = connection.CreateCommand();
        // Through embeddings_by_kind backwards, so the rows come newest first without a sort and the read stops at the cap.
        command.CommandText = $"""
            {RowSelect.Replace("FROM embeddings e", "FROM embeddings e INDEXED BY embeddings_by_kind", StringComparison.Ordinal)}
            WHERE e.kind = $kind AND e.module = $module
            ORDER BY e.created_ms DESC;
            """;
        command.Parameters.AddWithValue("$kind", Kind);
        command.Parameters.AddWithValue("$module", _module);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (Row(reader) is { } row)
            {
                index.Add(row);
                if (index.ResidentFrom is not null)
                {
                    break;
                }
            }
        }

        Interlocked.Increment(ref _builds);
        return index;
    }

    /// <summary>
    /// Scores the rows before <paramref name="line"/> from the database: objects whose moment is in the query's time, and scenes whose span
    /// meets it. Returns how many rows it read.
    /// </summary>
    private int ReadOlder(VectorQuery query, float[][] qs, DateTimeOffset line, IScoreSink ranking)
    {
        long from = query.From.ToUnixTimeMilliseconds(), to = query.To.ToUnixTimeMilliseconds(), before = line.ToUnixTimeMilliseconds();
        using SqliteConnection connection = logs.Connect();
        using SqliteCommand command = connection.CreateCommand();
        // Objects by their moment, only when the time reaches before the line; scenes by their span.
        command.CommandText = (from < before ? OlderObjects(query.Cameras is not null) + " UNION ALL " : string.Empty)
            + OlderScenes(query.Cameras is not null) + ";";
        command.Parameters.AddWithValue("$module", _module);
        command.Parameters.AddWithValue("$kind", Kind);
        command.Parameters.AddWithValue("$from", from);
        command.Parameters.AddWithValue("$to", to);
        command.Parameters.AddWithValue("$before", before);
        command.Parameters.AddWithValue("$model", query.Model);
        command.Parameters.AddWithValue("$version", query.ModelVersion);
        command.Parameters.AddWithValue("$cameras", JsonSerializer.Serialize(query.Cameras ?? []));
        int read = 0;
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (reader.GetInt32(5) != qs[0].Length)
            {
                continue;
            }

            read++;
            Offer(ranking, qs, reader);
        }

        return read;
    }

    /// <summary>
    /// The objects' rows before the line (<c>$before</c>) whose moment is in the query's time, through <c>embeddings_by_module_time</c>: a
    /// range on the moment, so a row outside it is never read.
    /// </summary>
    internal static string OlderObjects(bool cameras) => $"""
        SELECT * FROM (
            SELECT 'object' AS owner_kind, e.owner_id, o.camera_id AS camera, e.created_ms AS at_ms, e.vector, e.dim
            FROM embeddings e INDEXED BY embeddings_by_module_time JOIN objects o ON o.id = e.owner_id
            WHERE e.module = $module AND e.owner_kind = 'object' AND e.kind = $kind AND e.created_ms >= $from AND e.created_ms <= $to
                AND e.created_ms < $before AND e.model = $model AND e.model_version = $version)
        WHERE 1 = 1{(cameras ? " AND camera IN (SELECT value FROM json_each($cameras))" : string.Empty)}
        """;

    /// <summary>
    /// The scenes before the line (<c>$before</c>, by when each was made, which is its vector's <c>created_ms</c>) whose span meets the
    /// query's time, driven from <c>smart_search_scenes_by_end</c>: a range on the end, so a scene that ended before the query's time is
    /// never read, and a scene's vector is fetched only once the scene is chosen (through <c>embeddings_by_owner</c>; a CROSS JOIN, so the planner keeps that order).
    /// The line, the model and the version are the vector's own (as for the objects): what the scene was searched by is its vector, so a
    /// scene row never disagrees with what is read (1g Task 12).
    /// </summary>
    internal static string OlderScenes(bool cameras) => $"""
        SELECT 'scene' AS owner_kind, s.id, s.camera_id AS camera, s.from_ms AS at_ms, e.vector, e.dim
        FROM smart_search_scenes s INDEXED BY smart_search_scenes_by_end
        CROSS JOIN embeddings e INDEXED BY embeddings_by_owner ON e.owner_kind = 'scene' AND e.owner_id = s.id AND e.kind = $kind
        WHERE s.to_ms >= $from AND s.from_ms <= $to AND e.created_ms < $before AND e.model = $model AND e.model_version = $version
            AND e.module = $module{(cameras ? " AND s.camera_id IN (SELECT value FROM json_each($cameras))" : string.Empty)}
        """;

    /// <summary>A row of <see cref="RowSelect"/>; null when its owner is gone (a vector the purge is about to take).</summary>
    private static VectorRow? Row(SqliteDataReader reader) => reader.IsDBNull(2)
        ? null
        : new VectorRow(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(5)),
            DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6)),
            DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(7)),
            EmbeddingVectors.Decode((byte[])reader.GetValue(8)));
}
