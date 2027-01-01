using System.Globalization;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>Who switched the mode: a signed-in user, an access token or an added module, by its id and its name as it was then.</summary>
/// <param name="Kind"><c>user</c>, <c>token</c> or <c>module</c>, spelled as the audit log spells an actor's kind.</param>
/// <param name="Id">The user's or the token's id, or the module's source.</param>
/// <param name="Name">The user's, the token's or the module's name, for the log and the top bar.</param>
/// <param name="Address">The client's address, for the audit only; never stored.</param>
public sealed record ModeActor(string Kind, string Id, string Name, string? Address = null)
{
    public const string User = "user";
    public const string Token = "token";
    public const string Module = "module";
}

/// <summary>The mode state as stored: the weekly schedule, the manual switch, and who made the switch. All null on the first run.</summary>
public sealed record ModeState(ModeSchedule? Schedule, ManualModeSelection? Manual, ModeActor? By)
{
    public static ModeState None { get; } = new(null, null, null);
}

/// <summary>
/// The mode state (<c>mode_state</c>, one row) and each mode's layer of settings (<c>mode_layers</c>) in the control database
/// (2026-11-23). No row means the first run: no schedule and no switch, so Home all week. The switch's time is kept as ISO 8601 with the
/// server's offset then, so the hour of the grid it was made in is known after a restart (<see cref="Modes.Active"/>).
/// </summary>
public sealed class ModeStore(ControlDatabase database)
{
    private const string Schedule = "schedule";
    private const string Indefinite = "indefinite";

    public ModeState Read()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT schedule, manual_mode, manual_set_at, manual_hold, manual_by_kind, manual_by_id, manual_by_name
            FROM mode_state WHERE id = 1;
            """;
        using SqliteDataReader reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return ModeState.None;
        }

        ModeSchedule? schedule = ParseSchedule(reader.IsDBNull(0) ? null : reader.GetString(0));
        ManualModeSelection? manual = null;
        if (!reader.IsDBNull(1) && !reader.IsDBNull(2)
            && DateTimeOffset.TryParse(reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset setAt))
        {
            ManualHold hold = !reader.IsDBNull(3) && reader.GetString(3) == Indefinite ? ManualHold.Indefinite : ManualHold.UntilNextScheduledChange;
            manual = new ManualModeSelection(reader.GetString(1), setAt, hold);
        }

        ModeActor? by = manual is not null && !reader.IsDBNull(4) && !reader.IsDBNull(5)
            ? new ModeActor(reader.GetString(4), reader.GetString(5), reader.IsDBNull(6) ? string.Empty : reader.GetString(6))
            : null;
        return new ModeState(schedule, manual, by);
    }

    /// <summary>Stores the weekly schedule; null for none. The caller has validated it.</summary>
    public void SaveSchedule(ModeSchedule? schedule)
    {
        string? json = schedule is null ? null : JsonSerializer.Serialize(schedule.Hours);
        database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO mode_state (id, schedule) VALUES (1, $schedule)
                ON CONFLICT (id) DO UPDATE SET schedule = excluded.schedule;
                """;
            command.Parameters.AddWithValue("$schedule", (object?)json ?? DBNull.Value);
            return command.ExecuteNonQuery();
        });
    }

    /// <summary>Stores the manual switch and who made it; null for none (back to the schedule).</summary>
    public void SaveManual(ManualModeSelection? manual, ModeActor? by)
    {
        database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO mode_state (id, manual_mode, manual_set_at, manual_hold, manual_by_kind, manual_by_id, manual_by_name)
                VALUES (1, $mode, $setAt, $hold, $kind, $by, $name)
                ON CONFLICT (id) DO UPDATE SET manual_mode = excluded.manual_mode, manual_set_at = excluded.manual_set_at,
                    manual_hold = excluded.manual_hold, manual_by_kind = excluded.manual_by_kind, manual_by_id = excluded.manual_by_id,
                    manual_by_name = excluded.manual_by_name;
                """;
            command.Parameters.AddWithValue("$mode", (object?)manual?.Mode ?? DBNull.Value);
            command.Parameters.AddWithValue("$setAt", (object?)manual?.SetAt.ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value);
            command.Parameters.AddWithValue("$hold", manual is null ? DBNull.Value : manual.Hold == ManualHold.Indefinite ? Indefinite : Schedule);
            command.Parameters.AddWithValue("$kind", manual is null ? DBNull.Value : (object?)by?.Kind ?? DBNull.Value);
            command.Parameters.AddWithValue("$by", manual is null ? DBNull.Value : (object?)by?.Id ?? DBNull.Value);
            command.Parameters.AddWithValue("$name", manual is null ? DBNull.Value : (object?)by?.Name ?? DBNull.Value);
            return command.ExecuteNonQuery();
        });
    }

    /// <summary>The active mode as the clock last stored it; null before it ever did.</summary>
    public ActiveMode? LastActive()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT last_mode, last_reason, last_until FROM mode_state WHERE id = 1;";
        using SqliteDataReader reader = command.ExecuteReader();
        if (!reader.Read() || reader.IsDBNull(0) || reader.IsDBNull(1) || !Enum.TryParse(reader.GetString(1), out ActiveModeReason reason))
        {
            return null;
        }

        DateTimeOffset? until = !reader.IsDBNull(2)
            && DateTimeOffset.TryParse(reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset end) ? end : null;
        return new ActiveMode(reader.GetString(0), reason, until);
    }

    /// <summary>Stores the active mode as the clock worked it out.</summary>
    public void SaveLastActive(ActiveMode active)
    {
        database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO mode_state (id, last_mode, last_reason, last_until) VALUES (1, $mode, $reason, $until)
                ON CONFLICT (id) DO UPDATE SET last_mode = excluded.last_mode, last_reason = excluded.last_reason, last_until = excluded.last_until;
                """;
            command.Parameters.AddWithValue("$mode", active.Mode);
            command.Parameters.AddWithValue("$reason", active.Reason.ToString());
            command.Parameters.AddWithValue("$until", (object?)active.Until?.ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value);
            return command.ExecuteNonQuery();
        });
    }

    /// <summary>The box-wide layer of settings of a mode; null when none is stored.</summary>
    public SettingsLayer? Layer(string modeId)
    {
        ArgumentNullException.ThrowIfNull(modeId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT layer FROM mode_layers WHERE mode_id = $mode AND camera_id IS NULL;";
        command.Parameters.AddWithValue("$mode", modeId);
        return command.ExecuteScalar() is string json ? SettingsCodec.FromJson(json) : null;
    }

    /// <summary>Stores the box-wide layer of settings of a mode, in place of the one there was. The caller has validated it.</summary>
    public void SaveLayer(string modeId, SettingsLayer layer)
    {
        ArgumentNullException.ThrowIfNull(modeId);
        ArgumentNullException.ThrowIfNull(layer);
        string json = SettingsCodec.ToJson(layer);
        database.Write((connection, transaction) =>
        {
            using SqliteCommand delete = connection.CreateCommand();
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM mode_layers WHERE mode_id = $mode AND camera_id IS NULL;";
            delete.Parameters.AddWithValue("$mode", modeId);
            delete.ExecuteNonQuery();

            using SqliteCommand insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO mode_layers (mode_id, camera_id, layer) VALUES ($mode, NULL, $layer);";
            insert.Parameters.AddWithValue("$mode", modeId);
            insert.Parameters.AddWithValue("$layer", json);
            return insert.ExecuteNonQuery();
        });
    }

    /// <summary>A stored schedule; one that cannot be read is no schedule, so the installation is Home all week rather than stopped.</summary>
    private static ModeSchedule? ParseSchedule(string? json)
    {
        if (json is null)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<string[]>(json) is { } hours ? new ModeSchedule(hours) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
