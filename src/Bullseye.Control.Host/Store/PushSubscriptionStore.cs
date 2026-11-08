using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// One browser or phone that agreed to be pushed to. <paramref name="Endpoint"/>, <paramref name="P256dh"/> and
/// <paramref name="Auth"/> let anyone send to the device, so they are never logged, never shown after they are stored, and not
/// printed by this record.
/// </summary>
public sealed record PushSubscriptionRecord(string Id, string UserId, string Endpoint, byte[] P256dh, byte[] Auth, string Label, DateTimeOffset CreatedUtc, DateTimeOffset? LastDeliveredUtc, int Failures)
{
    /// <summary>After this many failures in a row the device is shown as failing.</summary>
    public const int FailingFrom = 3;

    public bool IsFailing => Failures >= FailingFrom;

    public override string ToString() => nameof(PushSubscriptionRecord);
}

/// <summary>
/// The devices users receive push on (<c>push_subscriptions</c>). They go with their user when the user is deleted (foreign key).
/// May be used from several threads at once.
/// </summary>
public sealed class PushSubscriptionStore(ControlDatabase database, TimeProvider time)
{
    private const string Columns = "id, user_id, endpoint, p256dh, auth, label, created_ms, last_delivered_ms, failures";

    /// <summary>The user's devices, oldest first.</summary>
    public IReadOnlyList<PushSubscriptionRecord> ForUser(string userId)
    {
        ArgumentNullException.ThrowIfNull(userId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM push_subscriptions WHERE user_id = $user ORDER BY created_ms, id;";
        command.Parameters.AddWithValue("$user", userId);
        var devices = new List<PushSubscriptionRecord>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            devices.Add(Read(reader));
        }

        return devices;
    }

    /// <summary>One device of any user, or null; the push channel reads it to send.</summary>
    public PushSubscriptionRecord? Find(string subscriptionId)
    {
        ArgumentNullException.ThrowIfNull(subscriptionId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM push_subscriptions WHERE id = $id;";
        command.Parameters.AddWithValue("$id", subscriptionId);
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    /// <summary>
    /// Keeps a device for the user. An endpoint that is stored already moves to this user, whoever had it (a browser that
    /// signs in as someone else is pushed to for them, no longer for the last), keeping its id and starting its failures again.
    /// </summary>
    /// <exception cref="SqliteException">There is no such user.</exception>
    public PushSubscriptionRecord Add(string userId, string endpoint, byte[] p256dh, byte[] auth, string label)
    {
        ArgumentNullException.ThrowIfNull(userId);
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(p256dh);
        ArgumentNullException.ThrowIfNull(auth);
        ArgumentNullException.ThrowIfNull(label);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO push_subscriptions (id, user_id, endpoint, p256dh, auth, label, created_ms, last_delivered_ms, failures)
                VALUES ($id, $user, $endpoint, $p256dh, $auth, $label, $created, NULL, 0)
                ON CONFLICT (endpoint) DO UPDATE SET p256dh = excluded.p256dh, auth = excluded.auth,
                    label = CASE WHEN push_subscriptions.named = 1 AND push_subscriptions.user_id = excluded.user_id THEN push_subscriptions.label ELSE excluded.label END,
                    named = CASE WHEN push_subscriptions.user_id = excluded.user_id THEN push_subscriptions.named ELSE 0 END,
                    user_id = excluded.user_id, failures = 0;
                """;
            command.Parameters.AddWithValue("$id", Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)));
            command.Parameters.AddWithValue("$user", userId);
            command.Parameters.AddWithValue("$endpoint", endpoint);
            command.Parameters.AddWithValue("$p256dh", p256dh);
            command.Parameters.AddWithValue("$auth", auth);
            command.Parameters.AddWithValue("$label", label);
            command.Parameters.AddWithValue("$created", time.GetUtcNow().ToUnixTimeMilliseconds());
            command.ExecuteNonQuery();

            using SqliteCommand read = connection.CreateCommand();
            read.Transaction = transaction;
            read.CommandText = $"SELECT {Columns} FROM push_subscriptions WHERE endpoint = $endpoint;";
            read.Parameters.AddWithValue("$endpoint", endpoint);
            using SqliteDataReader reader = read.ExecuteReader();
            reader.Read();
            return Read(reader);
        });
    }

    /// <summary>Names one of the user's own devices; the name is kept when the browser subscribes again.</summary>
    /// <returns>The device as named; null when the user has no such device (another user's is not theirs to name).</returns>
    public PushSubscriptionRecord? Rename(string userId, string subscriptionId, string label)
    {
        ArgumentNullException.ThrowIfNull(userId);
        ArgumentNullException.ThrowIfNull(subscriptionId);
        ArgumentNullException.ThrowIfNull(label);
        bool renamed = database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE push_subscriptions SET label = $label, named = 1 WHERE id = $id AND user_id = $user;";
            command.Parameters.AddWithValue("$label", label);
            command.Parameters.AddWithValue("$id", subscriptionId);
            command.Parameters.AddWithValue("$user", userId);
            return command.ExecuteNonQuery() > 0;
        });
        return renamed ? Find(subscriptionId) : null;
    }

    /// <summary>Forgets one of the user's own devices.</summary>
    /// <returns>False when the user has no such device (another user's is not theirs to remove).</returns>
    public bool Remove(string userId, string subscriptionId)
    {
        ArgumentNullException.ThrowIfNull(userId);
        ArgumentNullException.ThrowIfNull(subscriptionId);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM push_subscriptions WHERE id = $id AND user_id = $user;";
            command.Parameters.AddWithValue("$id", subscriptionId);
            command.Parameters.AddWithValue("$user", userId);
            return command.ExecuteNonQuery() > 0;
        });
    }

    /// <summary>A push reached the device: its failures start again.</summary>
    public void Delivered(string subscriptionId, DateTimeOffset at) => Change(
        "UPDATE push_subscriptions SET last_delivered_ms = $at, failures = 0 WHERE id = $id;",
        subscriptionId,
        at.ToUnixTimeMilliseconds());

    /// <summary>A push to the device failed: failures + 1.</summary>
    public void Failed(string subscriptionId) => Change("UPDATE push_subscriptions SET failures = failures + 1 WHERE id = $id;", subscriptionId, null);

    /// <summary>The push service says the device is gone (404 or 410): it is deleted.</summary>
    public void Gone(string subscriptionId) => Change("DELETE FROM push_subscriptions WHERE id = $id;", subscriptionId, null);

    private void Change(string sql, string subscriptionId, long? at)
    {
        ArgumentNullException.ThrowIfNull(subscriptionId);
        database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            command.Parameters.AddWithValue("$id", subscriptionId);
            if (at is { } value)
            {
                command.Parameters.AddWithValue("$at", value);
            }

            return command.ExecuteNonQuery();
        });
    }

    private static PushSubscriptionRecord Read(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetString(2),
        (byte[])reader.GetValue(3),
        (byte[])reader.GetValue(4),
        reader.GetString(5),
        DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6)),
        reader.IsDBNull(7) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(7)),
        (int)reader.GetInt64(8));
}
