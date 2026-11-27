using Bullseye.Control.Host.Audit;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>What <see cref="AuditStore.List"/> is asked for. Every filter that is null is not applied.</summary>
/// <param name="Actor">The id or the name of the actor, exactly.</param>
/// <param name="BeforeId">The id of the last row of the previous page: the page continues below it.</param>
public sealed record AuditQuery(DateTimeOffset? From, DateTimeOffset? To, string? Actor, string? Action, string? Outcome, string? CameraId, long? BeforeId, int Limit);

/// <summary>One row of the audit log.</summary>
public sealed record StoredAudit(
    long Id,
    DateTimeOffset At,
    string ActorKind,
    string? ActorId,
    string? ActorName,
    string Action,
    string Outcome,
    string? CameraId,
    string? Target,
    string Description,
    int Count,
    string? SourceAddress);

/// <summary>
/// The audit log: <c>audit</c> in <c>logs.sqlite</c>. Rows are appended in batches, one transaction each.
/// Entries with the same fold key within their window become one row whose count grows, also across
/// batches: the row a key was first written to is remembered here, in memory, until its window has passed.
/// </summary>
public sealed class AuditStore(LogDatabase database)
{
    private readonly Lock _folding = new();
    private readonly Dictionary<string, Fold> _folds = new(StringComparer.Ordinal);
    private long _transactions;

    /// <summary>How many batches were committed. A test hook: it is how a test counts transactions.</summary>
    internal long Transactions => Interlocked.Read(ref _transactions);

    /// <summary>A test hook, called at the start of every <see cref="Append"/> (inside its lock).</summary>
    internal Action? BeforeAppend { get; set; }

    /// <summary>A test hook, called after a batch has committed.</summary>
    internal Action? Committed { get; set; }

    /// <summary>Writes the batch in one transaction. An entry without a time of its own is stamped <paramref name="at"/>.</summary>
    public void Append(IReadOnlyList<AuditEntry> batch, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.Count == 0)
        {
            return;
        }

        lock (_folding)
        {
            BeforeAppend?.Invoke();

            // The folds this batch makes or moves; they join the remembered ones only if the batch commits (no copy of the remembered ones).
            Dictionary<string, Fold> next = new(StringComparer.Ordinal);
            database.Write((connection, transaction) =>
            {
                foreach (AuditEntry entry in batch)
                {
                    DateTimeOffset when = entry.At ?? at;
                    if (entry.FoldKey is { } key && (next.TryGetValue(key, out Fold? earlier) || _folds.TryGetValue(key, out earlier)) && when - earlier.First <= earlier.Within && when >= earlier.First && Bump(connection, transaction, earlier.RowId))
                    {
                        continue;
                    }

                    long row = Insert(connection, transaction, entry, when);
                    if (entry.FoldKey is { } newKey && entry.FoldWithin > TimeSpan.Zero)
                    {
                        next[newKey] = new Fold(row, when, entry.FoldWithin);
                    }
                }

                return 0;
            });

            // Windows that have passed are forgotten, so the map does not grow without end.
            foreach ((string key, Fold fold) in next)
            {
                _folds[key] = fold;
            }

            foreach (string key in _folds.Where(pair => at - pair.Value.First > pair.Value.Within).Select(pair => pair.Key).ToList())
            {
                _folds.Remove(key);
            }

            Interlocked.Increment(ref _transactions);
            Committed?.Invoke();
        }
    }

    /// <summary>Rows newest first, by id.</summary>
    public IReadOnlyList<StoredAudit> List(AuditQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        List<string> where = [];
        if (query.From is { } from)
        {
            where.Add("at_ms >= $from");
            command.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
        }

        if (query.To is { } to)
        {
            where.Add("at_ms < $to");
            command.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds());
        }

        if (query.Actor is not null)
        {
            where.Add("(actor_id = $actor OR actor_name = $actor COLLATE NOCASE)");
            command.Parameters.AddWithValue("$actor", query.Actor);
        }

        if (query.Action is not null)
        {
            where.Add("action = $action");
            command.Parameters.AddWithValue("$action", query.Action);
        }

        if (query.Outcome is not null)
        {
            where.Add("outcome = $outcome");
            command.Parameters.AddWithValue("$outcome", query.Outcome);
        }

        if (query.CameraId is not null)
        {
            where.Add("camera_id = $camera");
            command.Parameters.AddWithValue("$camera", query.CameraId);
        }

        if (query.BeforeId is { } before)
        {
            where.Add("id < $before");
            command.Parameters.AddWithValue("$before", before);
        }

        string clause = where.Count == 0 ? string.Empty : "WHERE " + string.Join(" AND ", where) + ' ';
        command.CommandText = $"""
            SELECT id, at_ms, actor_kind, actor_id, actor_name, action, outcome, camera_id, target, description, count, source_address
            FROM audit {clause}ORDER BY id DESC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", Math.Max(0, query.Limit));
        List<StoredAudit> rows = [];
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new StoredAudit(
                reader.GetInt64(0),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.GetString(9),
                reader.GetInt32(10),
                reader.IsDBNull(11) ? null : reader.GetString(11)));
        }

        return rows;
    }

    /// <summary>A test hook, called between two of the purge's writes.</summary>
    internal Action? BetweenPurgeBatches { get; set; }

    /// <summary>How many writes the purge made. A test hook.</summary>
    internal long PurgeWrites => Interlocked.Read(ref _purgeWrites);

    private long _purgeWrites;

    internal int Purge(DateTimeOffset olderThan, int keepAtMost, int batch) => Purge(olderThan, keepAtMost);

    /// <summary>Removes rows older than <paramref name="olderThan"/>, then the oldest beyond <paramref name="keepAtMost"/> rows in all.</summary>
    /// <returns>How many rows went.</returns>
    public int Purge(DateTimeOffset olderThan, int keepAtMost)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(keepAtMost);
        Interlocked.Increment(ref _purgeWrites);
        return database.Write((connection, transaction) =>
        {
            int removed;
            using (SqliteCommand byAge = connection.CreateCommand())
            {
                byAge.Transaction = transaction;
                byAge.CommandText = "DELETE FROM audit WHERE at_ms < $before;";
                byAge.Parameters.AddWithValue("$before", olderThan.ToUnixTimeMilliseconds());
                removed = byAge.ExecuteNonQuery();
            }

            using (SqliteCommand notices = connection.CreateCommand())
            {
                // F3 (R6): the notice log is kept like the audit log, by the same age. Its rows are not counted with the audit's.
                notices.Transaction = transaction;
                notices.CommandText = "DELETE FROM notice_log WHERE at_ms < $before;";
                notices.Parameters.AddWithValue("$before", olderThan.ToUnixTimeMilliseconds());
                notices.ExecuteNonQuery();
            }

            using SqliteCommand byCount = connection.CreateCommand();
            byCount.Transaction = transaction;

            // The row just past the newest $keep, and everything before it; no row at that place means there is nothing to remove.
            byCount.CommandText = "DELETE FROM audit WHERE id <= (SELECT id FROM audit ORDER BY id DESC LIMIT 1 OFFSET $keep);";
            byCount.Parameters.AddWithValue("$keep", keepAtMost);
            return removed + byCount.ExecuteNonQuery();
        });
    }

    private static bool Bump(SqliteConnection connection, SqliteTransaction transaction, long row)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE audit SET count = count + 1 WHERE id = $id;";
        command.Parameters.AddWithValue("$id", row);

        // False when the row was purged meanwhile: the entry then becomes a row of its own.
        return command.ExecuteNonQuery() > 0;
    }

    private static long Insert(SqliteConnection connection, SqliteTransaction transaction, AuditEntry entry, DateTimeOffset when)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO audit (at_ms, actor_kind, actor_id, actor_name, action, outcome, camera_id, target, description, count, source_address)
            VALUES ($at, $kind, $actorId, $actorName, $action, $outcome, $camera, $target, $description, 1, $address)
            RETURNING id;
            """;
        command.Parameters.AddWithValue("$at", when.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$kind", entry.ActorKind);
        command.Parameters.AddWithValue("$actorId", (object?)entry.ActorId ?? DBNull.Value);
        command.Parameters.AddWithValue("$actorName", (object?)entry.ActorName ?? DBNull.Value);
        command.Parameters.AddWithValue("$action", entry.Action);
        command.Parameters.AddWithValue("$outcome", entry.Outcome);
        command.Parameters.AddWithValue("$camera", (object?)entry.CameraId ?? DBNull.Value);
        command.Parameters.AddWithValue("$target", (object?)entry.Target ?? DBNull.Value);
        command.Parameters.AddWithValue("$description", entry.Description);
        command.Parameters.AddWithValue("$address", (object?)entry.SourceAddress ?? DBNull.Value);
        return (long)command.ExecuteScalar()!;
    }

    private sealed record Fold(long RowId, DateTimeOffset First, TimeSpan Within);
}
