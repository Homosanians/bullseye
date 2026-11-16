using System.Diagnostics;
using System.Globalization;
using Bullseye.Control.Domain.SmartSearch;
using Bullseye.Control.Host.SmartSearch;
using Bullseye.Control.Host.Store;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// 1g Task 18: the index's costs the plan's reviews left to measure, timed on the machine that runs them (CI's unit stage leaves
/// Category=Measurement out; <c>tools/gate/measure-1g.sh bench</c> runs them): Pack's memory peak, the older hours read from SQLite past
/// the resident cap, the camera hours behind the not-searched spans over a month, and the saved filter's best cosine per object. Each
/// records its figures through <see cref="BenchOutput"/> and checks one only when the owner's figure for it is in the environment: none is
/// guessed here.
/// </summary>
public sealed class VectorIndexMeasurementTests : IDisposable
{
    private const string Module = "smart_search";
    private const string Model = "siglip2-b16-224";
    private const int Dim = 768;

    private readonly LogsHarness _logs = new();

    public void Dispose() => _logs.Dispose();

    private static DateTimeOffset At(double minute) => LogsHarness.Start.AddMinutes(minute);

    private static float[] UnitVector(Random random)
    {
        float[] vector = new float[Dim];
        for (int d = 0; d < Dim; d++)
        {
            vector[d] = (float)(random.NextDouble() - 0.5);
        }

        double norm = Math.Sqrt(vector.Sum(value => (double)value * value));
        for (int d = 0; d < Dim; d++)
        {
            vector[d] = (float)(vector[d] / norm);
        }

        return vector;
    }

    private static string Id(int n) => n.ToString("D26", CultureInfo.InvariantCulture);

    /// <summary>
    /// A segment packs when its dead rows reach a quarter of its slots: the live rows are copied into fresh chunks while the old ones are
    /// still held, so for that moment the index takes up to twice its rows. The cap's evictions take the oldest rows, whole chunks that
    /// are dropped without a pack; scattered removals (the events purge, a re-index's Refresh) are what pack. Measured as the bytes the
    /// removal that packs allocates against the heap the index held before it, removing every fourth owner in batches of 1,000.
    /// </summary>
    [Fact]
    [Trait("Category", "Measurement")]
    public void Pack_peak_against_the_resident_rows()
    {
        const int rows = 100_000, batch = 1_000;
        var random = new Random(3);
        long before = GC.GetTotalMemory(forceFullCollection: true);
        var index = new QuantizedVectorIndex(long.MaxValue);
        for (int n = 0; n < rows; n++)
        {
            index.Add(Row(n, random));
        }

        long held = GC.GetTotalMemory(forceFullCollection: true) - before;
        long most = 0;
        int packs = 0;
        int[] scattered = [.. Enumerable.Range(0, rows).Where(n => n % 4 == 0)];
        for (int start = 0; start < scattered.Length; start += batch)
        {
            string[] owners = [.. scattered.Skip(start).Take(batch).Select(Id)];
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            index.Remove(QuantizedVectorIndex.ObjectOwner, owners);
            long took = GC.GetAllocatedBytesForCurrentThread() - allocated;
            if (took > held / 8)
            {
                packs++;
            }

            most = Math.Max(most, took);
        }

        GC.KeepAlive(index);
        double peak = (held + most) / (double)held;
        BenchOutput.Record("pack_peak", ("rows", rows), ("held_mib", held / 1048576.0), ("pack_alloc_mib", most / 1048576.0), ("peak_ratio", peak), ("packs", packs));
        Assert.True(packs > 0, "no removal packed the segment");
        Within("BULLSEYE_PACK_PEAK_RATIO", peak, "peak ratio");
    }

    /// <summary>
    /// A query whose time reaches before the resident cap reads the older rows from SQLite: its time and how many rows it read, with
    /// 20,000 rows in memory and 80,000 past the cap (a box past its first month of a busy camera set).
    /// </summary>
    [Fact]
    [Trait("Category", "Measurement")]
    public void Old_hours_read_past_the_cap()
    {
        const int rows = 100_000, resident = 20_000;
        var random = new Random(7);
        Fill(rows, cameras: 8, random, minutesApart: 1);
        var search = new VectorSearch(_logs.Database, Module, () => true, QuantizedVectorIndex.BytesPerRow(Dim) * resident);
        float[] query = UnitVector(random);
        long build = Stopwatch.GetTimestamp();
        search.Query(new VectorQuery(query, Model, "1", null, At(rows - 10), At(rows), 10));
        double buildMs = Stopwatch.GetElapsedTime(build).TotalMilliseconds;

        var hot = new List<double>();
        var cold = new List<double>();
        for (int run = 0; run < 10; run++)
        {
            long started = Stopwatch.GetTimestamp();
            search.Query(new VectorQuery(query, Model, "1", null, At(rows - resident + 100), At(rows), 100));
            hot.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            started = Stopwatch.GetTimestamp();
            search.Query(new VectorQuery(query, Model, "1", null, At(0), At(rows), 100));
            cold.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }

        int read = search.ColdRowsRead;
        BenchOutput.Record("old_hours", ("rows", rows), ("resident_rows", search.ResidentRows), ("cold_rows_read", read), ("build_ms", buildMs),
            ("hot_p50_ms", Percentile(hot, 0.5)), ("cold_p50_ms", Percentile(cold, 0.5)), ("cold_p95_ms", Percentile(cold, 0.95)));
        Assert.True(read > 0, "the query past the cap read no row from the database");
        Within("BULLSEYE_OLD_HOURS_MS", Percentile(cold, 0.95), "cold p95 ms");
    }

    /// <summary>
    /// The not-searched spans of a search over a month (a model's vectors not read by the sentence): the camera hours come from the
    /// in-memory index, 8 cameras, 30 days, a row every 3 minutes a camera.
    /// </summary>
    [Fact]
    [Trait("Category", "Measurement")]
    public void Not_searched_hours_over_a_month()
    {
        const int cameras = 8, days = 30, everyMinutes = 3;
        int rows = days * 24 * 60 / everyMinutes * cameras;
        var random = new Random(13);
        var index = new QuantizedVectorIndex(long.MaxValue);
        for (int n = 0; n < rows; n++)
        {
            DateTimeOffset at = At(n / cameras * everyMinutes);
            index.Add(new VectorRow("object", Id(n), "cam" + (n % cameras), Model, "1", at, at, at, UnitVector(random)));
        }

        var times = new List<double>();
        int hours = 0;
        for (int run = 0; run < 20; run++)
        {
            long started = Stopwatch.GetTimestamp();
            hours = index.Hours(Model, "1", null, At(0), At(days * 24 * 60)).Count;
            times.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }

        BenchOutput.Record("not_searched_hours", ("rows", rows), ("camera_hours", hours), ("p50_ms", Percentile(times, 0.5)), ("p95_ms", Percentile(times, 0.95)));
        Assert.Equal(cameras * days * 24, hours);
        Within("BULLSEYE_NOT_SEARCHED_MS", Percentile(times, 0.95), "p95 ms");
    }

    /// <summary>
    /// A saved filter's <c>describes</c> condition over a long span asks each candidate object's best cosine (D14), one read of its rows
    /// a candidate: its time an object, over 5,000 objects of 3 crops each.
    /// </summary>
    [Fact]
    [Trait("Category", "Measurement")]
    public void Saved_filter_best_cosine_per_object()
    {
        const int objects = 5_000, crops = 3;
        var random = new Random(17);
        Fill(objects * crops, cameras: 8, random, minutesApart: 1, cropsPerObject: crops);
        var search = new VectorSearch(_logs.Database, Module, () => true);
        float[] query = UnitVector(random);
        long started = Stopwatch.GetTimestamp();
        int scored = 0;
        for (int n = 0; n < objects; n++)
        {
            if (search.BestOf(Id(n), query, Model, "1") is not null)
            {
                scored++;
            }
        }

        double total = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        BenchOutput.Record("saved_filter", ("objects", objects), ("scored", scored), ("total_ms", total), ("per_object_ms", total / objects));
        Assert.Equal(objects, scored);
        Within("BULLSEYE_SAVED_FILTER_MS", total / objects, "ms an object");
    }

    private static VectorRow Row(int n, Random random)
    {
        DateTimeOffset at = At(n);
        return new VectorRow("object", Id(n), "cam" + (n % 8), Model, "1", at, at, at, UnitVector(random));
    }

    /// <summary>Objects and their image vectors straight into the logs database, in one transaction.</summary>
    private void Fill(int rows, int cameras, Random random, int minutesApart, int cropsPerObject = 1)
    {
        using Microsoft.Data.Sqlite.SqliteConnection connection = _logs.Database.Connect();
        using Microsoft.Data.Sqlite.SqliteTransaction transaction = connection.BeginTransaction();
        using Microsoft.Data.Sqlite.SqliteCommand objects = connection.CreateCommand();
        objects.Transaction = transaction;
        objects.CommandText = "INSERT OR IGNORE INTO objects (id, camera_id, source, label, start_ms, updated_ms) VALUES ($id, $camera, 'server_analytics', 'person', $at, $at)";
        Microsoft.Data.Sqlite.SqliteParameter objectId = objects.Parameters.Add("$id", Microsoft.Data.Sqlite.SqliteType.Text);
        Microsoft.Data.Sqlite.SqliteParameter camera = objects.Parameters.Add("$camera", Microsoft.Data.Sqlite.SqliteType.Text);
        Microsoft.Data.Sqlite.SqliteParameter objectAt = objects.Parameters.Add("$at", Microsoft.Data.Sqlite.SqliteType.Integer);
        using Microsoft.Data.Sqlite.SqliteCommand vectors = connection.CreateCommand();
        vectors.Transaction = transaction;
        vectors.CommandText = """
            INSERT INTO embeddings (id, owner_kind, owner_id, module, kind, model, model_version, dim, vector, created_ms)
            VALUES ($id, 'object', $owner, $module, 'image', $model, '1', $dim, $vector, $at)
            """;
        Microsoft.Data.Sqlite.SqliteParameter vectorId = vectors.Parameters.Add("$id", Microsoft.Data.Sqlite.SqliteType.Text);
        Microsoft.Data.Sqlite.SqliteParameter owner = vectors.Parameters.Add("$owner", Microsoft.Data.Sqlite.SqliteType.Text);
        vectors.Parameters.AddWithValue("$module", Module);
        vectors.Parameters.AddWithValue("$model", Model);
        vectors.Parameters.AddWithValue("$dim", Dim);
        Microsoft.Data.Sqlite.SqliteParameter vector = vectors.Parameters.Add("$vector", Microsoft.Data.Sqlite.SqliteType.Blob);
        Microsoft.Data.Sqlite.SqliteParameter vectorAt = vectors.Parameters.Add("$at", Microsoft.Data.Sqlite.SqliteType.Integer);
        for (int n = 0; n < rows; n++)
        {
            int owned = n / cropsPerObject;
            long at = At(n * minutesApart).ToUnixTimeMilliseconds();
            objectId.Value = Id(owned);
            camera.Value = "cam" + (owned % cameras);
            objectAt.Value = at;
            objects.ExecuteNonQuery();
            vectorId.Value = "v" + Id(n);
            owner.Value = Id(owned);
            vector.Value = EmbeddingVectors.Encode(UnitVector(random));
            vectorAt.Value = at;
            vectors.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    private static double Percentile(List<double> values, double share)
    {
        List<double> sorted = [.. values.Order()];
        return sorted[Math.Min(sorted.Count - 1, (int)(sorted.Count * share))];
    }

    /// <summary>Checks a figure against the owner's own, when <paramref name="variable"/> holds one.</summary>
    private static void Within(string variable, double value, string what)
    {
        string? figure = Environment.GetEnvironmentVariable(variable);
        if (figure is not null)
        {
            Assert.True(value <= double.Parse(figure, CultureInfo.InvariantCulture), $"{what} {value:F2} is over {variable}={figure}.");
        }
    }
}

/// <summary>The Measurement tests' figures, a line <c>BENCH name key=value …</c> each, appended to <c>BULLSEYE_BENCH_OUT</c> when it is set.</summary>
internal static class BenchOutput
{
    private static readonly Lock Gate = new();

    public static void Record(string name, params (string Key, double Value)[] figures)
    {
        string? path = Environment.GetEnvironmentVariable("BULLSEYE_BENCH_OUT");
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        string line = "BENCH " + name + string.Concat(figures.Select(figure => string.Create(CultureInfo.InvariantCulture, $" {figure.Key}={figure.Value:0.###}")));
        lock (Gate)
        {
            File.AppendAllText(path, line + Environment.NewLine);
        }
    }
}
