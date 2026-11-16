using System.Security.Cryptography;
using System.Text;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.SmartSearch;

/// <summary>
/// The encoded queries of smart search (1g D11), <c>smart_search_text_vectors</c> in <c>logs.sqlite</c>: a text's vector by the
/// SHA-256 of the text as given (the text itself is never stored), the model and its version. At most <see cref="Capacity"/> rows;
/// a new one pushes out the least recently used, a read counting as a use. A saved filter's text is read from here, so it never needs
/// the worker again while its row is kept. May be used from several threads at once.
/// </summary>
public sealed class TextVectorCache(LogDatabase database, TimeProvider time)
{
    /// <summary>One kept vector of a text: the model and version that read it, and the vector as stored.</summary>
    public sealed record KeptTextVector(string Model, string ModelVersion, byte[] Vector);

    /// <summary>The most rows kept (D11), a constant of the plan, not a setting.</summary>
    public const int Capacity = 1000;

    /// <summary>The key of a text: the hex SHA-256 of its UTF-8 bytes.</summary>
    public static string HashOf(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>The vector of <paramref name="text"/> by that model and version, marking it used now; null when it is not kept.</summary>
    public float[]? Get(string text, string model, string modelVersion)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(modelVersion);
        string hash = HashOf(text);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE smart_search_text_vectors SET last_used_ms = $now WHERE text_hash = $hash AND model = $model AND model_version = $version
                RETURNING vector;
                """;
            command.Parameters.AddWithValue("$now", time.GetUtcNow().ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$hash", hash);
            command.Parameters.AddWithValue("$model", model);
            command.Parameters.AddWithValue("$version", modelVersion);
            using SqliteDataReader reader = command.ExecuteReader();
            return reader.Read() ? EmbeddingVectors.Decode((byte[])reader.GetValue(0)) : null;
        });
    }

    /// <summary>
    /// Every kept vector of <paramref name="text"/>, one per model and version, as stored (what a filter's <c>describes</c> condition reads,
    /// 1g D14); none when it was never read or is no longer kept. Marks them used at most once per <see cref="TouchEvery"/>: a live filter
    /// reads its sentence on every read event, and keeps it kept by doing so without a write each time.
    /// </summary>
    public IReadOnlyList<KeptTextVector> Kept(string text)
    {
        string hash = HashOf(text);
        DateTimeOffset now = time.GetUtcNow();
        if (_kept.TryGetValue(hash, out var held) && now - held.Touched < TouchEvery)
        {
            return held.Rows;
        }

        long generation = Volatile.Read(ref _generation);
        IReadOnlyList<KeptTextVector> rows = database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE smart_search_text_vectors SET last_used_ms = $now WHERE text_hash = $hash
                RETURNING model, model_version, vector;
                """;
            command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$hash", hash);
            using SqliteDataReader reader = command.ExecuteReader();
            var read = new List<KeptTextVector>();
            while (reader.Read())
            {
                read.Add(new KeptTextVector(reader.GetString(0), reader.GetString(1), (byte[])reader.GetValue(2)));
            }

            return (IReadOnlyList<KeptTextVector>)[.. read.OrderBy(row => row.Model, StringComparer.Ordinal).ThenBy(row => row.ModelVersion, StringComparer.Ordinal)];
        });

        // A Put since the read began may have changed what is kept: then the answer is not held, and the next read asks again.
        if (_kept.Count >= Capacity)
        {
            _kept.Clear();
        }

        if (Volatile.Read(ref _generation) == generation)
        {
            _kept[hash] = (rows, now);
        }

        return rows;
    }

    /// <summary>How often a kept vector read by <see cref="Kept"/> is marked used, at most.</summary>
    public static readonly TimeSpan TouchEvery = TimeSpan.FromMinutes(1);

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (IReadOnlyList<KeptTextVector> Rows, DateTimeOffset Touched)> _kept =
        new(StringComparer.Ordinal);

    private long _generation;

    /// <summary>Keeps the vector of <paramref name="text"/> by that model and version, replacing one kept before, then holds the cap.</summary>
    public void Put(string text, string model, string modelVersion, IReadOnlyList<float> vector)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(modelVersion);
        ArgumentNullException.ThrowIfNull(vector);
        string hash = HashOf(text);
        byte[] bytes = EmbeddingVectors.Encode(vector);
        Interlocked.Increment(ref _generation);
        _kept.Clear();
        database.Write((connection, transaction) =>
        {
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO smart_search_text_vectors (text_hash, model, model_version, dim, vector, last_used_ms)
                    VALUES ($hash, $model, $version, $dim, $vector, $now)
                    ON CONFLICT (text_hash, model, model_version) DO UPDATE SET dim = excluded.dim, vector = excluded.vector, last_used_ms = excluded.last_used_ms;
                    """;
                command.Parameters.AddWithValue("$hash", hash);
                command.Parameters.AddWithValue("$model", model);
                command.Parameters.AddWithValue("$version", modelVersion);
                command.Parameters.AddWithValue("$dim", vector.Count);
                command.Parameters.AddWithValue("$vector", bytes);
                command.Parameters.AddWithValue("$now", time.GetUtcNow().ToUnixTimeMilliseconds());
                command.ExecuteNonQuery();
            }

            using SqliteCommand trim = connection.CreateCommand();
            trim.Transaction = transaction;
            trim.CommandText = """
                DELETE FROM smart_search_text_vectors WHERE rowid IN (
                    SELECT rowid FROM smart_search_text_vectors ORDER BY last_used_ms, rowid
                    LIMIT max(0, (SELECT COUNT(*) FROM smart_search_text_vectors) - $capacity));
                """;
            trim.Parameters.AddWithValue("$capacity", Capacity);
            return trim.ExecuteNonQuery();
        });

        // Before and after the write: no read that overlaps it holds what it saw.
        Interlocked.Increment(ref _generation);
        _kept.Clear();
    }

    /// <summary>How many vectors are kept.</summary>
    public int Count()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM smart_search_text_vectors;";
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }
}
