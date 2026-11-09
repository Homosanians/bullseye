using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>What <see cref="ListCooldowns.Offer"/> decided: push now, saying how many matches the cooldown held since the last push; or hold.</summary>
public readonly record struct ListCooldownDecision(bool Push, int Held);

/// <summary>
/// The cooldown of a list's matches (1f D14, the "a cooldown of its own per list"): <c>list_cooldowns</c> in <c>control.sqlite</c>,
/// one row per (list, identity, camera). After a push about an identity of a list on a camera, its next matches there are held and counted
/// until the cooldown ends; the next push says how many. It replaces the camera's break for list matches. Kept on the disk, so a restart
/// neither forgets a cooldown nor its count. Deleting the list or the identity takes its rows (the keys cascade).
/// </summary>
public sealed class ListCooldowns(ControlDatabase database)
{
    /// <summary>
    /// A match of <paramref name="identityId"/> on <paramref name="listId"/> seen on <paramref name="cameraId"/> at <paramref name="now"/>: a
    /// push when the last push is <paramref name="cooldown"/> or more ago (or there was none), else held and counted. A list or identity
    /// that is gone holds nothing and is a push with nothing held.
    /// </summary>
    public ListCooldownDecision Offer(string listId, string identityId, string cameraId, DateTimeOffset now, TimeSpan cooldown)
    {
        ArgumentNullException.ThrowIfNull(listId);
        ArgumentNullException.ThrowIfNull(identityId);
        ArgumentNullException.ThrowIfNull(cameraId);
        long at = now.ToUnixTimeMilliseconds();
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand read = connection.CreateCommand();
            read.Transaction = transaction;
            read.CommandText = "SELECT last_push_ms, held FROM list_cooldowns WHERE list_id = $list AND identity_id = $identity AND camera_id = $camera;";
            read.Parameters.AddWithValue("$list", listId);
            read.Parameters.AddWithValue("$identity", identityId);
            read.Parameters.AddWithValue("$camera", cameraId);
            long? last = null;
            int held = 0;
            using (SqliteDataReader reader = read.ExecuteReader())
            {
                if (reader.Read())
                {
                    last = reader.GetInt64(0);
                    held = reader.GetInt32(1);
                }
            }

            using SqliteCommand write = connection.CreateCommand();
            write.Transaction = transaction;
            write.Parameters.AddWithValue("$list", listId);
            write.Parameters.AddWithValue("$identity", identityId);
            write.Parameters.AddWithValue("$camera", cameraId);
            write.Parameters.AddWithValue("$at", at);
            if (last is { } pushed && at >= pushed && at - pushed < (long)cooldown.TotalMilliseconds)
            {
                write.CommandText = "UPDATE list_cooldowns SET held = held + 1 WHERE list_id = $list AND identity_id = $identity AND camera_id = $camera;";
                write.ExecuteNonQuery();
                return new ListCooldownDecision(false, 0);
            }

            // The row takes its module from the list; a list or identity that is gone (or of another module) writes none.
            write.CommandText = """
                INSERT INTO list_cooldowns (list_id, identity_id, camera_id, module, last_push_ms, held)
                SELECT l.id, i.id, $camera, l.module, $at, 0 FROM lists l JOIN identities i ON i.module = l.module WHERE l.id = $list AND i.id = $identity
                ON CONFLICT (list_id, identity_id, camera_id) DO UPDATE SET last_push_ms = excluded.last_push_ms, held = 0;
                """;
            write.ExecuteNonQuery();
            return new ListCooldownDecision(true, held);
        });
    }
}
