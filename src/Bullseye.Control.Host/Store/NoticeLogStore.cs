using Bullseye.Control.Domain.Notifications;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>One notice by one channel as the notice log keeps it: who, which subscription and filter (at which revision), which event and change, the trigger it was worded by, the channel and the level it sent, and how it went.</summary>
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
    NoticeDelivery Delivery = NoticeDelivery.Sent,
    NoticeReason? Reason = null);

/// <summary>
/// Why a notice was held back or reached no one, as the box decided it then: one of <see cref="NoticeReasons"/>; for a break or the window, when
/// the push that started it went (<paramref name="Since"/>); and the limit in force, the break or window in seconds or the hourly cap in notices.
/// </summary>
public sealed record NoticeReason(string Code, DateTimeOffset? Since = null, int? Limit = null)
{
    /// <summary>What the coalescer's hold says; null for a notice it did not hold.</summary>
    /// <param name="decision">The coalescer's answer.</param>
    /// <param name="breakTime">The break it was offered with.</param>
    public static NoticeReason? Of(CoalesceDecision decision, TimeSpan breakTime) => decision.HeldBy switch
    {
        HoldReason.Break => new(NoticeReasons.Break, decision.LastSent, (int)breakTime.TotalSeconds),
        HoldReason.OwnBreak => new(NoticeReasons.OwnBreak, decision.LastSent, (int)breakTime.TotalSeconds),
        HoldReason.Window => new(NoticeReasons.Window, decision.LastSent, (int)NoticeCoalescer.Window.TotalSeconds),
        HoldReason.HourlyCap => new(NoticeReasons.HourlyCap, null, NoticeCoalescer.MaxPerHour),
        _ => null,
    };
}

/// <summary>The codes of <see cref="NoticeReason"/>, as the notice log keeps them; the web words them.</summary>
public static class NoticeReasons
{
    /// <summary>The camera's break between pushes (<c>notifications.break_time</c>).</summary>
    public const string Break = "break";

    /// <summary>The notice's own break: its subscription's break, or an alert rule's cooldown.</summary>
    public const string OwnBreak = "own_break";

    /// <summary>One notice per user, trigger and camera in <see cref="NoticeCoalescer.Window"/>.</summary>
    public const string Window = "window";

    /// <summary>The user's <see cref="NoticeCoalescer.MaxPerHour"/> notices in an hour.</summary>
    public const string HourlyCap = "hourly_cap";

    /// <summary>A retry no longer wanted when it was due: its subscription, user, event or channel no longer allowed it.</summary>
    public const string RetryDropped = "retry_dropped";

    /// <summary>No channel reached the user: every channel of the notice's level is off.</summary>
    public const string ChannelsOff = "channels_off";

    /// <summary>No channel reached the user: the level's channels are on, but none is set up for them (no device, no address).</summary>
    public const string NotSetUp = "not_set_up";

    /// <summary>
    /// Whether a notice was held back before any send: by a break, the window or the hourly cap, or by the person's own quiet hours or pause.
    /// Not one whose send was cut off or whose retry was dropped.
    /// </summary>
    public static bool HeldBack(NoticeLogRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Result == DeliveryStates.Skipped && (row.Reason is { Code: Break or OwnBreak or Window or HourlyCap } || !NoticeDeliveries.Goes(row.Delivery));
    }
}

/// <summary>
/// The notice log in the log database (pushes keep a log of what was really sent), keyed as the delivery log is
/// (event, phase, user, channel). Each notice of the subscription path writes its row before it is sent, and the row follows the delivery's state
/// (<see cref="DeliveryStates"/>). Kept like the audit log: <see cref="AuditStore.Purge"/> removes it by the same age.
/// </summary>
public sealed class NoticeLogStore(LogDatabase database)
{
    private const string Columns = "at_ms, user_id, subscription_id, filter_id, filter_revision, event_id, phase, trigger, channel, level, result, delivery, reason, reason_since_ms, reason_limit";

    /// <summary>
    /// Writes the row of a notice about to go, or held back; false when that notice (event, phase, user, channel) has a row already. The row of
    /// one that was held back gives way to one that goes, as its delivery does (<see cref="NotificationStore.TryBeginDelivery"/>).
    /// </summary>
    public bool Begin(NoticeLogRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                DELETE FROM notice_log WHERE event_id = $event AND phase = $phase AND user_id = $user AND channel = $channel
                    AND result = '{DeliveryStates.Skipped}' AND $result <> '{DeliveryStates.Skipped}';
                INSERT OR IGNORE INTO notice_log ({Columns}, updated_ms)
                VALUES ($at, $user, $subscription, $filter, $revision, $event, $phase, $trigger, $channel, $level, $result, $delivery, $reason, $since, $limit, $at);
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
            AddReason(command, row.Reason);
            command.ExecuteNonQuery();
            command.CommandText = "SELECT changes();";
            return (long)command.ExecuteScalar()! > 0;
        });
    }

    /// <summary>
    /// The notice's result as its delivery goes on; with <paramref name="delivery"/>, what the user's delivery settings did with it too (a retry in
    /// quiet hours); with <paramref name="reason"/>, why it was held back.
    /// </summary>
    public void Finish(string eventId, string phase, string userId, string channel, string result, DateTimeOffset now, NoticeDelivery? delivery = null, NoticeReason? reason = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE notice_log SET result = $result, delivery = COALESCE($delivery, delivery),
                    reason = COALESCE($reason, reason), reason_since_ms = CASE WHEN $reason IS NULL THEN reason_since_ms ELSE $since END,
                    reason_limit = CASE WHEN $reason IS NULL THEN reason_limit ELSE $limit END, updated_ms = $now
                WHERE event_id = $event AND phase = $phase AND user_id = $user AND channel = $channel;
                """;
            command.Parameters.AddWithValue("$result", result);
            command.Parameters.AddWithValue("$delivery", delivery is { } kept ? NoticeDeliveries.Name(kept) : DBNull.Value);
            AddReason(command, reason);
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

    /// <summary>True once the subscription noticed this event at this phase, by any channel.</summary>
    public bool Noticed(string eventId, string subscriptionId, string phase)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM notice_log WHERE subscription_id = $subscription AND event_id = $event AND phase = $phase LIMIT 1;";
        command.Parameters.AddWithValue("$subscription", subscriptionId);
        command.Parameters.AddWithValue("$event", eventId);
        command.Parameters.AddWithValue("$phase", phase);
        return command.ExecuteScalar() is not null;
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
                NoticeDeliveries.Parse(reader.GetString(12)),
                ReasonAt(reader, 13))));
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
                NoticeDeliveries.Parse(reader.GetString(11)),
                ReasonAt(reader, 12)));
        }

        return rows;
    }

    private static void AddReason(SqliteCommand command, NoticeReason? reason)
    {
        command.Parameters.AddWithValue("$reason", (object?)reason?.Code ?? DBNull.Value);
        command.Parameters.AddWithValue("$since", reason?.Since is { } since ? since.ToUnixTimeMilliseconds() : DBNull.Value);
        command.Parameters.AddWithValue("$limit", (object?)reason?.Limit ?? DBNull.Value);
    }

    /// <summary>The reason in the three columns from <paramref name="at"/>: code, since, limit; null when the row has none.</summary>
    private static NoticeReason? ReasonAt(SqliteDataReader reader, int at) => reader.IsDBNull(at)
        ? null
        : new NoticeReason(
            reader.GetString(at),
            reader.IsDBNull(at + 1) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(at + 1)),
            reader.IsDBNull(at + 2) ? null : (int)reader.GetInt64(at + 2));
}
