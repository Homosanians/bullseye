using System.Text.Json;
using System.Text.Json.Serialization;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Notifications;
using Microsoft.Data.Sqlite;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// The alert rules, in the control database, in their order. Day one and the zone editor's write-through write them inside
/// their own transactions (<see cref="Insert"/>, <see cref="Update"/>, <see cref="Delete"/>); everything else reads. A row that cannot be
/// read is left out. Nothing here is secret. May be used from several threads at once.
/// </summary>
public sealed class AlertRuleStore(ControlDatabase database, TimeProvider time)
{
    private const string Columns =
        "id, name, enabled, builtin, conditions, trigger, stays_s, schedule, min_score, urgency, push, cooldown_ms, armed_only, ptz_away_whole_frame, from_zone_id, matrix_from, position";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>Every rule, in order.</summary>
    public IReadOnlyList<Rule> List()
    {
        using SqliteConnection connection = database.Connect();
        return List(connection, null);
    }

    /// <summary>The rule of this id, or null.</summary>
    public Rule? Find(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return List().FirstOrDefault(rule => rule.Id == id);
    }

    /// <summary>Every rule, in order, read inside a caller's transaction.</summary>
    public static IReadOnlyList<Rule> List(SqliteConnection connection, SqliteTransaction? transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var rules = new List<Rule>();
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {Columns} FROM alert_rules ORDER BY position, id;";
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (Read(reader) is { } rule)
            {
                rules.Add(rule);
            }
        }

        return rules;
    }

    /// <summary>Adds a rule inside a caller's transaction.</summary>
    public void Insert(SqliteConnection connection, SqliteTransaction transaction, Rule rule) => Write(connection, transaction, rule, insert: true);

    /// <summary>Replaces a rule inside a caller's transaction.</summary>
    public void Update(SqliteConnection connection, SqliteTransaction transaction, Rule rule) => Write(connection, transaction, rule, insert: false);

    /// <summary>Removes a rule and every user's matrix row of it, inside a caller's transaction.</summary>
    public static void Delete(SqliteConnection connection, SqliteTransaction transaction, Rule rule)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(rule);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM alert_rules WHERE id = $id; DELETE FROM notification_rules WHERE trigger = $trigger;";
        command.Parameters.AddWithValue("$id", rule.Id);
        command.Parameters.AddWithValue("$trigger", rule.MatrixTrigger);
        command.ExecuteNonQuery();
    }

    /// <summary>A rule's conditions as the column keeps them.</summary>
    public static string ConditionsText(RuleConditions conditions)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        return JsonSerializer.Serialize(new ConditionsJson(
            Of(conditions.Cameras), Of(conditions.Zones), Of(conditions.Labels), Of(conditions.Sources), Of(conditions.Kinds)), Json);
    }

    private void Write(SqliteConnection connection, SqliteTransaction transaction, Rule rule, bool insert)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(rule);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = insert
            ? $"""
                INSERT INTO alert_rules ({Columns}, updated_ms)
                VALUES ($id, $name, $enabled, $builtin, $conditions, $trigger, $stays, $schedule, $min, $urgency, $push, $cooldown, $armed, $ptz, $zone, $matrix, $position, $updated);
                """
            : """
                UPDATE alert_rules SET name = $name, enabled = $enabled, builtin = $builtin, conditions = $conditions, trigger = $trigger, stays_s = $stays,
                    schedule = $schedule, min_score = $min, urgency = $urgency, push = $push, cooldown_ms = $cooldown, armed_only = $armed,
                    ptz_away_whole_frame = $ptz, from_zone_id = $zone, matrix_from = $matrix, position = $position, updated_ms = $updated
                WHERE id = $id;
                """;
        command.Parameters.AddWithValue("$id", rule.Id);
        command.Parameters.AddWithValue("$name", rule.Name);
        command.Parameters.AddWithValue("$enabled", rule.Enabled ? 1 : 0);
        command.Parameters.AddWithValue("$builtin", (object?)rule.Builtin ?? DBNull.Value);
        command.Parameters.AddWithValue("$conditions", ConditionsText(rule.Conditions));
        command.Parameters.AddWithValue("$trigger", rule.Trigger.Kind == RuleTriggerKind.Stays ? "stays" : "enters");
        command.Parameters.AddWithValue("$stays", rule.Trigger.StaysSeconds is { } stays ? stays : DBNull.Value);
        command.Parameters.AddWithValue("$schedule", rule.Schedule is { } schedule ? JsonSerializer.Serialize(schedule.Days) : DBNull.Value);
        command.Parameters.AddWithValue("$min", rule.MinScore is { } min ? min : DBNull.Value);
        command.Parameters.AddWithValue("$urgency", UrgencyName(rule.Urgency));
        command.Parameters.AddWithValue("$push", rule.Push ? 1 : 0);
        command.Parameters.AddWithValue("$cooldown", rule.Cooldown is { } cooldown ? (long)cooldown.TotalMilliseconds : DBNull.Value);
        command.Parameters.AddWithValue("$armed", rule.ArmedOnly ? 1 : 0);
        command.Parameters.AddWithValue("$ptz", rule.PtzAwayWholeFrame ? 1 : 0);
        command.Parameters.AddWithValue("$zone", (object?)rule.FromZoneId ?? DBNull.Value);
        command.Parameters.AddWithValue("$matrix", JsonSerializer.Serialize(rule.MatrixFrom));
        command.Parameters.AddWithValue("$position", rule.Position);
        command.Parameters.AddWithValue("$updated", time.GetUtcNow().ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }

    /// <summary>The urgency as the column and the alert's data keep it: <c>normal</c> or <c>critical</c>, the old urgent.</summary>
    public static string UrgencyName(NoticeLevel urgency) => urgency == NoticeLevel.Critical ? "critical" : "normal";

    private static Rule? Read(SqliteDataReader reader)
    {
        try
        {
            if (JsonSerializer.Deserialize<ConditionsJson>(reader.GetString(4), Json) is not { } conditions)
            {
                return null;
            }

            WeekSchedule? schedule = null;
            if (!reader.IsDBNull(7) && !WeekSchedule.TryParse(JsonSerializer.Deserialize<string[]>(reader.GetString(7)), out schedule))
            {
                return null;
            }

            RuleTrigger trigger = reader.GetString(5) == "stays"
                ? new RuleTrigger(RuleTriggerKind.Stays, reader.IsDBNull(6) ? null : reader.GetInt32(6))
                : RuleTrigger.Enters;
            return new Rule(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetInt64(2) != 0,
                reader.IsDBNull(3) ? null : reader.GetString(3),
                new RuleConditions(To(conditions.Cameras), To(conditions.Zones), To(conditions.Labels), To(conditions.Sources), To(conditions.Kinds)),
                trigger,
                schedule,
                reader.IsDBNull(8) ? null : reader.GetDouble(8),
                reader.GetString(9) == "critical" ? NoticeLevel.Critical : NoticeLevel.Normal,
                reader.GetInt64(10) != 0,
                reader.IsDBNull(11) ? null : TimeSpan.FromMilliseconds(reader.GetInt64(11)),
                reader.GetInt64(12) != 0,
                reader.GetInt64(13) != 0,
                reader.IsDBNull(14) ? null : reader.GetString(14),
                JsonSerializer.Deserialize<string[]>(reader.GetString(15)) ?? [],
                reader.GetInt32(16));
        }
        catch (JsonException)
        {
            return null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static PickJson<T> Of<T>(Pick<T> pick) => new([.. pick.Include], [.. pick.LeaveOut]);

    private static Pick<T> To<T>(PickJson<T>? pick) => pick is null ? Pick.Any<T>() : new Pick<T>(pick.Include ?? [], pick.LeaveOut ?? []);

    private sealed record PickJson<T>(T[]? Include, T[]? LeaveOut);

    private sealed record ConditionsJson(PickJson<string>? Cameras, PickJson<ZonePick>? Zones, PickJson<string>? Labels, PickJson<string>? Sources, PickJson<string>? Kinds);
}
