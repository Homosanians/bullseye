using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// One match of an alert rule: a row of the Alerts feed. <paramref name="Trigger"/> is one of
/// <see cref="Domain.Alerts.MatchTriggers"/>; <paramref name="VisitMs"/> is the visit's in time of a Stays match, 0 for every other.
/// </summary>
public sealed record AlertMatchRow(
    string Id,
    string RuleId,
    string RuleName,
    string Priority,
    string CameraId,
    string EventId,
    string? ObjectId,
    string? ReviewItemId,
    DateTimeOffset Start,
    DateTimeOffset? End,
    string Trigger,
    IReadOnlyList<string> Zones,
    long VisitMs,
    bool Pushed);

/// <summary>
/// The matches of the alert rules, in the log database (<c>alert_matches</c>): one row per tracked object and rule (one per visit for
/// Stays, one per camera event and rule), kept with the rule's name and priority as they were. The rows go with their events in the
/// events purge (<see cref="EventStore.Purge"/>). May be used from several threads at once.
/// </summary>
public sealed class AlertMatchStore(LogDatabase database, TimeProvider time)
{
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private const string Columns = "id, rule_id, rule_name, priority, camera_id, event_id, object_id, review_item_id, start_ms, end_ms, trigger, zones, visit_ms, pushed";

    /// <summary>
    /// Keeps a new match. A match already kept for the rule, event and visit is kept as it is.
    /// </summary>
    /// <returns>The new row's id; null when the rule had matched this already.</returns>
    public string? Add(string ruleId, string ruleName, string priority, string cameraId, string eventId, string? objectId, string? reviewItemId,
        DateTimeOffset start, string trigger, IReadOnlyList<string> zones, long visitMs = 0)
    {
        ArgumentNullException.ThrowIfNull(zones);
        string id = GlobalIds.New(start, Random);
        int added = database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO alert_matches (id, rule_id, rule_name, priority, camera_id, event_id, object_id, review_item_id, start_ms, trigger, zones, visit_ms, updated_ms)
                VALUES ($id, $rule, $name, $priority, $camera, $event, $object, $item, $start, $trigger, $zones, $visit, $now)
                ON CONFLICT (rule_id, event_id, visit_ms) DO NOTHING;
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$rule", ruleId);
            command.Parameters.AddWithValue("$name", ruleName);
            command.Parameters.AddWithValue("$priority", priority);
            command.Parameters.AddWithValue("$camera", cameraId);
            command.Parameters.AddWithValue("$event", eventId);
            command.Parameters.AddWithValue("$object", (object?)objectId ?? DBNull.Value);
            command.Parameters.AddWithValue("$item", (object?)reviewItemId ?? DBNull.Value);
            command.Parameters.AddWithValue("$start", start.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$trigger", trigger);
            command.Parameters.AddWithValue("$zones", JsonSerializer.Serialize(zones));
            command.Parameters.AddWithValue("$visit", visitMs);
            command.Parameters.AddWithValue("$now", time.GetUtcNow().ToUnixTimeMilliseconds());
            return command.ExecuteNonQuery();
        });
        return added > 0 ? id : null;
    }

    /// <summary>Notes that some user was pushed for the row.</summary>
    public void MarkPushed(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        Run("UPDATE alert_matches SET pushed = 1, updated_ms = $now WHERE id = $id AND pushed = 0;", ("$id", id));
    }

    /// <summary>Gives the rows of an event the object's end: a car at the gate is one row with its duration.</summary>
    public void End(string eventId, DateTimeOffset end)
    {
        ArgumentNullException.ThrowIfNull(eventId);
        Run("UPDATE alert_matches SET end_ms = $end, updated_ms = $now WHERE event_id = $id AND end_ms IS NULL;", ("$id", eventId), ("$end", end.ToUnixTimeMilliseconds()));
    }

    /// <summary>The rows of an event, oldest first.</summary>
    public IReadOnlyList<AlertMatchRow> ForEvent(string eventId)
    {
        ArgumentNullException.ThrowIfNull(eventId);
        var rows = new List<AlertMatchRow>();
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM alert_matches WHERE event_id = $id ORDER BY start_ms, id;";
        command.Parameters.AddWithValue("$id", eventId);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new AlertMatchRow(
                reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(8)),
                reader.IsDBNull(9) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(9)),
                reader.GetString(10),
                JsonSerializer.Deserialize<string[]>(reader.GetString(11)) ?? [],
                reader.GetInt64(12),
                reader.GetInt64(13) != 0));
        }

        return rows;
    }

    /// <summary>A rule's matches by camera: how many since <paramref name="since"/>, and when the last of all was.</summary>
    public IReadOnlyList<(string CameraId, int Since, DateTimeOffset Last)> RuleByCamera(string ruleId, DateTimeOffset since)
    {
        ArgumentNullException.ThrowIfNull(ruleId);
        var cameras = new List<(string, int, DateTimeOffset)>();
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT camera_id, SUM(start_ms >= $since), MAX(start_ms) FROM alert_matches INDEXED BY alert_matches_by_rule
            WHERE rule_id = $rule GROUP BY camera_id;
            """;
        command.Parameters.AddWithValue("$rule", ruleId);
        command.Parameters.AddWithValue("$since", since.ToUnixTimeMilliseconds());
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            cameras.Add((reader.GetString(0), reader.GetInt32(1), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2))));
        }

        return cameras;
    }

    private void Run(string sql, params (string Name, object Value)[] parameters) => database.Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.Parameters.AddWithValue("$now", time.GetUtcNow().ToUnixTimeMilliseconds());
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command.ExecuteNonQuery();
    });
}
