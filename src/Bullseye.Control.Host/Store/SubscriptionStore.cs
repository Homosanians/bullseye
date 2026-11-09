using System.Text.Json;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Notifications;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>A public filter's audience "everyone": the channels and level a user is given it at, and the admin who set it.</summary>
public sealed record FilterAudience(string FilterId, IReadOnlyList<string> Channels, NoticeLevel Level, string? SetByUserId)
{
    /// <summary>
    /// The admin's nudge of the filter's urgency that people added later get; null for an audience from before, whose
    /// <see cref="Level"/> they get instead, as before.
    /// </summary>
    public int? Nudge { get; init; }
}

/// <summary>
/// The subscriptions (R4) in the control database: one user's "notify me about this filter". One per user and filter (R10). Read
/// by the dispatcher's subscription path; written by the migration (F3) and, from F5, by the routes.
/// </summary>
public sealed class SubscriptionStore(ControlDatabase database, TimeProvider time)
{
    private const string Columns = "id, user_id, filter_id, channels, level, break_ms, quiet_hours, set_by, set_by_user_id, policy, paused_until_ms, follows_level, nudge, nudge_kept";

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
            VALUES ($id, $user, $filter, $channels, $level, $break, $quiet, $setBy, $setByUser, $policy, $paused, $follows, $nudge, $kept, $now, $now);
            """;
        // One written with a level and no nudge (the old rules' routes, the migrations that copy them, an audience from before) keeps that
        // level. Until UrgencyMigration has run, the old rules' own migrations may not have written the filter's urgency yet: it is stored
        // without a nudge and goes at its level, and the migration gives it one later. After, its nudge is the one that keeps the level,
        // marked kept (it goes as that level went, guarantee included).
        int? nudge = subscription.Nudge;
        bool kept = subscription.NudgeKept;
        if (nudge is null && Notifications.UrgencyMigration.Done(connection, transaction))
        {
            nudge = Urgencies.NudgeFor(subscription.Level, Domain.Filters.FilterRuleReader.UrgencyOf(FilterRuleStore.All(connection, transaction), subscription.FilterId));
            kept = true;
        }

        command.Parameters.AddWithValue("$nudge", nudge is { } given ? given : DBNull.Value);
        command.Parameters.AddWithValue("$kept", kept ? 1 : 0);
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
        command.Parameters.AddWithValue("$follows", subscription.FollowsLevel ? 1 : 0);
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
            command.CommandText = "DELETE FROM subscriptions WHERE id = $id AND user_id = $user AND (set_by = 'self' OR policy = 'may_leave') RETURNING filter_id, set_by;";
            command.Parameters.AddWithValue("$id", subscriptionId);
            command.Parameters.AddWithValue("$user", userId);
            string filter;
            bool adminSet;
            using (SqliteDataReader gone = command.ExecuteReader())
            {
                if (!gone.Read())
                {
                    return false;
                }

                filter = gone.GetString(0);
                adminSet = gone.GetString(1) == SubscriptionSetBy.Admin;
            }

            Notifications.SubscriptionSync.Matrix(connection, transaction, userId, filter);
            if (!adminSet)
            {
                return true;
            }

            // A user who leaves the admin's subscription of a filter that notifies everyone stays out: never given it again (E2 review).
            // Leaving one of their own remembers nothing.
            using SqliteCommand left = connection.CreateCommand();
            left.Transaction = transaction;
            left.CommandText = """
                INSERT OR IGNORE INTO filter_audience_leaves (filter_id, user_id, left_ms)
                SELECT $filter, $user, $now WHERE EXISTS (SELECT 1 FROM filter_audiences WHERE filter_id = $filter AND audience = 'everyone');
                """;
            left.Parameters.AddWithValue("$filter", filter);
            left.Parameters.AddWithValue("$user", userId);
            left.Parameters.AddWithValue("$now", time.GetUtcNow().ToUnixTimeMilliseconds());
            left.ExecuteNonQuery();
            return true;
        });
    }

    /// <summary>The filters whose audience is everyone, in one read.</summary>
    public IReadOnlySet<string> EveryoneFilterIds()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT a.filter_id FROM filter_audiences a JOIN filters f ON f.id = a.filter_id
            WHERE a.audience = 'everyone' AND f.visibility = 'public';
            """;
        using SqliteDataReader reader = command.ExecuteReader();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    /// <summary>The filter's audience "everyone" (its channels and level); null for the chosen users.</summary>
    public FilterAudience? AudienceOf(string filterId)
    {
        ArgumentNullException.ThrowIfNull(filterId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT channels, level, set_by_user_id, nudge FROM filter_audiences WHERE filter_id = $filter;";
        command.Parameters.AddWithValue("$filter", filterId);
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read()
            ? new FilterAudience(filterId, JsonSerializer.Deserialize<string[]>(reader.GetString(0)) ?? [], NoticeLevels.Parse(reader.GetString(1)) ?? NoticeLevel.Normal,
                reader.IsDBNull(2) ? null : reader.GetString(2))
            { Nudge = reader.IsDBNull(3) ? null : (int)reader.GetInt64(3) }
            : null;
    }

    /// <summary>
    /// Sets the filter's audience: "everyone" (<paramref name="everyone"/> not null) gives every user but the setter and those who left the
    /// admin's subscription where they have none, and the users made later too; null: the chosen users, the subscriptions as they stand.
    /// </summary>
    /// <returns>How many subscriptions were made.</returns>
    public int SetAudience(string filterId, FilterAudience? everyone, string? setterId)
    {
        ArgumentNullException.ThrowIfNull(filterId);
        DateTimeOffset now = time.GetUtcNow();
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            if (everyone is null)
            {
                command.CommandText = "DELETE FROM filter_audiences WHERE filter_id = $filter;";
                command.Parameters.AddWithValue("$filter", filterId);
                command.ExecuteNonQuery();
                return 0;
            }

            command.CommandText = """
                INSERT INTO filter_audiences (filter_id, audience, channels, level, set_by_user_id, updated_ms, nudge) VALUES ($filter, 'everyone', $channels, $level, $by, $now, $nudge)
                ON CONFLICT (filter_id) DO UPDATE SET channels = excluded.channels, level = excluded.level, set_by_user_id = excluded.set_by_user_id, updated_ms = excluded.updated_ms,
                    nudge = excluded.nudge;
                """;
            command.Parameters.AddWithValue("$nudge", everyone.Nudge is { } nudge ? nudge : DBNull.Value);
            command.Parameters.AddWithValue("$filter", filterId);
            command.Parameters.AddWithValue("$channels", JsonSerializer.Serialize(everyone.Channels));
            command.Parameters.AddWithValue("$level", NoticeLevels.Name(everyone.Level));
            command.Parameters.AddWithValue("$by", (object?)everyone.SetByUserId ?? DBNull.Value);
            command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
            command.ExecuteNonQuery();
            int made = 0;
            foreach (string user in Users(connection, transaction))
            {
                if (user != setterId)
                {
                    made += Give(connection, transaction, user, everyone, now) ? 1 : 0;
                }
            }

            return made;
        });
    }

    /// <summary>A user just made: the admin's subscription to every filter whose audience is everyone (inside the caller's transaction).</summary>
    public static void JoinEveryone(SqliteConnection connection, SqliteTransaction transaction, string userId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var audiences = new List<FilterAudience>();
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT a.filter_id, a.channels, a.level, a.set_by_user_id, a.nudge FROM filter_audiences a JOIN filters f ON f.id = a.filter_id
                WHERE a.audience = 'everyone' AND f.visibility = 'public';
                """;
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                audiences.Add(new FilterAudience(reader.GetString(0), JsonSerializer.Deserialize<string[]>(reader.GetString(1)) ?? [],
                    NoticeLevels.Parse(reader.GetString(2)) ?? NoticeLevel.Normal, reader.IsDBNull(3) ? null : reader.GetString(3))
                { Nudge = reader.IsDBNull(4) ? null : (int)reader.GetInt64(4) });
            }
        }

        foreach (FilterAudience audience in audiences)
        {
            Give(connection, transaction, userId, audience, now);
        }
    }

    private static bool Give(SqliteConnection connection, SqliteTransaction transaction, string userId, FilterAudience audience, DateTimeOffset now)
    {
        using SqliteCommand check = connection.CreateCommand();
        check.Transaction = transaction;
        check.CommandText = """
            SELECT EXISTS (SELECT 1 FROM subscriptions WHERE user_id = $user AND filter_id = $filter)
                OR EXISTS (SELECT 1 FROM filter_audience_leaves WHERE user_id = $user AND filter_id = $filter);
            """;
        check.Parameters.AddWithValue("$user", userId);
        check.Parameters.AddWithValue("$filter", audience.FilterId);
        if (Convert.ToInt64(check.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) != 0)
        {
            return false;
        }

        return Insert(connection, transaction, new Subscription(Bullseye.Security.GlobalIds.New(now, AudienceIds), userId, audience.FilterId, audience.Channels,
            audience.Level, null, null, SubscriptionSetBy.Admin, audience.SetByUserId, SubscriptionPolicy.MayLeave, null)
        {
            // An audience with no channels of its own gives subscriptions that follow each user's channels for the level.
            FollowsLevel = audience.Channels.Count == 0,
            // The admin's nudge of the filter's urgency; an audience from before gives its level, as it did.
            Nudge = audience.Nudge,

        }, now);
    }

    private static readonly System.Security.Cryptography.RandomNumberGenerator AudienceIds = System.Security.Cryptography.RandomNumberGenerator.Create();

    private static List<string> Users(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT id FROM users;";
        using SqliteDataReader reader = command.ExecuteReader();
        var users = new List<string>();
        while (reader.Read())
        {
            users.Add(reader.GetString(0));
        }

        return users;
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
                        set_by_user_id = $setByUser, policy = $policy, paused_until_ms = $paused, follows_level = $follows, nudge = COALESCE($nudge, nudge), nudge_kept = CASE WHEN $nudge IS NULL THEN nudge_kept ELSE $kept END, updated_ms = $now
                    WHERE user_id = $user AND filter_id = $filter;
                    """;
                // A write with no nudge keeps the one it has (a subscription from before keeps going at its level until it is given one).
                command.Parameters.AddWithValue("$nudge", subscription.Nudge is { } nudge ? nudge : DBNull.Value);
                command.Parameters.AddWithValue("$kept", subscription.NudgeKept ? 1 : 0);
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
                command.Parameters.AddWithValue("$follows", subscription.FollowsLevel ? 1 : 0);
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
                reader.IsDBNull(10) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(10)))
            {
                FollowsLevel = reader.GetInt64(11) == 1,
                NudgeKept = reader.GetInt64(13) == 1,
                Nudge = reader.IsDBNull(12) ? null : (int)reader.GetInt64(12),
            };
    }
}
