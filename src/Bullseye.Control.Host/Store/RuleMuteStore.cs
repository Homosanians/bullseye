using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// "Mute this rule for 1 h" (1d Task 15b; question 9): per user, in the control database (<c>rule_mutes</c>). While a mute
/// lasts, the user's notices of the rule are held; the feed still collects its matches. A mute goes with its user and its rule. Nothing here
/// is secret. May be used from several threads at once.
/// </summary>
public sealed class RuleMuteStore(ControlDatabase database)
{
    /// <summary>Mutes the rule for the user until <paramref name="until"/>, replacing a mute they had of it.</summary>
    /// <returns>False when the user or the rule is not there.</returns>
    public bool Mute(string userId, string ruleId, DateTimeOffset until)
    {
        ArgumentNullException.ThrowIfNull(userId);
        ArgumentNullException.ThrowIfNull(ruleId);
        try
        {
            return database.Write((connection, transaction) =>
            {
                using SqliteCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO rule_mutes (user_id, rule_id, until_ms) VALUES ($user, $rule, $until)
                    ON CONFLICT (user_id, rule_id) DO UPDATE SET until_ms = excluded.until_ms;
                    """;
                command.Parameters.AddWithValue("$user", userId);
                command.Parameters.AddWithValue("$rule", ruleId);
                command.Parameters.AddWithValue("$until", until.ToUnixTimeMilliseconds());
                return command.ExecuteNonQuery() > 0;
            });
        }
        catch (SqliteException failure) when (failure.SqliteErrorCode == 19)
        {
            // SQLITE_CONSTRAINT: the user or the rule went away in the meantime.
            return false;
        }
    }

    /// <summary>
    /// Mutes the rule for the user inside a caller's transaction (the old route writes the mute and its pause together, R9): the end of the mute
    /// it replaced, or null.
    /// </summary>
    public static DateTimeOffset? Mute(SqliteConnection connection, SqliteTransaction transaction, string userId, string ruleId, DateTimeOffset until)
    {
        ArgumentNullException.ThrowIfNull(connection);
        DateTimeOffset? before = Of(connection, transaction, userId, ruleId);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO rule_mutes (user_id, rule_id, until_ms) VALUES ($user, $rule, $until)
            ON CONFLICT (user_id, rule_id) DO UPDATE SET until_ms = excluded.until_ms;
            """;
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$rule", ruleId);
        command.Parameters.AddWithValue("$until", until.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
        return before;
    }

    /// <summary>Ends the user's mute of the rule inside a caller's transaction: when the mute would have ended, or null when there was none.</summary>
    public static DateTimeOffset? Unmute(SqliteConnection connection, SqliteTransaction transaction, string userId, string ruleId)
    {
        ArgumentNullException.ThrowIfNull(connection);
        DateTimeOffset? before = Of(connection, transaction, userId, ruleId);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM rule_mutes WHERE user_id = $user AND rule_id = $rule;";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$rule", ruleId);
        command.ExecuteNonQuery();
        return before;
    }

    private static DateTimeOffset? Of(SqliteConnection connection, SqliteTransaction transaction, string userId, string ruleId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT until_ms FROM rule_mutes WHERE user_id = $user AND rule_id = $rule;";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$rule", ruleId);
        return command.ExecuteScalar() is long ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
    }

    /// <summary>Ends the user's mute of the rule; nothing happens when there was none.</summary>
    public void Unmute(string userId, string ruleId)
    {
        ArgumentNullException.ThrowIfNull(userId);
        ArgumentNullException.ThrowIfNull(ruleId);
        database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM rule_mutes WHERE user_id = $user AND rule_id = $rule;";
            command.Parameters.AddWithValue("$user", userId);
            command.Parameters.AddWithValue("$rule", ruleId);
            return command.ExecuteNonQuery();
        });
    }

    /// <summary>True while the user's mute of the rule lasts at <paramref name="now"/>.</summary>
    public bool IsMuted(string userId, string ruleId, DateTimeOffset now) => Until(userId, now).ContainsKey(ruleId);

    /// <summary>The user's mutes that still last at <paramref name="now"/>: when each ends, by rule id.</summary>
    public IReadOnlyDictionary<string, DateTimeOffset> Until(string userId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(userId);
        var mutes = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT rule_id, until_ms FROM rule_mutes WHERE user_id = $user AND until_ms > $now;";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            mutes[reader.GetString(0)] = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1));
        }

        return mutes;
    }
}
