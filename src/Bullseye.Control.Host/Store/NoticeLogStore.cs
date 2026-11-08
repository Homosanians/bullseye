using Bullseye.Control.Domain.Notifications;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>One notice by one channel as the notice log keeps it (R6): who, which subscription and filter (at which revision), which event and change, the trigger it was worded by, the channel and the level it sent, and how it went.</summary>
public sealed record NoticeLogRow(
    DateTimeOffset At,
    string UserId,
    string SubscriptionId,
    string FilterId,
    int FilterRevision,
    string EventId,
    string Phase,
    string Trigger,
    string Channel,
    NoticeLevel Level,
    string Result,
    NoticeDelivery Delivery = NoticeDelivery.Sent);

/// <summary>
/// The notice log in the log database (R6: "Keep a log for pushes to see the truth"), keyed as the delivery log is
/// (event, phase, user, channel). Each notice of the subscription path writes its row before it is sent, and the row follows the delivery's state
/// (<see cref="DeliveryStates"/>). Kept like the audit log: <see cref="AuditStore.Purge"/> removes it by the same age.
/// </summary>
public sealed class NoticeLogStore(LogDatabase database)
{
    private const string Columns = "at_ms, user_id, subscription_id, filter_id, filter_revision, event_id, phase, trigger, channel, level, result, delivery";

    /// <summary>Writes the row of a notice about to go; false when that notice (event, phase, user, channel) has a row already.</summary>
    public bool Begin(NoticeLogRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                INSERT OR IGNORE INTO notice_log ({Columns}, updated_ms)
                VALUES ($at, $user, $subscription, $filter, $revision, $event, $phase, $trigger, $channel, $level, $result, $delivery, $at);
                """;
            command.Parameters.AddWithValue("$at", row.At.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$user", row.UserId);
            command.Parameters.AddWithValue("$subscription", row.SubscriptionId);
            command.Parameters.AddWithValue("$filter", row.FilterId);
            command.Parameters.AddWithValue("$revision", row.FilterRevision);
            command.Parameters.AddWithValue("$event", row.EventId);
            command.Parameters.AddWithValue("$phase", row.Phase);
            command.Parameters.AddWithValue("$trigger", row.Trigger);
            command.Parameters.AddWithValue("$channel", row.Channel);
            command.Parameters.AddWithValue("$level", NoticeLevels.Name(row.Level));
            command.Parameters.AddWithValue("$result", row.Result);
            command.Parameters.AddWithValue("$delivery", NoticeDeliveries.Name(row.Delivery));
            return command.ExecuteNonQuery() > 0;
        });
    }

    /// <summary>The notice's result as its delivery goes on; with <paramref name="delivery"/>, what the user's delivery settings did with it too (a retry in quiet hours).</summary>
    public void Finish(string eventId, string phase, string userId, string channel, string result, DateTimeOffset now, NoticeDelivery? delivery = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE notice_log SET result = $result, delivery = COALESCE($delivery, delivery), updated_ms = $now
                WHERE event_id = $event AND phase = $phase AND user_id = $user AND channel = $channel;
                """;
            command.Parameters.AddWithValue("$result", result);
            command.Parameters.AddWithValue("$delivery", delivery is { } kept ? NoticeDeliveries.Name(kept) : DBNull.Value);
            command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$event", eventId);
            command.Parameters.AddWithValue("$phase", phase);
            command.Parameters.AddWithValue("$user", userId);
            command.Parameters.AddWithValue("$channel", channel);
            return command.ExecuteNonQuery();
        });
    }

    /// <summary>The row of a notice; null when there is none.</summary>
    public NoticeLogRow? Find(string eventId, string phase, string userId, string channel)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM notice_log WHERE event_id = $event AND phase = $phase AND user_id = $user AND channel = $channel;";
        command.Parameters.AddWithValue("$event", eventId);
        command.Parameters.AddWithValue("$phase", phase);
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$channel", channel);
        return Read(command).FirstOrDefault();
    }

    /// <summary>The rows of one event, of one user or of everyone, oldest first, at most <paramref name="max"/> ("Why is this here?").</summary>
    public IReadOnlyList<NoticeLogRow> ForEvent(string eventId, string? userId, int max)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM notice_log WHERE event_id = $event AND ($user IS NULL OR user_id = $user) ORDER BY id LIMIT $max;";
        command.Parameters.AddWithValue("$event", eventId);
        command.Parameters.AddWithValue("$user", (object?)userId ?? DBNull.Value);
        command.Parameters.AddWithValue("$max", Math.Max(0, max));
        return Read(command);
    }

    /// <summary>True once the subscription noticed this event, by any channel: one notice per track per subscription.</summary>
    public bool Noticed(string eventId, string subscriptionId)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM notice_log WHERE subscription_id = $subscription AND event_id = $event LIMIT 1;";
        command.Parameters.AddWithValue("$subscription", subscriptionId);
        command.Parameters.AddWithValue("$event", eventId);
        return command.ExecuteScalar() is not null;
    }

    /// <summary>
    /// One user's notices per filter (the Notifications tab): how many since <paramref name="since"/> (each event's change once, whichever
    /// channels it went by) and when the newest was, for every filter that ever noticed them while the log keeps it.
    /// </summary>
    public IReadOnlyList<(string FilterId, int Since, DateTimeOffset Last)> Activity(string userId, DateTimeOffset since)
    {
        ArgumentNullException.ThrowIfNull(userId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT filter_id, COUNT(DISTINCT CASE WHEN at_ms >= $since THEN event_id || ' ' || phase END), MAX(at_ms)
            FROM notice_log WHERE user_id = $user GROUP BY filter_id ORDER BY filter_id;
            """;
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$since", since.ToUnixTimeMilliseconds());
        var rows = new List<(string, int, DateTimeOffset)>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((reader.GetString(0), (int)reader.GetInt64(1), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2))));
        }

        return rows;
    }

    /// <summary>The newest rows, of one user or of everyone, newest first.</summary>
    public IReadOnlyList<NoticeLogRow> Newest(string? userId, int max)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM notice_log WHERE $user IS NULL OR user_id = $user ORDER BY id DESC LIMIT $max;";
        command.Parameters.AddWithValue("$user", (object?)userId ?? DBNull.Value);
        command.Parameters.AddWithValue("$max", Math.Max(0, max));
        return Read(command);
    }

    /// <summary>A page of rows, of one user or of everyone, newest first, below the row <paramref name="beforeId"/> (none: from the newest); each with its id.</summary>
    public IReadOnlyList<(long Id, NoticeLogRow Row)> Page(string? userId, long? beforeId, int max)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT id, {Columns} FROM notice_log
            WHERE ($user IS NULL OR user_id = $user) AND ($before IS NULL OR id < $before)
            ORDER BY id DESC LIMIT $max;
            """;
        command.Parameters.AddWithValue("$user", (object?)userId ?? DBNull.Value);
        command.Parameters.AddWithValue("$before", (object?)beforeId ?? DBNull.Value);
        command.Parameters.AddWithValue("$max", Math.Max(0, max));
        var rows = new List<(long, NoticeLogRow)>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((reader.GetInt64(0), new NoticeLogRow(
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(1)),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                (int)reader.GetInt64(5),
                reader.GetString(6),
                reader.GetString(7),
                reader.GetString(8),
                reader.GetString(9),
                NoticeLevels.Parse(reader.GetString(10)) ?? NoticeLevel.Normal,
                reader.GetString(11),
                NoticeDeliveries.Parse(reader.GetString(12)))));
        }

        return rows;
    }

    private static List<NoticeLogRow> Read(SqliteCommand command)
    {
        var rows = new List<NoticeLogRow>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new NoticeLogRow(
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(0)),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                (int)reader.GetInt64(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.GetString(7),
                reader.GetString(8),
                NoticeLevels.Parse(reader.GetString(9)) ?? NoticeLevel.Normal,
                reader.GetString(10),
                NoticeDeliveries.Parse(reader.GetString(11))));
        }

        return rows;
    }
}
