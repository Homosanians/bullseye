using System.Text.Json;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Notifications;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// Each user's delivery settings (<see cref="DeliverySettings"/>), one row per user in <c>delivery_settings</c>; a user with no row has the
/// defaults, today's behaviour. The dispatcher reads them per notice; they are small and keyed by user.
/// </summary>
public sealed class DeliverySettingsStore(ControlDatabase database, TimeProvider time)
{
    private const string Columns = "user_id, channels_off, quiet_hours, time_zone, paused_until_ms";

    /// <summary>The user's settings; the defaults when they have none.</summary>
    public DeliverySettings Of(string userId)
    {
        ArgumentNullException.ThrowIfNull(userId);
        using SqliteConnection connection = database.Connect();
        return Of(connection, null, userId);
    }

    /// <summary>The user's settings in this transaction; the defaults when they have none.</summary>
    public static DeliverySettings Of(SqliteConnection connection, SqliteTransaction? transaction, string userId)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {Columns} FROM delivery_settings WHERE user_id = $user;";
        command.Parameters.AddWithValue("$user", userId);
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : DeliverySettings.Default;
    }

    /// <summary>True when the user has saved their delivery settings (a row exists), whatever they hold.</summary>
    public static bool Saved(SqliteConnection connection, SqliteTransaction? transaction, string userId)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM delivery_settings WHERE user_id = $user;";
        command.Parameters.AddWithValue("$user", userId);
        return command.ExecuteScalar() is not null;
    }

    /// <summary>Every user's settings that differ from the defaults, by user id.</summary>
    public IReadOnlyDictionary<string, DeliverySettings> All()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM delivery_settings;";
        using SqliteDataReader reader = command.ExecuteReader();
        var all = new Dictionary<string, DeliverySettings>(StringComparer.Ordinal);
        while (reader.Read())
        {
            all[reader.GetString(0)] = Read(reader);
        }

        return all;
    }

    /// <summary>Stores the user's settings whole.</summary>
    /// <exception cref="SqliteException">There is no such user.</exception>
    public DeliverySettings Save(string userId, DeliverySettings settings)
    {
        ArgumentNullException.ThrowIfNull(userId);
        ArgumentNullException.ThrowIfNull(settings);
        DateTimeOffset now = time.GetUtcNow();
        database.Write((connection, transaction) =>
        {
            Save(connection, transaction, userId, settings, now);
            return 0;
        });
        return settings;
    }

    /// <summary>Stores the user's settings whole, in this transaction.</summary>
    public static void Save(SqliteConnection connection, SqliteTransaction transaction, string userId, DeliverySettings settings, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(settings);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO delivery_settings (user_id, channels_off, quiet_hours, time_zone, paused_until_ms, updated_ms)
            VALUES ($user, $off, $quiet, $zone, $paused, $now)
            ON CONFLICT (user_id) DO UPDATE SET channels_off = excluded.channels_off, quiet_hours = excluded.quiet_hours,
                time_zone = excluded.time_zone, paused_until_ms = excluded.paused_until_ms, updated_ms = excluded.updated_ms;
            """;
        var off = settings.Off
            .Where(pair => pair.Value.Count > 0)
            .ToDictionary(pair => NoticeLevels.Name(pair.Key), pair => pair.Value.Order(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$off", JsonSerializer.Serialize(off));
        command.Parameters.AddWithValue("$quiet", settings.QuietHours is { } quiet ? JsonSerializer.Serialize(quiet.Days) : DBNull.Value);
        command.Parameters.AddWithValue("$zone", (object?)settings.TimeZone ?? DBNull.Value);
        command.Parameters.AddWithValue("$paused", settings.PausedUntil is { } until ? until.ToUnixTimeMilliseconds() : DBNull.Value);
        command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }

    private static DeliverySettings Read(SqliteDataReader reader)
    {
        var off = new Dictionary<NoticeLevel, IReadOnlySet<string>>();
        try
        {
            Dictionary<string, string[]>? stored = JsonSerializer.Deserialize<Dictionary<string, string[]>>(reader.GetString(1));
            foreach ((string name, string[] channels) in stored ?? [])
            {
                if (NoticeLevels.Parse(name) is { } level)
                {
                    off[level] = new HashSet<string>(channels, StringComparer.Ordinal);
                }
            }
        }
        catch (JsonException)
        {
            // Channels that cannot be read are all on: a notice goes, rather than being lost.
        }

        WeekSchedule? quiet = null;
        if (!reader.IsDBNull(2))
        {
            try
            {
                // Quiet hours that cannot be read are none: the notice goes, rather than being lost.
                quiet = WeekSchedule.TryParse(JsonSerializer.Deserialize<string?[]>(reader.GetString(2)), out WeekSchedule? hours) ? hours : null;
            }
            catch (JsonException)
            {
                quiet = null;
            }
        }

        return new DeliverySettings(
            off,
            quiet,
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.IsDBNull(4) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)));
    }
}
