using System.Security.Cryptography;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Host.Alerts;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>A personal view of the Alerts feed: a user's own saved filter, a tab of the feed. It has no priority, review state or actions.</summary>
public sealed record FeedView(string Id, string UserId, string Name, FeedFilter Filter, int Position, DateTimeOffset Updated);

/// <summary>Why a view was not written.</summary>
public enum FeedViewRefusal
{
    None,
    NotFound,
    NameTaken,
    TooMany,

    /// <summary>The user has the most private filters already, and a view is one of them (R10).</summary>
    TooManyFilters,
}

/// <summary>
/// The users' views of the feed (<c>feed_views</c>, control database): each user's own, at most <see cref="MaxViews"/>, names of 1 to
/// <see cref="MaxNameLength"/> characters unique per user whatever the case. A view goes with its user (the foreign key cascades). Nothing
/// here is secret. May be used from several threads at once.
/// </summary>
public sealed class FeedViewStore(ControlDatabase database, TimeProvider time)
{
    public const int MaxViews = 20;
    public const int MaxNameLength = 60;

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    /// <summary>The user's views, in their order.</summary>
    public IReadOnlyList<FeedView> List(string userId)
    {
        ArgumentNullException.ThrowIfNull(userId);
        var views = new List<FeedView>();
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT id, user_id, name, filter, position, updated_ms FROM feed_views WHERE user_id = $user ORDER BY position, id;";
        command.Parameters.AddWithValue("$user", userId);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            views.Add(new FeedView(
                reader.GetString(0), reader.GetString(1), reader.GetString(2),
                FeedFilter.FromJson(reader.GetString(3)) ?? FeedFilter.Any, // a filter this release cannot read shows everything
                reader.GetInt32(4), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(5))));
        }

        return views;
    }

    /// <summary>The user's view; null when they have none of that id.</summary>
    public FeedView? Find(string userId, string id) => List(userId).FirstOrDefault(view => view.Id == id);

    /// <summary>Adds a view at the end of the user's tabs.</summary>
    public (FeedView? View, FeedViewRefusal Refusal) Add(string userId, string name, FeedFilter filter)
    {
        ArgumentNullException.ThrowIfNull(userId);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(filter);
        DateTimeOffset now = time.GetUtcNow();
        string id = GlobalIds.New(now, Random);
        return Run(() => database.Write((connection, transaction) =>
        {
            if (Count(connection, transaction, userId) >= MaxViews)
            {
                return ((FeedView?)null, FeedViewRefusal.TooMany);
            }

            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO feed_views (id, user_id, name, filter, position, updated_ms)
                VALUES ($id, $user, $name, $filter, (SELECT COALESCE(MAX(position) + 1, 0) FROM feed_views WHERE user_id = $user), $now)
                RETURNING position;
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$user", userId);
            command.Parameters.AddWithValue("$name", name);
            command.Parameters.AddWithValue("$filter", filter.ToJson());
            command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
            int position = Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
            FilterSync.View(connection, transaction, id, userId, name, filter, now);
            return (new FeedView(id, userId, name, filter, position, DateTimeOffset.FromUnixTimeMilliseconds(now.ToUnixTimeMilliseconds())), FeedViewRefusal.None);
        }));
    }

    /// <summary>Renames the user's view or changes its filter.</summary>
    public (FeedView? View, FeedViewRefusal Refusal) Update(string userId, string id, string name, FeedFilter filter)
    {
        ArgumentNullException.ThrowIfNull(userId);
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(filter);
        long now = time.GetUtcNow().ToUnixTimeMilliseconds();
        (FeedView? _, FeedViewRefusal refusal) = Run(() => database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE feed_views SET name = $name, filter = $filter, updated_ms = $now WHERE id = $id AND user_id = $user;";
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$user", userId);
            command.Parameters.AddWithValue("$name", name);
            command.Parameters.AddWithValue("$filter", filter.ToJson());
            command.Parameters.AddWithValue("$now", now);
            if (command.ExecuteNonQuery() == 0)
            {
                return ((FeedView?)null, FeedViewRefusal.NotFound);
            }

            FilterSync.View(connection, transaction, id, userId, name, filter, DateTimeOffset.FromUnixTimeMilliseconds(now));
            return (null, FeedViewRefusal.None);
        }));
        return refusal == FeedViewRefusal.None ? (Find(userId, id), refusal) : (null, refusal);
    }

    /// <summary>Deletes the user's view.</summary>
    /// <returns>False when they had none of that id.</returns>
    public bool Delete(string userId, string id)
    {
        ArgumentNullException.ThrowIfNull(userId);
        ArgumentNullException.ThrowIfNull(id);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM feed_views WHERE id = $id AND user_id = $user;";
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$user", userId);
            if (command.ExecuteNonQuery() == 0)
            {
                return false;
            }

            FilterSync.ViewGone(connection, transaction, id, userId);
            return true;
        });
    }

    /// <summary>Puts the user's views in the order given, which must name each of them once.</summary>
    /// <returns>False when the ids are not exactly the user's views.</returns>
    public bool Order(string userId, IReadOnlyList<string> ids)
    {
        ArgumentNullException.ThrowIfNull(userId);
        ArgumentNullException.ThrowIfNull(ids);
        return database.Write((connection, transaction) =>
        {
            var have = new HashSet<string>(StringComparer.Ordinal);
            using (SqliteCommand read = connection.CreateCommand())
            {
                read.Transaction = transaction;
                read.CommandText = "SELECT id FROM feed_views WHERE user_id = $user;";
                read.Parameters.AddWithValue("$user", userId);
                using SqliteDataReader reader = read.ExecuteReader();
                while (reader.Read())
                {
                    have.Add(reader.GetString(0));
                }
            }

            if (ids.Count != have.Count || !have.SetEquals(ids))
            {
                return false;
            }

            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE feed_views SET position = $position WHERE id = $id AND user_id = $user;";
            command.Parameters.AddWithValue("$user", userId);
            SqliteParameter position = command.Parameters.Add("$position", SqliteType.Integer);
            SqliteParameter id = command.Parameters.Add("$id", SqliteType.Text);
            for (int i = 0; i < ids.Count; i++)
            {
                position.Value = i;
                id.Value = ids[i];
                command.ExecuteNonQuery();
            }

            return true;
        });
    }

    private static int Count(SqliteConnection connection, SqliteTransaction transaction, string userId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM feed_views WHERE user_id = $user;";
        command.Parameters.AddWithValue("$user", userId);
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static (FeedView? View, FeedViewRefusal Refusal) Run(Func<(FeedView?, FeedViewRefusal)> write)
    {
        try
        {
            return write();
        }
        catch (SqliteException failure) when (failure.SqliteErrorCode == 19 && failure.Message.Contains("UNIQUE", StringComparison.Ordinal))
        {
            return (null, FeedViewRefusal.NameTaken);
        }
        catch (SqliteException failure) when (failure.SqliteErrorCode == 19 && failure.Message.Contains("private filters", StringComparison.Ordinal))
        {
            return (null, FeedViewRefusal.TooManyFilters);
        }
        catch (SqliteException failure) when (failure.SqliteErrorCode == 19 && failure.Message.Contains("At most", StringComparison.Ordinal))
        {
            return (null, FeedViewRefusal.TooMany);
        }
    }
}
