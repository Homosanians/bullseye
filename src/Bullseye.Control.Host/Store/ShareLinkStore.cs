using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// A share link of a case as it is stored. <paramref name="Id"/> is the link's 16 random bytes in lower-case hex: the id the owner
/// sees and revokes by, never the token (the token is the id with its MAC, and only the link holds it).
/// </summary>
/// <param name="CreatedBy">The id of the user who made it; the link serves only what that user may still export.</param>
public sealed record ShareLinkRecord(string Id, string CaseId, string CreatedBy, DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc, int MaxViewers, DateTimeOffset? RevokedUtc)
{
    /// <summary>Neither revoked nor expired at <paramref name="now"/>.</summary>
    public bool IsActive(DateTimeOffset now) => RevokedUtc is null && now < ExpiresUtc;

    /// <summary><c>active</c>, <c>expired</c> or <c>revoked</c>, as the owner sees it.</summary>
    public string State(DateTimeOffset now) => RevokedUtc is not null ? "revoked" : now < ExpiresUtc ? "active" : "expired";
}

/// <summary>A link with the number of devices it has let in.</summary>
public sealed record ShareLinkView(ShareLinkRecord Link, int Viewers);

/// <summary>What <see cref="ShareLinkStore.Admit"/> did with a device.</summary>
public enum ViewerAdmission
{
    /// <summary>The device was let in before; it is let in again.</summary>
    Known,

    /// <summary>A new device, and there was room for it.</summary>
    Added,

    /// <summary>A new device, and every place of the link is taken.</summary>
    Full,
}

/// <summary>
/// Share links (<c>share_links</c>) and the devices each has let in (<c>share_viewers</c>, one row per link and device, the device by
/// the SHA-256 of its viewer cookie). May be used from several threads at once.
/// <para>
/// Not sealed so that a test can count <see cref="Find"/>: a token with a wrong MAC must never reach it.
/// </para>
/// </summary>
public class ShareLinkStore(ControlDatabase database)
{
    /// <summary>How long after a link expired or was revoked it and its devices are deleted.</summary>
    public static readonly TimeSpan KeptAfterEnd = TimeSpan.FromDays(30);

    /// <summary>How often a known device's last visit is written.</summary>
    public static readonly TimeSpan SeenEvery = TimeSpan.FromHours(1);

    private const string Columns = "id, case_id, created_by, created_ms, expires_ms, max_viewers, revoked_ms";

    /// <summary>Makes a link with a new random id.</summary>
    public ShareLinkRecord Create(string caseId, string createdBy, DateTimeOffset created, DateTimeOffset expires, int maxViewers)
    {
        ArgumentNullException.ThrowIfNull(caseId);
        ArgumentNullException.ThrowIfNull(createdBy);
        byte[] id = RandomNumberGenerator.GetBytes(16);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO share_links (id, case_id, created_by, created_ms, expires_ms, max_viewers, revoked_ms)
                VALUES ($id, $case, $by, $created, $expires, $max, NULL);
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$case", caseId);
            command.Parameters.AddWithValue("$by", createdBy);
            command.Parameters.AddWithValue("$created", created.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$expires", expires.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$max", maxViewers);
            command.ExecuteNonQuery();
            return new ShareLinkRecord(Convert.ToHexStringLower(id), caseId, createdBy, Ms(created.ToUnixTimeMilliseconds()), Ms(expires.ToUnixTimeMilliseconds()), maxViewers, null);
        });
    }

    /// <summary>The link with this id, or null.</summary>
    public virtual ShareLinkRecord? Find(byte[] id)
    {
        ArgumentNullException.ThrowIfNull(id);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM share_links WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    /// <summary>The links of a case with their device counts, the newest first.</summary>
    public IReadOnlyList<ShareLinkView> ForCase(string caseId)
    {
        ArgumentNullException.ThrowIfNull(caseId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT l.id, l.case_id, l.created_by, l.created_ms, l.expires_ms, l.max_viewers, l.revoked_ms,
                   (SELECT COUNT(*) FROM share_viewers v WHERE v.link_id = l.id)
            FROM share_links l WHERE l.case_id = $case ORDER BY l.created_ms DESC, l.id;
            """;
        command.Parameters.AddWithValue("$case", caseId);
        var found = new List<ShareLinkView>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            found.Add(new ShareLinkView(Read(reader), reader.GetInt32(7)));
        }

        return found;
    }

    /// <summary>Revokes a link of this case; a link revoked already keeps its first time.</summary>
    /// <returns>False when the case has no such link.</returns>
    public bool Revoke(string caseId, byte[] id, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(caseId);
        ArgumentNullException.ThrowIfNull(id);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE share_links SET revoked_ms = COALESCE(revoked_ms, $now) WHERE id = $id AND case_id = $case;";
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$case", caseId);
            command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
            return command.ExecuteNonQuery() > 0;
        });
    }

    /// <summary>
    /// Lets a device in: one it let in before always, a new one while the link has fewer than <paramref name="maxViewers"/>. The count
    /// and the insert are one transaction, so two new devices at once cannot both take the last place. A known device is a read only
    /// (a player asks for every segment); its <c>last_ms</c> is written at most once in <see cref="SeenEvery"/>.
    /// </summary>
    public ViewerAdmission Admit(byte[] linkId, byte[] viewerHash, int maxViewers, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(linkId);
        ArgumentNullException.ThrowIfNull(viewerHash);
        long at = now.ToUnixTimeMilliseconds();
        if (LastSeen(linkId, viewerHash) is { } last)
        {
            if (at - last >= (long)SeenEvery.TotalMilliseconds || at < last)
            {
                database.Write((connection, transaction) =>
                {
                    using SqliteCommand touch = connection.CreateCommand();
                    touch.Transaction = transaction;
                    touch.CommandText = "UPDATE share_viewers SET last_ms = $now WHERE link_id = $link AND viewer_hash = $viewer;";
                    touch.Parameters.AddWithValue("$link", linkId);
                    touch.Parameters.AddWithValue("$viewer", viewerHash);
                    touch.Parameters.AddWithValue("$now", at);
                    return touch.ExecuteNonQuery();
                });
            }

            return ViewerAdmission.Known;
        }

        return database.Write((connection, transaction) =>
        {
            // Asked again inside the transaction: the same device may have come in by another request since the read.
            using (SqliteCommand known = connection.CreateCommand())
            {
                known.Transaction = transaction;
                known.CommandText = "SELECT 1 FROM share_viewers WHERE link_id = $link AND viewer_hash = $viewer;";
                known.Parameters.AddWithValue("$link", linkId);
                known.Parameters.AddWithValue("$viewer", viewerHash);
                if (known.ExecuteScalar() is not null)
                {
                    return ViewerAdmission.Known;
                }
            }

            using (SqliteCommand count = connection.CreateCommand())
            {
                count.Transaction = transaction;
                count.CommandText = "SELECT COUNT(*) FROM share_viewers WHERE link_id = $link;";
                count.Parameters.AddWithValue("$link", linkId);
                if (Convert.ToInt64(count.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) >= maxViewers)
                {
                    return ViewerAdmission.Full;
                }
            }

            using SqliteCommand insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO share_viewers (link_id, viewer_hash, first_ms, last_ms) VALUES ($link, $viewer, $now, $now);";
            insert.Parameters.AddWithValue("$link", linkId);
            insert.Parameters.AddWithValue("$viewer", viewerHash);
            insert.Parameters.AddWithValue("$now", at);
            insert.ExecuteNonQuery();
            return ViewerAdmission.Added;
        });
    }

    /// <summary>The latest expiry among the links this device was let in by, or null: how long its cookie must last.</summary>
    public DateTimeOffset? LatestExpiry(byte[] viewerHash)
    {
        ArgumentNullException.ThrowIfNull(viewerHash);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT MAX(l.expires_ms) FROM share_viewers v JOIN share_links l ON l.id = v.link_id WHERE v.viewer_hash = $viewer AND l.revoked_ms IS NULL;";
        command.Parameters.AddWithValue("$viewer", viewerHash);
        object? value = command.ExecuteScalar();
        return value is long ms ? Ms(ms) : null;
    }

    /// <summary>Deletes the links that expired or were revoked more than <see cref="KeptAfterEnd"/> before <paramref name="now"/>, with their devices.</summary>
    /// <returns>How many links were deleted.</returns>
    public int Purge(DateTimeOffset now)
    {
        long before = (now - KeptAfterEnd).ToUnixTimeMilliseconds();
        return database.Write((connection, transaction) =>
        {
            const string Ended = "SELECT id FROM share_links WHERE expires_ms < $before OR revoked_ms < $before";
            using (SqliteCommand viewers = connection.CreateCommand())
            {
                viewers.Transaction = transaction;
                viewers.CommandText = $"DELETE FROM share_viewers WHERE link_id IN ({Ended});";
                viewers.Parameters.AddWithValue("$before", before);
                viewers.ExecuteNonQuery();
            }

            using SqliteCommand links = connection.CreateCommand();
            links.Transaction = transaction;
            links.CommandText = "DELETE FROM share_links WHERE expires_ms < $before OR revoked_ms < $before;";
            links.Parameters.AddWithValue("$before", before);
            return links.ExecuteNonQuery();
        });
    }

    private long? LastSeen(byte[] linkId, byte[] viewerHash)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT last_ms FROM share_viewers WHERE link_id = $link AND viewer_hash = $viewer;";
        command.Parameters.AddWithValue("$link", linkId);
        command.Parameters.AddWithValue("$viewer", viewerHash);
        return command.ExecuteScalar() is long last ? last : null;
    }

    private static ShareLinkRecord Read(SqliteDataReader reader) => new(
        Convert.ToHexStringLower((byte[])reader.GetValue(0)),
        reader.GetString(1),
        reader.GetString(2),
        Ms(reader.GetInt64(3)),
        Ms(reader.GetInt64(4)),
        reader.GetInt32(5),
        reader.IsDBNull(6) ? null : Ms(reader.GetInt64(6)));

    private static DateTimeOffset Ms(long unixMs) => DateTimeOffset.FromUnixTimeMilliseconds(unixMs);
}
