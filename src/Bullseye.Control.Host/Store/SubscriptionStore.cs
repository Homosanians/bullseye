using System.Text.Json;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Notifications;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// The subscriptions (R4) in the control database: one user's "notify me about this filter". One per user and filter (R10). Read
/// by the dispatcher's subscription path; written by the migration (F3) and, from F5, by the routes.
/// </summary>
public sealed class SubscriptionStore(ControlDatabase database, TimeProvider time)
{
    private const string Columns = "id, user_id, filter_id, channels, level, break_ms, quiet_hours, set_by, set_by_user_id, policy, paused_until_ms";

    /// <summary>Every subscription, in the order they were made.</summary>
    public IReadOnlyList<Subscription> All()
    {
        using SqliteConnection connection = database.Connect();
        return All(connection, null);
    }

    /// <summary>Every subscription, read inside a caller's transaction.</summary>
    public static IReadOnlyList<Subscription> All(SqliteConnection connection, SqliteTransaction? transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {Columns} FROM subscriptions ORDER BY created_ms, rowid;";
        var all = new List<Subscription>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (Read(reader) is { } subscription)
            {
                all.Add(subscription);
            }
        }

        return all;
    }

    /// <summary>Adds a subscription; false when the user has one of this filter already, or the user or the filter is gone.</summary>
    public bool Add(Subscription subscription)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        try
        {
            return database.Write((connection, transaction) => Insert(connection, transaction, subscription, time.GetUtcNow()));
        }
        catch (SqliteException failure) when (failure.SqliteErrorCode == 19)
        {
            // SQLITE_CONSTRAINT: one per user and filter, or a key that names no one.
            return false;
        }
    }

    /// <summary>Adds a subscription inside a caller's transaction; a clash of user and filter throws.</summary>
    public static bool Insert(SqliteConnection connection, SqliteTransaction transaction, Subscription subscription, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(subscription);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            INSERT INTO subscriptions ({Columns}, created_ms, updated_ms)
            VALUES ($id, $user, $filter, $channels, $level, $break, $quiet, $setBy, $setByUser, $policy, $paused, $now, $now);
            """;
        command.Parameters.AddWithValue("$id", subscription.Id);
        command.Parameters.AddWithValue("$user", subscription.UserId);
        command.Parameters.AddWithValue("$filter", subscription.FilterId);
        command.Parameters.AddWithValue("$channels", JsonSerializer.Serialize(subscription.Channels));
        command.Parameters.AddWithValue("$level", NoticeLevels.Name(subscription.Level));
        command.Parameters.AddWithValue("$break", subscription.Break is { } pause ? (long)pause.TotalMilliseconds : DBNull.Value);
        command.Parameters.AddWithValue("$quiet", subscription.QuietHours is { } quiet ? JsonSerializer.Serialize(quiet.Days) : DBNull.Value);
        command.Parameters.AddWithValue("$setBy", subscription.SetBy);
        command.Parameters.AddWithValue("$setByUser", (object?)subscription.SetByUserId ?? DBNull.Value);
        command.Parameters.AddWithValue("$policy", subscription.Policy == SubscriptionPolicy.Mandatory ? "mandatory" : "may_leave");
        command.Parameters.AddWithValue("$paused", subscription.PausedUntil is { } until ? until.ToUnixTimeMilliseconds() : DBNull.Value);
        command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>The user leaves their subscription: true when it went; false when it is not theirs, or its policy keeps them in it.</summary>
    public bool Leave(string userId, string subscriptionId)
    {
        ArgumentNullException.ThrowIfNull(userId);
        ArgumentNullException.ThrowIfNull(subscriptionId);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM subscriptions WHERE id = $id AND user_id = $user AND (set_by = 'self' OR policy = 'may_leave') RETURNING filter_id;";
            command.Parameters.AddWithValue("$id", subscriptionId);
            command.Parameters.AddWithValue("$user", userId);
            if (command.ExecuteScalar() is not string filter)
            {
                return false;
            }

            Notifications.SubscriptionSync.Matrix(connection, transaction, userId, filter);
            return true;
        });
    }

    /// <summary>The user's subscription to the filter; null when they have none.</summary>
    public Subscription? Of(string userId, string filterId)
    {
        ArgumentNullException.ThrowIfNull(userId);
        ArgumentNullException.ThrowIfNull(filterId);
        return Where("user_id = $user AND filter_id = $filter", ("$user", userId), ("$filter", filterId)).FirstOrDefault();
    }

    /// <summary>The subscription of this id; null when there is none.</summary>
    public Subscription? Find(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return Where("id = $id", ("$id", id)).FirstOrDefault();
    }

    /// <summary>The subscriptions of one user, of one filter, of both, or every one (a null asks nothing of it).</summary>
    public IReadOnlyList<Subscription> List(string? userId, string? filterId) =>
        Where("($user IS NULL OR user_id = $user) AND ($filter IS NULL OR filter_id = $filter)", ("$user", userId), ("$filter", filterId));

    /// <summary>
    /// Writes the user's subscription to the filter (one per user and filter, R10): a new one with <paramref name="subscription"/>'s id, or the
    /// one they have changed in place, keeping its id. False when the user or the filter is gone.
    /// </summary>
    public (Subscription? Subscription, bool Made) Put(Subscription subscription, Func<SqliteConnection, SqliteTransaction, bool>? check = null)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        DateTimeOffset now = time.GetUtcNow();
        try
        {
            return database.Write((connection, transaction) =>
            {
                if (check is not null && !check(connection, transaction))
                {
                    return ((Subscription?)null, false);
                }

                using SqliteCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE subscriptions SET channels = $channels, level = $level, break_ms = $break, quiet_hours = $quiet, set_by = $setBy,
                        set_by_user_id = $setByUser, policy = $policy, paused_until_ms = $paused, updated_ms = $now
                    WHERE user_id = $user AND filter_id = $filter;
                    """;
                command.Parameters.AddWithValue("$user", subscription.UserId);
                command.Parameters.AddWithValue("$filter", subscription.FilterId);
                command.Parameters.AddWithValue("$channels", JsonSerializer.Serialize(subscription.Channels));
                command.Parameters.AddWithValue("$level", NoticeLevels.Name(subscription.Level));
                command.Parameters.AddWithValue("$break", subscription.Break is { } pause ? (long)pause.TotalMilliseconds : DBNull.Value);
                command.Parameters.AddWithValue("$quiet", subscription.QuietHours is { } quiet ? JsonSerializer.Serialize(quiet.Days) : DBNull.Value);
                command.Parameters.AddWithValue("$setBy", subscription.SetBy);
                command.Parameters.AddWithValue("$setByUser", (object?)subscription.SetByUserId ?? DBNull.Value);
                command.Parameters.AddWithValue("$policy", subscription.Policy == SubscriptionPolicy.Mandatory ? "mandatory" : "may_leave");
                command.Parameters.AddWithValue("$paused", subscription.PausedUntil is { } until ? until.ToUnixTimeMilliseconds() : DBNull.Value);
                command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
                bool made = command.ExecuteNonQuery() == 0 && Insert(connection, transaction, subscription, now);
                Notifications.SubscriptionSync.Matrix(connection, transaction, subscription.UserId, subscription.FilterId);
                return (Of(connection, transaction, subscription.UserId, subscription.FilterId), made);
            });
        }
        catch (SqliteException failure) when (failure.SqliteErrorCode == 19)
        {
            // SQLITE_CONSTRAINT: a key that names no one.
            return (null, false);
        }
    }

    /// <summary>Deletes a subscription whoever set it (an admin's route); false when there is none.</summary>
    public bool Remove(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM subscriptions WHERE id = $id RETURNING user_id, filter_id;";
            command.Parameters.AddWithValue("$id", id);
            string? user = null, filter = null;
            using (SqliteDataReader reader = command.ExecuteReader())
            {
                if (reader.Read())
                {
                    (user, filter) = (reader.GetString(0), reader.GetString(1));
                }
            }

            if (user is null || filter is null)
            {
                return false;
            }

            Notifications.SubscriptionSync.Matrix(connection, transaction, user, filter);
            return true;
        });
    }

    /// <summary>Pauses the user's subscription to the filter until a moment, or ends the pause (null); inside a caller's transaction. False when they have none.</summary>
    public static bool Pause(SqliteConnection connection, SqliteTransaction transaction, string userId, string filterId, DateTimeOffset? until, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE subscriptions SET paused_until_ms = $until, updated_ms = $now WHERE user_id = $user AND filter_id = $filter;";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$filter", filterId);
        command.Parameters.AddWithValue("$until", until is { } at ? at.ToUnixTimeMilliseconds() : DBNull.Value);
        command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>A mute's pause: the user's subscription to the filter is paused until <paramref name="until"/>, unless a pause it has lasts longer.</summary>
    public static void PauseAtLeast(SqliteConnection connection, SqliteTransaction transaction, string userId, string filterId, DateTimeOffset until, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE subscriptions SET paused_until_ms = $until, updated_ms = $now
            WHERE user_id = $user AND filter_id = $filter AND (paused_until_ms IS NULL OR paused_until_ms < $until);
            """;
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$filter", filterId);
        command.Parameters.AddWithValue("$until", until.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }

    /// <summary>A mute's end: the user's pause of the filter ends only when it is the one the mute made (it ends when the mute did).</summary>
    public static void EndPauseOf(SqliteConnection connection, SqliteTransaction transaction, string userId, string filterId, DateTimeOffset muteUntil, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE subscriptions SET paused_until_ms = NULL, updated_ms = $now WHERE user_id = $user AND filter_id = $filter AND paused_until_ms = $until;";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$filter", filterId);
        command.Parameters.AddWithValue("$until", muteUntil.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }

    private static Subscription? Of(SqliteConnection connection, SqliteTransaction transaction, string userId, string filterId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {Columns} FROM subscriptions WHERE user_id = $user AND filter_id = $filter;";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$filter", filterId);
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    private List<Subscription> Where(string where, params (string Name, string? Value)[] values)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM subscriptions WHERE {where} ORDER BY created_ms, rowid;";
        foreach ((string name, string? value) in values)
        {
            command.Parameters.AddWithValue(name, (object?)value ?? DBNull.Value);
        }

        var all = new List<Subscription>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (Read(reader) is { } subscription)
            {
                all.Add(subscription);
            }
        }

        return all;
    }

    private static Subscription? Read(SqliteDataReader reader)
    {
        string[]? channels;
        try
        {
            channels = JsonSerializer.Deserialize<string[]>(reader.GetString(3));
        }
        catch (JsonException)
        {
            channels = null;
        }

        WeekSchedule? quiet = null;
        if (!reader.IsDBNull(6))
        {
            string?[]? days;
            try
            {
                days = JsonSerializer.Deserialize<string?[]>(reader.GetString(6));
            }
            catch (JsonException)
            {
                days = null;
            }

            // Quiet hours that cannot be read are none: the notice goes, rather than being lost.
            quiet = WeekSchedule.TryParse(days, out WeekSchedule? hours) ? hours : null;
        }

        return channels is null || NoticeLevels.Parse(reader.GetString(4)) is not { } level
            ? null
            : new Subscription(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                channels,
                level,
                reader.IsDBNull(5) ? null : TimeSpan.FromMilliseconds(reader.GetInt64(5)),
                quiet,
                reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.GetString(9) == "mandatory" ? SubscriptionPolicy.Mandatory : SubscriptionPolicy.MayLeave,
                reader.IsDBNull(10) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(10)));
    }
}
