using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// The per-user reviewed mark of the Alerts feed (D18): one row per user and feed row (<c>alert_marks</c>, in the log
/// database). Nothing is deleted by a mark; a mark goes with its row in the events purge, and with its user when the user is deleted
/// (<see cref="ForgetUser"/>, and <see cref="ForgetUsersExcept"/> at start for a delete the log database missed). May be used from several
/// threads at once.
/// </summary>
public sealed class AlertMarkStore(LogDatabase database, TimeProvider time)
{
    /// <summary>The most ids one call marks.</summary>
    public const int MaxIds = 500;

    /// <summary>Marks the row reviewed for the user; a row already marked keeps its first time.</summary>
    public void Mark(string alertId, string userId) => MarkMany([alertId], userId);

    /// <summary>Takes the user's mark off the row.</summary>
    public void Unmark(string alertId, string userId)
    {
        ArgumentNullException.ThrowIfNull(alertId);
        ArgumentNullException.ThrowIfNull(userId);
        database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM alert_marks WHERE alert_id = $alert AND user_id = $user;";
            command.Parameters.AddWithValue("$alert", alertId);
            command.Parameters.AddWithValue("$user", userId);
            return command.ExecuteNonQuery();
        });
    }

    /// <summary>Marks the rows reviewed for the user, in one transaction.</summary>
    /// <returns>How many were not marked before.</returns>
    public int MarkMany(IReadOnlyList<string> alertIds, string userId)
    {
        ArgumentNullException.ThrowIfNull(alertIds);
        ArgumentNullException.ThrowIfNull(userId);
        if (alertIds.Count == 0)
        {
            return 0;
        }

        long now = time.GetUtcNow().ToUnixTimeMilliseconds();
        return database.Write((connection, transaction) =>
        {
            int added = 0;
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO alert_marks (alert_id, user_id, reviewed_ms) VALUES ($alert, $user, $now) ON CONFLICT DO NOTHING;";
            SqliteParameter alert = command.Parameters.Add("$alert", SqliteType.Text);
            command.Parameters.AddWithValue("$user", userId);
            command.Parameters.AddWithValue("$now", now);
            foreach (string id in alertIds.Distinct(StringComparer.Ordinal))
            {
                alert.Value = id;
                added += command.ExecuteNonQuery();
            }

            return added;
        });
    }

    /// <summary>Which of the rows the user marked reviewed.</summary>
    public IReadOnlySet<string> MarkedOf(string userId, IReadOnlyList<string> alertIds)
    {
        ArgumentNullException.ThrowIfNull(userId);
        ArgumentNullException.ThrowIfNull(alertIds);
        var marked = new HashSet<string>(StringComparer.Ordinal);
        if (alertIds.Count == 0)
        {
            return marked;
        }

        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        var names = new List<string>();
        int n = 0;
        foreach (string id in alertIds.Distinct(StringComparer.Ordinal))
        {
            string name = "$a" + n.ToString(CultureInfo.InvariantCulture);
            n++;
            names.Add(name);
            command.Parameters.AddWithValue(name, id);
        }

        command.CommandText = $"SELECT alert_id FROM alert_marks WHERE user_id = $user AND alert_id IN ({string.Join(", ", names)});";
        command.Parameters.AddWithValue("$user", userId);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            marked.Add(reader.GetString(0));
        }

        return marked;
    }

    /// <summary>Removes every mark of the user: a deleted user's review state goes with them.</summary>
    public void ForgetUser(string userId)
    {
        ArgumentNullException.ThrowIfNull(userId);
        database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM alert_marks WHERE user_id = $user;";
            command.Parameters.AddWithValue("$user", userId);
            return command.ExecuteNonQuery();
        });
    }

    /// <summary>Removes the marks of every user not in <paramref name="existingUserIds"/>: the users deleted while this database was not told.</summary>
    /// <returns>How many marks went.</returns>
    public int ForgetUsersExcept(IReadOnlySet<string> existingUserIds)
    {
        ArgumentNullException.ThrowIfNull(existingUserIds);
        List<string> gone = [];
        using (SqliteConnection connection = database.Connect())
        using (SqliteCommand command = connection.CreateCommand())
        {
            // A loose scan of alert_marks_by_user: one seek per user.
            command.CommandText = """
                WITH RECURSIVE u(user_id) AS (
                  SELECT (SELECT MIN(user_id) FROM alert_marks)
                  UNION ALL
                  SELECT (SELECT MIN(user_id) FROM alert_marks WHERE user_id > u.user_id) FROM u WHERE u.user_id IS NOT NULL
                )
                SELECT user_id FROM u WHERE user_id IS NOT NULL;
                """;
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (!existingUserIds.Contains(reader.GetString(0)))
                {
                    gone.Add(reader.GetString(0));
                }
            }
        }

        if (gone.Count == 0)
        {
            return 0;
        }

        return database.Write((connection, transaction) =>
        {
            int removed = 0;
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM alert_marks WHERE user_id = $user;";
            SqliteParameter user = command.Parameters.Add("$user", SqliteType.Text);
            foreach (string id in gone)
            {
                user.Value = id;
                removed += command.ExecuteNonQuery();
            }

            return removed;
        });
    }
}
