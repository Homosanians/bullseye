using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Notifications;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>The states a row of <c>deliveries</c> is in.</summary>
public static class DeliveryStates
{
    /// <summary>Begun: the row was taken and a send is under way or was cut off. Never sent again.</summary>
    public const string Sending = "sending";

    /// <summary>A send failed softly; it is tried again at <c>next_try_ms</c>.</summary>
    public const string Pending = "pending";

    public const string Sent = "sent";

    /// <summary>Held back by the coalescer, or left over from a run that ended before it was done.</summary>
    public const string Skipped = "skipped";

    public const string Failed = "failed";

    /// <summary>
    /// A notice no channel could carry (none of the level's channels on, or none set up for the user): its notice log row has this as its
    /// channel and its result, so it never vanishes. Never in the delivery log.
    /// </summary>
    public const string NoChannel = "no_channel";
}

/// <summary>A delivery that waits for its next try.</summary>
/// <param name="Attempts">How many sends have been made; the first retry comes after one.</param>
public sealed record PendingDelivery(string EventId, string Phase, string UserId, string Channel, int Attempts);

/// <summary>
/// What each user wants to be told about (the matrix and the camera filter), and the log of what was sent: the
/// <c>deliveries</c> table is what makes a change reach a user, by a channel, at most once, across restarts. Nothing here is
/// secret. May be used from several threads at once.
/// </summary>
/// <remarks>
/// <paramref name="time"/>: the clock of the subscriptions a matrix write keeps in step once the box has switched to them; the system
/// clock when none is given.
/// </remarks>
public sealed class NotificationStore(ControlDatabase database, TimeProvider? time = null)
{
    /// <summary>A delivery whose retry has waited this long is dropped at start: the news is too old to send.</summary>
    public static readonly TimeSpan PendingLifetime = TimeSpan.FromHours(1);

    /// <summary>The user's matrix: the stored rows, and the defaults for every trigger with none. One row per trigger of this release.</summary>
    /// <remarks>
    /// After the fixed rows, one row per alert rule that is not built in, <c>alert_rule.&lt;id&gt;</c>, in the rules' order.
    /// A user with no row of a rule has the push and e-mail of its <see cref="Domain.Alerts.AlertRule.MatrixFrom"/> rows (a rule made from
    /// today's zones keeps the pushes they sent), and none for a rule made new.
    /// </remarks>
    public IReadOnlyList<RuleSetting> Rules(string userId, bool isAdmin) => Read(userId, isAdmin).Rules;

    /// <summary>What the user's matrix is with no row stored: the fixed defaults, and each alert rule's (see <see cref="Rules"/>).</summary>
    public IReadOnlyList<RuleSetting> Defaults(string userId, bool isAdmin) => Read(userId, isAdmin).Defaults;

    /// <summary>
    /// The user's matrix as the notification-matrix route shows it: before the switch, <see cref="Rules(string, bool)"/>; once
    /// switched, each row that has a filter (a system filter, or a rule's public filter) says what the user's subscription to it sends by,
    /// nothing when there is none: the subscriptions are the truth, however they were written.
    /// </summary>
    public IReadOnlyList<RuleSetting> Shown(string userId, bool isAdmin)
    {
        ArgumentNullException.ThrowIfNull(userId);
        using SqliteConnection connection = database.Connect();
        IReadOnlyList<RuleSetting> rows = Read(connection, null, userId, isAdmin).Rules;
        if (!Notifications.SubscriptionSync.Switched(connection, null))
        {
            return rows;
        }

        HashSet<string> filters = [.. FilterStore.All(connection, null).Select(filter => filter.Id)];
        Domain.Notifications.DeliverySettings delivery = DeliverySettingsStore.Of(connection, null, userId);
        // At the level it goes at: the filter's urgency with its nudge; a rule off for a while still sets it.
        IReadOnlyList<Domain.Filters.FilterRule> rules = FilterRuleStore.All(connection, null);
        bool Sends(Domain.Notifications.Subscription subscription, string channel) =>
            Domain.Notifications.Urgencies.Effective(subscription, Domain.Filters.FilterRuleReader.UrgencyOf(rules, subscription.FilterId))
                .Resolved(delivery).Contains(channel, StringComparer.Ordinal);
        Dictionary<string, Domain.Notifications.Subscription> mine = SubscriptionStore.All(connection, null)
            .Where(subscription => subscription.UserId == userId).ToDictionary(subscription => subscription.FilterId, StringComparer.Ordinal);
        return
        [
            .. rows.Select(row =>
            {
                string filter = NotificationTriggers.AlertRuleOf(row.Trigger) ?? Domain.Notifications.SystemFilters.IdOf(row.Trigger);
                if (!filters.Contains(filter))
                {
                    // A camera's own row whose system filter the camera alarms conversion retired reads as stored: its
                    // notices are the "Camera alarms" filters' now, which this route does not show.
                    return row;
                }

                return mine.TryGetValue(filter, out Domain.Notifications.Subscription? subscription)
                    ? row with { Push = Sends(subscription, "push"), Email = Sends(subscription, "email") }
                    : row with { Push = false, Email = false };
            }),
        ];
    }

    /// <summary>The user's matrix in effect (see <see cref="Rules(string, bool)"/>), read inside a caller's transaction.</summary>
    public static IReadOnlyList<RuleSetting> Rules(SqliteConnection connection, SqliteTransaction? transaction, string userId, bool isAdmin) =>
        Read(connection, transaction, userId, isAdmin).Rules;

    private (IReadOnlyList<RuleSetting> Rules, IReadOnlyList<RuleSetting> Defaults) Read(string userId, bool isAdmin)
    {
        ArgumentNullException.ThrowIfNull(userId);
        using SqliteConnection connection = database.Connect();
        return Read(connection, null, userId, isAdmin);
    }

    private static (IReadOnlyList<RuleSetting> Rules, IReadOnlyList<RuleSetting> Defaults) Read(SqliteConnection connection, SqliteTransaction? transaction, string userId, bool isAdmin)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(userId);
        var stored = new Dictionary<string, RuleSetting>(StringComparer.Ordinal);
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT trigger, push, email FROM notification_rules WHERE user_id = $user;";
            command.Parameters.AddWithValue("$user", userId);
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                string trigger = reader.GetString(0);
                stored[trigger] = new RuleSetting(trigger, reader.GetInt64(1) != 0, reader.GetInt64(2) != 0);
            }
        }

        IReadOnlyList<RuleSetting> fixedDefaults = NotificationRules.Defaults(isAdmin);
        var rows = fixedDefaults.Select(fallback => stored.GetValueOrDefault(fallback.Trigger) ?? fallback).ToList();
        var defaults = fixedDefaults.ToList();
        Dictionary<string, RuleSetting> effective = rows.ToDictionary(row => row.Trigger, StringComparer.Ordinal);
        foreach (Domain.Alerts.AlertRule rule in AlertRuleStore.List(connection, transaction).Where(rule => rule.Builtin is null))
        {
            RuleSetting[] from = [.. rule.MatrixFrom.Select(trigger => effective.GetValueOrDefault(trigger)).OfType<RuleSetting>()];
            var fallback = new RuleSetting(rule.MatrixTrigger, from.Any(row => row.Push), from.Any(row => row.Email));
            defaults.Add(fallback);
            rows.Add(stored.GetValueOrDefault(rule.MatrixTrigger) ?? fallback);
        }

        return (rows, defaults);
    }

    /// <summary>The cameras the user wants to hear about; every camera when they have not said. Only ever narrows what the user may see.</summary>
    public CameraScope Cameras(string userId)
    {
        ArgumentNullException.ThrowIfNull(userId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT cameras FROM notification_scopes WHERE user_id = $user;";
        command.Parameters.AddWithValue("$user", userId);
        return command.ExecuteScalar() is string text ? CameraScopeJson.Read(text) : CameraScope.All;
    }

    /// <summary>Replaces the user's rows and camera filter in one step.</summary>
    /// <exception cref="SqliteException">There is no such user.</exception>
    public void Save(string userId, IReadOnlyList<RuleSetting> rules, CameraScope cameras)
    {
        ArgumentNullException.ThrowIfNull(userId);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(cameras);
        database.Write((connection, transaction) =>
        {
            bool switched = Notifications.SubscriptionSync.Switched(connection, transaction);
            IReadOnlyList<RuleSetting> was = switched ? Read(connection, transaction, userId, Notifications.SubscriptionSync.IsAdmin(connection, transaction, userId)).Rules : [];
            using (SqliteCommand clear = connection.CreateCommand())
            {
                clear.Transaction = transaction;
                clear.CommandText = "DELETE FROM notification_rules WHERE user_id = $user;";
                clear.Parameters.AddWithValue("$user", userId);
                clear.ExecuteNonQuery();
            }

            foreach (RuleSetting rule in rules)
            {
                using SqliteCommand insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = "INSERT OR REPLACE INTO notification_rules (user_id, trigger, push, email) VALUES ($user, $trigger, $push, $email);";
                insert.Parameters.AddWithValue("$user", userId);
                insert.Parameters.AddWithValue("$trigger", rule.Trigger);
                insert.Parameters.AddWithValue("$push", rule.Push ? 1 : 0);
                insert.Parameters.AddWithValue("$email", rule.Email ? 1 : 0);
                insert.ExecuteNonQuery();
            }

            using SqliteCommand scope = connection.CreateCommand();
            scope.Transaction = transaction;
            scope.CommandText = "INSERT INTO notification_scopes (user_id, cameras) VALUES ($user, $cameras) ON CONFLICT (user_id) DO UPDATE SET cameras = excluded.cameras;";
            scope.Parameters.AddWithValue("$user", userId);
            scope.Parameters.AddWithValue("$cameras", CameraScopeJson.Write(cameras));
            int written = scope.ExecuteNonQuery();

            // Once switched, the subscriptions are the truth; the matrix route writes them in the same step.
            if (switched)
            {
                Notifications.SubscriptionSync.Changed(connection, transaction, userId, was, (time ?? TimeProvider.System).GetUtcNow());
            }

            return written;
        });
    }

    /// <summary>
    /// Takes the right to send this change to this user by this channel. The first caller gets it, for good: a second, in
    /// this run or after a restart, is told false and sends nothing. With <paramref name="overHeld"/>, for a notice that goes, one that was
    /// held back (<see cref="DeliveryStates.Skipped"/>) gives it up: nothing was sent by it.
    /// </summary>
    public bool TryBeginDelivery(string eventId, string phase, string userId, string channel, DateTimeOffset now, bool overHeld = false)
    {
        ArgumentNullException.ThrowIfNull(eventId);
        ArgumentNullException.ThrowIfNull(phase);
        ArgumentNullException.ThrowIfNull(userId);
        ArgumentNullException.ThrowIfNull(channel);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                INSERT INTO deliveries (event_id, phase, user_id, channel, state, attempts, next_try_ms, created_ms)
                VALUES ($event, $phase, $user, $channel, 'sending', 0, NULL, $now)
                ON CONFLICT (event_id, phase, user_id, channel) DO UPDATE SET state = 'sending', attempts = 0, next_try_ms = NULL, created_ms = $now
                WHERE $over AND state = '{DeliveryStates.Skipped}';
                """;
            command.Parameters.AddWithValue("$over", overHeld);
            Bind(command, eventId, phase, userId, channel);
            command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
            return command.ExecuteNonQuery() > 0;
        });
    }

    /// <summary>
    /// Records how a delivery stands. A state that follows a send (sent, pending, failed) counts the send; skipped and sending do not.
    /// <paramref name="nextTry"/> is for <see cref="DeliveryStates.Pending"/>.
    /// </summary>
    public void FinishDelivery(string eventId, string phase, string userId, string channel, string state, DateTimeOffset? nextTry)
    {
        ArgumentNullException.ThrowIfNull(eventId);
        ArgumentNullException.ThrowIfNull(phase);
        ArgumentNullException.ThrowIfNull(userId);
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(state);
        database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE deliveries SET state = $state, next_try_ms = $next, attempts = attempts + $counted
                WHERE event_id = $event AND phase = $phase AND user_id = $user AND channel = $channel;
                """;
            Bind(command, eventId, phase, userId, channel);
            command.Parameters.AddWithValue("$state", state);
            command.Parameters.AddWithValue("$next", nextTry is { } at ? at.ToUnixTimeMilliseconds() : DBNull.Value);
            command.Parameters.AddWithValue("$counted", state is DeliveryStates.Skipped or DeliveryStates.Sending ? 0 : 1);
            return command.ExecuteNonQuery();
        });
    }

    /// <summary>The deliveries waiting for a retry whose time has come, soonest first.</summary>
    public IReadOnlyList<PendingDelivery> Due(DateTimeOffset now, int max)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT event_id, phase, user_id, channel, attempts FROM deliveries
            WHERE state = 'pending' AND next_try_ms <= $now ORDER BY next_try_ms, event_id LIMIT $max;
            """;
        command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$max", Math.Max(0, max));
        var due = new List<PendingDelivery>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            due.Add(new PendingDelivery(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), (int)reader.GetInt64(4)));
        }

        return due;
    }

    /// <summary>
    /// What a restart does with the deliveries the last run left: a send that was cut off is never repeated (it may have gone),
    /// and a retry older than <see cref="PendingLifetime"/> is dropped. A retry that is younger is kept and goes out when due.
    /// </summary>
    /// <returns>How many were set aside.</returns>
    public int SettleAtStart(DateTimeOffset now) => database.Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE deliveries SET state = 'skipped', next_try_ms = NULL
            WHERE state = 'sending' OR (state = 'pending' AND created_ms < $oldest);
            """;
        command.Parameters.AddWithValue("$oldest", (now - PendingLifetime).ToUnixTimeMilliseconds());
        return command.ExecuteNonQuery();
    });

    /// <summary>The state of one delivery, or null when there is none.</summary>
    public string? StateOf(string eventId, string phase, string userId, string channel)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT state FROM deliveries WHERE event_id = $event AND phase = $phase AND user_id = $user AND channel = $channel;";
        Bind(command, eventId, phase, userId, channel);
        return command.ExecuteScalar() as string;
    }

    /// <summary>The states of a user's deliveries about an event, every phase and channel: what "Why is this here?" says of the push.</summary>
    public IReadOnlyList<string> StatesOf(string eventId, string userId)
    {
        ArgumentNullException.ThrowIfNull(eventId);
        ArgumentNullException.ThrowIfNull(userId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT state FROM deliveries WHERE event_id = $event AND user_id = $user;";
        command.Parameters.AddWithValue("$event", eventId);
        command.Parameters.AddWithValue("$user", userId);
        var states = new List<string>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            states.Add(reader.GetString(0));
        }

        return states;
    }

    private static void Bind(SqliteCommand command, string eventId, string phase, string userId, string channel)
    {
        command.Parameters.AddWithValue("$event", eventId);
        command.Parameters.AddWithValue("$phase", phase);
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$channel", channel);
    }
}
