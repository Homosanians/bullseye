using System.Security.Cryptography;
using Bullseye.Control.Domain.Cases;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>A case as it is stored. <paramref name="OwnerId"/> is null when the user who made it was deleted; only an admin reaches such a case.</summary>
public sealed record CaseRecord(string Id, string Title, string Summary, string Status, string? OwnerId, string OwnerName, DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc);

/// <summary>One clip of a case: a span of one camera's one stream. The end is not part of the clip. <paramref name="EventId"/> is the event it was added from; null for a time range and for clips added before it was kept.</summary>
public sealed record ClipRecord(string Id, string CaseId, string CameraId, string Stream, DateTimeOffset StartUtc, DateTimeOffset EndUtc, string Note, string AddedBy, DateTimeOffset AddedUtc, string? EventId = null);

/// <summary>The box or the case holds as many as it may (<see cref="CaseRules"/>).</summary>
public sealed class CaseLimitException : Exception
{
    public CaseLimitException()
        : base("A limit of cases or clips is reached.")
    {
    }

    public CaseLimitException(string message)
        : base(message)
    {
    }

    public CaseLimitException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Cases and their clips (<c>cases</c>, <c>case_clips</c>). A change to a clip's span changes what the media core must keep, so it
/// takes the next configuration version in its own transaction and raises <see cref="Changed"/> after the commit; the media link
/// pushes then. May be used from several threads at once.
/// </summary>
public sealed class CaseStore(ControlDatabase database, TimeProvider time)
{
    private const string CaseColumns = "id, title, summary, status, owner_id, owner_name, created_ms, updated_ms";
    private const string ClipColumns = "id, case_id, camera_id, stream, start_ms, end_ms, note, added_by, added_ms, event_id";

    /// <summary>
    /// The clips that lock their footage: those of open cases. A closed case's footage goes back to normal retention, and
    /// re-opening it locks again what is still there.
    /// </summary>
    private const string OpenStatus = "open";

    private const string LockingClips = "case_clips WHERE case_id IN (SELECT id FROM cases WHERE status = 'open')";

    /// <summary>Raised after any change to the footage that must be kept: a clip added, moved or removed, a case with clips deleted, closed or re-opened.</summary>
    public event Action? Changed;

    /// <summary>The cases of one owner, or all when <paramref name="ownerId"/> is null, the most recently changed first.</summary>
    public IReadOnlyList<CaseRecord> List(string? ownerId)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {CaseColumns} FROM cases WHERE $owner IS NULL OR owner_id = $owner ORDER BY updated_ms DESC, id;";
        command.Parameters.AddWithValue("$owner", (object?)ownerId ?? DBNull.Value);
        var found = new List<CaseRecord>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            found.Add(ReadCase(reader));
        }

        return found;
    }

    public CaseRecord? Find(string caseId)
    {
        ArgumentNullException.ThrowIfNull(caseId);
        using SqliteConnection connection = database.Connect();
        return FindCase(connection, null, caseId);
    }

    /// <summary>The case's clips, oldest first.</summary>
    public IReadOnlyList<ClipRecord> Clips(string caseId)
    {
        ArgumentNullException.ThrowIfNull(caseId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {ClipColumns} FROM case_clips WHERE case_id = $case ORDER BY start_ms, end_ms, id;";
        command.Parameters.AddWithValue("$case", caseId);
        var clips = new List<ClipRecord>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            clips.Add(ReadClip(reader));
        }

        return clips;
    }

    /// <summary>
    /// The clips of every case, open or closed, oldest first: what face retention keeps (1h Task 8). A closed case still holds its clips
    /// until it is deleted, and a delete of face data cannot be undone.
    /// </summary>
    public IReadOnlyList<ClipRecord> AllClips()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {ClipColumns} FROM case_clips ORDER BY start_ms, end_ms, id;";
        var clips = new List<ClipRecord>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            clips.Add(ReadClip(reader));
        }

        return clips;
    }

    /// <summary>The clips of every case counted per camera, for the list: case id to (camera id, clips), cameras sorted.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<(string Camera, int Clips)>> Overview()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT case_id, camera_id, COUNT(*) FROM case_clips GROUP BY case_id, camera_id ORDER BY case_id, camera_id;";
        var found = new Dictionary<string, List<(string Camera, int Clips)>>(StringComparer.Ordinal);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            string caseId = reader.GetString(0);
            if (!found.TryGetValue(caseId, out List<(string Camera, int Clips)>? entry))
            {
                entry = [];
                found[caseId] = entry;
            }

            entry.Add((reader.GetString(1), (int)reader.GetInt64(2)));
        }

        return found.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<(string Camera, int Clips)>)pair.Value, StringComparer.Ordinal);
    }

    public ClipRecord? FindClip(string clipId)
    {
        ArgumentNullException.ThrowIfNull(clipId);
        using SqliteConnection connection = database.Connect();
        return FindClip(connection, null, clipId);
    }

    /// <summary>How many open cases hold a clip of this camera: the cases that keep some of its footage.</summary>
    public int OpenCasesHolding(string cameraId)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(DISTINCT case_id) FROM {LockingClips} AND camera_id = $camera;";
        command.Parameters.AddWithValue("$camera", cameraId);
        return (int)Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Whether an open case holds a clip: whether the media core has anything to keep.</summary>
    public bool HasLockedClips()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT EXISTS (SELECT 1 FROM {LockingClips});";
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) != 0;
    }

    /// <exception cref="CaseLimitException">The box holds as many cases as it may.</exception>
    public CaseRecord Create(string title, string ownerId, string ownerName)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(ownerId);
        ArgumentNullException.ThrowIfNull(ownerName);
        long now = time.GetUtcNow().ToUnixTimeMilliseconds();
        return database.Write((connection, transaction) =>
        {
            if (Count(connection, transaction, "SELECT COUNT(*) FROM cases;", null) >= CaseRules.MaxCases)
            {
                throw new CaseLimitException("The server holds as many cases as it may.");
            }

            string id = NewId();
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO cases (id, title, summary, status, owner_id, owner_name, created_ms, updated_ms)
                VALUES ($id, $title, '', 'open', $owner, $name, $now, $now);
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$title", title);
            command.Parameters.AddWithValue("$owner", ownerId);
            command.Parameters.AddWithValue("$name", ownerName);
            command.Parameters.AddWithValue("$now", now);
            command.ExecuteNonQuery();
            return FindCase(connection, transaction, id)!;
        });
    }

    /// <summary>
    /// Changes what is given and bumps the case's change time. Closing or re-opening a case with clips changes what the media core
    /// must keep, so it takes the next configuration version and raises <see cref="Changed"/>.
    /// </summary>
    /// <exception cref="KeyNotFoundException">There is no such case.</exception>
    public CaseRecord Update(string caseId, string? title, string? summary, string? status)
    {
        ArgumentNullException.ThrowIfNull(caseId);
        long now = time.GetUtcNow().ToUnixTimeMilliseconds();
        bool locksChanged = false;
        CaseRecord updated = database.Write((connection, transaction) =>
        {
            CaseRecord? before = FindCase(connection, transaction, caseId);
            locksChanged = before is not null && status is not null && status != before.Status
                && Count(connection, transaction, "SELECT COUNT(*) FROM case_clips WHERE case_id = $case;", caseId) > 0;
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE cases SET title = COALESCE($title, title), summary = COALESCE($summary, summary),
                    status = COALESCE($status, status), updated_ms = $now
                WHERE id = $id;
                """;
            command.Parameters.AddWithValue("$id", caseId);
            command.Parameters.AddWithValue("$title", (object?)title ?? DBNull.Value);
            command.Parameters.AddWithValue("$summary", (object?)summary ?? DBNull.Value);
            command.Parameters.AddWithValue("$status", (object?)status ?? DBNull.Value);
            command.Parameters.AddWithValue("$now", now);
            if (command.ExecuteNonQuery() == 0)
            {
                throw new KeyNotFoundException("There is no such case.");
            }

            if (locksChanged)
            {
                database.NextConfigVersion(connection, transaction);
            }

            return FindCase(connection, transaction, caseId)!;
        });
        if (locksChanged)
        {
            Changed?.Invoke();
        }

        return updated;
    }

    /// <summary>Deletes the case with its clips (foreign key) and, with them, their locks.</summary>
    /// <returns>False when there was no such case.</returns>
    public bool Delete(string caseId)
    {
        ArgumentNullException.ThrowIfNull(caseId);
        bool hadClips = false;
        bool deleted = database.Write((connection, transaction) =>
        {
            hadClips = Locks(connection, transaction, caseId) && Count(connection, transaction, "SELECT COUNT(*) FROM case_clips WHERE case_id = $case;", caseId) > 0;
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM cases WHERE id = $id;";
            command.Parameters.AddWithValue("$id", caseId);
            bool removed = command.ExecuteNonQuery() > 0;
            if (removed && hadClips)
            {
                database.NextConfigVersion(connection, transaction);
            }

            return removed;
        });
        if (deleted && hadClips)
        {
            Changed?.Invoke();
        }

        return deleted;
    }

    /// <exception cref="KeyNotFoundException">There is no such case.</exception>
    /// <exception cref="CaseLimitException">The case or the box holds as many clips as it may.</exception>
    public ClipRecord AddClip(string caseId, string cameraId, string stream, DateTimeOffset start, DateTimeOffset end, string note, string addedBy, string? eventId = null)
    {
        ArgumentNullException.ThrowIfNull(caseId);
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(note);
        ArgumentNullException.ThrowIfNull(addedBy);
        long now = time.GetUtcNow().ToUnixTimeMilliseconds();
        bool locks = false;
        ClipRecord added = database.Write((connection, transaction) =>
        {
            CaseRecord owning = FindCase(connection, transaction, caseId) ?? throw new KeyNotFoundException("There is no such case.");
            locks = owning.Status == OpenStatus;

            // Counted inside the writing transaction, so that two adds at once cannot both pass the limit.
            if (Count(connection, transaction, "SELECT COUNT(*) FROM case_clips WHERE case_id = $case;", caseId) >= CaseRules.MaxClipsPerCase
                || Count(connection, transaction, "SELECT COUNT(*) FROM case_clips;", null) >= CaseRules.MaxClipsPerBox)
            {
                throw new CaseLimitException("The case or the server holds as many clips as it may.");
            }

            string id = NewId();
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO case_clips (id, case_id, camera_id, stream, start_ms, end_ms, note, added_by, added_ms, event_id)
                VALUES ($id, $case, $camera, $stream, $start, $end, $note, $by, $now, $event);
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$case", caseId);
            command.Parameters.AddWithValue("$camera", cameraId);
            command.Parameters.AddWithValue("$stream", stream);
            command.Parameters.AddWithValue("$start", start.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$end", end.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$note", note);
            command.Parameters.AddWithValue("$by", addedBy);
            command.Parameters.AddWithValue("$now", now);
            command.Parameters.AddWithValue("$event", (object?)eventId ?? DBNull.Value);
            command.ExecuteNonQuery();
            Touch(connection, transaction, caseId, now);
            if (locks)
            {
                database.NextConfigVersion(connection, transaction);
            }

            return FindClip(connection, transaction, id)!;
        });
        if (locks)
        {
            Changed?.Invoke();
        }

        return added;
    }

    /// <summary>Changes what is given. A moved span takes the next configuration version; a note alone does not.</summary>
    /// <exception cref="KeyNotFoundException">There is no such clip.</exception>
    public ClipRecord UpdateClip(string clipId, string? note, DateTimeOffset? start, DateTimeOffset? end)
    {
        ArgumentNullException.ThrowIfNull(clipId);
        long now = time.GetUtcNow().ToUnixTimeMilliseconds();
        bool moved = false;
        ClipRecord updated = database.Write((connection, transaction) =>
        {
            ClipRecord current = FindClip(connection, transaction, clipId) ?? throw new KeyNotFoundException("There is no such clip.");
            long newStart = (start ?? current.StartUtc).ToUnixTimeMilliseconds();
            long newEnd = (end ?? current.EndUtc).ToUnixTimeMilliseconds();
            moved = (newStart != current.StartUtc.ToUnixTimeMilliseconds() || newEnd != current.EndUtc.ToUnixTimeMilliseconds())
                && Locks(connection, transaction, current.CaseId);
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE case_clips SET note = $note, start_ms = $start, end_ms = $end WHERE id = $id;";
            command.Parameters.AddWithValue("$id", clipId);
            command.Parameters.AddWithValue("$note", note ?? current.Note);
            command.Parameters.AddWithValue("$start", newStart);
            command.Parameters.AddWithValue("$end", newEnd);
            command.ExecuteNonQuery();
            Touch(connection, transaction, current.CaseId, now);
            if (moved)
            {
                database.NextConfigVersion(connection, transaction);
            }

            return FindClip(connection, transaction, clipId)!;
        });
        if (moved)
        {
            Changed?.Invoke();
        }

        return updated;
    }

    /// <returns>False when there was no such clip.</returns>
    public bool RemoveClip(string clipId)
    {
        ArgumentNullException.ThrowIfNull(clipId);
        long now = time.GetUtcNow().ToUnixTimeMilliseconds();
        bool locked = false;
        bool removed = database.Write((connection, transaction) =>
        {
            ClipRecord? current = FindClip(connection, transaction, clipId);
            if (current is null)
            {
                return false;
            }

            locked = Locks(connection, transaction, current.CaseId);

            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM case_clips WHERE id = $id;";
            command.Parameters.AddWithValue("$id", clipId);
            command.ExecuteNonQuery();
            Touch(connection, transaction, current.CaseId, now);
            if (locked)
            {
                database.NextConfigVersion(connection, transaction);
            }

            return true;
        });
        if (removed && locked)
        {
            Changed?.Invoke();
        }

        return removed;
    }

    /// <summary>The span of every clip of every open case: what the media core must keep (merge them with <see cref="CaseRules.LockedRanges"/>).</summary>
    public IReadOnlyList<(string CameraId, DateTimeOffset Start, DateTimeOffset End)> AllClipSpans()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT camera_id, start_ms, end_ms FROM {LockingClips};";
        var spans = new List<(string, DateTimeOffset, DateTimeOffset)>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            spans.Add((reader.GetString(0), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2))));
        }

        return spans;
    }

    /// <summary>Whether the case is open, so its clips lock their footage; a change to a closed case's clips changes nothing kept.</summary>
    private static bool Locks(SqliteConnection connection, SqliteTransaction transaction, string caseId) =>
        FindCase(connection, transaction, caseId)?.Status == OpenStatus;

    private static string NewId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));

    private static void Touch(SqliteConnection connection, SqliteTransaction transaction, string caseId, long now)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE cases SET updated_ms = $now WHERE id = $id;";
        command.Parameters.AddWithValue("$id", caseId);
        command.Parameters.AddWithValue("$now", now);
        command.ExecuteNonQuery();
    }

    private static long Count(SqliteConnection connection, SqliteTransaction transaction, string sql, string? caseId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        if (caseId is not null)
        {
            command.Parameters.AddWithValue("$case", caseId);
        }

        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static CaseRecord? FindCase(SqliteConnection connection, SqliteTransaction? transaction, string caseId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {CaseColumns} FROM cases WHERE id = $id;";
        command.Parameters.AddWithValue("$id", caseId);
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? ReadCase(reader) : null;
    }

    private static ClipRecord? FindClip(SqliteConnection connection, SqliteTransaction? transaction, string clipId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {ClipColumns} FROM case_clips WHERE id = $id;";
        command.Parameters.AddWithValue("$id", clipId);
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? ReadClip(reader) : null;
    }

    private static CaseRecord ReadCase(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.IsDBNull(4) ? null : reader.GetString(4),
        reader.GetString(5),
        DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6)),
        DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(7)));

    private static ClipRecord ReadClip(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)),
        DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(5)),
        reader.GetString(6),
        reader.GetString(7),
        DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(8)),
        reader.IsDBNull(9) ? null : reader.GetString(9));
}
