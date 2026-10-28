using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// The event types a camera sent that made no event because their Detect is off (<c>events.record.&lt;source&gt;.&lt;kind&gt;</c>,
/// stored off or off by default): <c>seen_kinds</c> in <c>logs.sqlite</c>, one row per camera, source and kind with the last time it
/// was heard, and nothing else. The Event types tree lists them beside the kinds of the event log, so a type that starts off still
/// has a row to switch it on once the camera has sent it once. The kind is kept as the camera's topic gives it, case and all.
/// <para>
/// A chatty camera costs one write per camera, source and kind in <see cref="WriteEvery"/> at most: the time of the last write of
/// each is kept in memory, so the last-seen time is that coarse.
/// </para>
/// </summary>
public sealed class SeenKindStore(LogDatabase database, TimeProvider time)
{
    /// <summary>How often one camera, source and kind is written at most.</summary>
    public static readonly TimeSpan WriteEvery = TimeSpan.FromMinutes(1);

    /// <summary>How many (camera, source, kind) write times are kept; past it they are forgotten, which costs a write each at most.</summary>
    private const int MaxRemembered = 10_000;

    private readonly Lock _gate = new();
    private readonly Dictionary<(string CameraId, string Source, string Kind), DateTimeOffset> _written = [];

    /// <summary>How many times a row was written. For a test of the throttle.</summary>
    public int Writes { get; private set; }

    /// <summary>Notes that the camera sent an event of this source and kind that was not recorded. Written at most once in <see cref="WriteEvery"/>.</summary>
    public void Saw(string cameraId, string source, string kind)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(kind);
        DateTimeOffset now = time.GetUtcNow();
        var key = (cameraId, source, kind);
        lock (_gate)
        {
            if (_written.TryGetValue(key, out DateTimeOffset at) && now - at < WriteEvery)
            {
                return;
            }

            if (_written.Count >= MaxRemembered)
            {
                _written.Clear();
            }

            _written[key] = now;
            Writes++;
        }

        database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO seen_kinds (camera_id, source, kind, last_seen_ms) VALUES ($camera, $source, $kind, $at)
                ON CONFLICT (camera_id, source, kind) DO UPDATE SET last_seen_ms = excluded.last_seen_ms;
                """;
            command.Parameters.AddWithValue("$camera", cameraId);
            command.Parameters.AddWithValue("$source", source);
            command.Parameters.AddWithValue("$kind", kind);
            command.Parameters.AddWithValue("$at", now.ToUnixTimeMilliseconds());
            return command.ExecuteNonQuery();
        });
    }

    /// <summary>Every camera, source and kind seen, sorted by source, kind and camera: the shape of <see cref="EventStore.Kinds"/>.</summary>
    public IReadOnlyList<(string Source, string Kind, string? CameraId)> Kinds()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT source, kind, camera_id FROM seen_kinds ORDER BY source, kind, camera_id;";
        var kinds = new List<(string, string, string?)>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            kinds.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        return kinds;
    }
}
