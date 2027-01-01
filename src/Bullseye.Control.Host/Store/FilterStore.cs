using System.Globalization;
using System.Security.Cryptography;
using Bullseye.Control.Domain.Filters;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>Why a filter was not written.</summary>
public enum FilterRefusal
{
    None,
    NameTaken,

    /// <summary>The owner has <see cref="FilterLimits.MaxPrivatePerUser"/> private filters already.</summary>
    TooMany,

    /// <summary>There is no such filter.</summary>
    NotFound,

    /// <summary>A built-in filter (All events, Detections, a system filter) is not changed or deleted.</summary>
    BuiltIn,

    /// <summary>A module's filter is renamed and deleted through the list it was made with; alone, the list would point at nothing or at another name.</summary>
    OfModule,

    /// <summary>
    /// A module's filter keeps the list it was made with and takes no other, beside it or in an OR group: with another condition beside its own the
    /// list would look followed and tell no one, and with another list in it, it would tell of that one under the first one's name.
    /// </summary>
    KeepsItsList,

    /// <summary>A public filter is not made private: others have placed it, subscribed to it, or carry rules on it.</summary>
    NotToPrivate,

    /// <summary>A place names a filter the user may not use, or a system filter, or one filter twice.</summary>
    BadPlace,

    /// <summary>The caller's check inside the write refused it.</summary>
    Checked,
}

/// <summary>Where a user put a filter: its place in their list, pinned, hidden.</summary>
public sealed record FilterPlace(string FilterId, int Position, bool Pinned, bool Hidden);

/// <summary>
/// The filters (<c>filters</c>, <c>filter_places</c>, control database). The filters copy reads them and adds private ones; the routes,
/// the editing and the audit come with the filters sync. A row whose conditions this release cannot read keeps null conditions and matches nothing. Nothing here
/// is secret. May be used from several threads at once.
/// </summary>
public sealed class FilterStore(ControlDatabase database, TimeProvider time)
{
    private const string Columns = "id, name, owner_user_id, visibility, built_in, conditions, revision, created_by, created_ms, updated_ms, note, module";

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    /// <summary>The filters <paramref name="userId"/> may use: the built-in and public ones, and their own private ones.</summary>
    public IReadOnlyList<Filter> Usable(string userId)
    {
        ArgumentNullException.ThrowIfNull(userId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM filters WHERE owner_user_id IS NULL OR owner_user_id = $user ORDER BY built_in IS NULL, created_ms, id;";
        command.Parameters.AddWithValue("$user", userId);
        return Read(command);
    }

    /// <summary>Every filter, private ones of every user included.</summary>
    public IReadOnlyList<Filter> All()
    {
        using SqliteConnection connection = database.Connect();
        return All(connection, null);
    }

    /// <summary>Every filter, read inside a caller's transaction.</summary>
    public static IReadOnlyList<Filter> All(SqliteConnection connection, SqliteTransaction? transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {Columns} FROM filters ORDER BY built_in IS NULL, created_ms, id;";
        return Read(command);
    }

    /// <summary>The filter of this id, whoever owns it; null when there is none.</summary>
    public Filter? Find(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM filters WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return Read(command).FirstOrDefault();
    }

    /// <summary>How many private filters the user has.</summary>
    public int PrivateCount(string userId)
    {
        ArgumentNullException.ThrowIfNull(userId);
        using SqliteConnection connection = database.Connect();
        return Count(connection, null, userId);
    }

    /// <summary>
    /// Adds a private filter of <paramref name="ownerUserId"/>, placed at the end of their list. Refused past
    /// <see cref="FilterLimits.MaxPrivatePerUser"/> (the route answers 422 at <c>name</c> with the count) or for a name they have already.
    /// </summary>
    public (Filter? Filter, FilterRefusal Refusal, int Count) AddPrivate(string ownerUserId, string name, FilterConditions conditions)
    {
        ArgumentNullException.ThrowIfNull(ownerUserId);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(conditions);
        DateTimeOffset now = DateTimeOffset.FromUnixTimeMilliseconds(time.GetUtcNow().ToUnixTimeMilliseconds());
        var filter = new Filter(GlobalIds.New(now, Random), name, ownerUserId, FilterVisibility.Private, null, conditions, 1, ownerUserId, now, now);
        try
        {
            return database.Write((connection, transaction) =>
            {
                int count = Count(connection, transaction, ownerUserId);
                if (count >= FilterLimits.MaxPrivatePerUser)
                {
                    return ((Filter?)null, FilterRefusal.TooMany, count);
                }

                Insert(connection, transaction, filter);
                Place(connection, transaction, ownerUserId, filter.Id);
                return (filter, FilterRefusal.None, count + 1);
            });
        }
        catch (SqliteException failure) when (failure.SqliteErrorCode == 19 && failure.Message.Contains("UNIQUE", StringComparison.Ordinal))
        {
            return (null, FilterRefusal.NameTaken, PrivateCount(ownerUserId));
        }
        catch (SqliteException failure) when (failure.SqliteErrorCode == 19 && failure.Message.Contains("At most", StringComparison.Ordinal))
        {
            return (null, FilterRefusal.TooMany, PrivateCount(ownerUserId));
        }
    }

    /// <summary>The user's places, in their order.</summary>
    public IReadOnlyList<FilterPlace> Places(string userId)
    {
        ArgumentNullException.ThrowIfNull(userId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT filter_id, position, pinned, hidden FROM filter_places WHERE user_id = $user ORDER BY position, filter_id;";
        command.Parameters.AddWithValue("$user", userId);
        var places = new List<FilterPlace>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            places.Add(new FilterPlace(reader.GetString(0), reader.GetInt32(1), reader.GetInt64(2) != 0, reader.GetInt64(3) != 0));
        }

        return places;
    }

    /// <summary>Adds a filter as it is, inside a caller's transaction: the migration's copy, and later the routes'.</summary>
    public static void Insert(SqliteConnection connection, SqliteTransaction transaction, Filter filter)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.Module is not null && (filter.Visibility != FilterVisibility.Public || filter.BuiltIn is not null))
        {
            throw new ArgumentException("A module's filter is public and no built-in.", nameof(filter));
        }

        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            INSERT INTO filters ({Columns})
            VALUES ($id, $name, $owner, $visibility, $builtIn, $conditions, $revision, $createdBy, $created, $updated, $note, $module);
            """;
        command.Parameters.AddWithValue("$id", filter.Id);
        command.Parameters.AddWithValue("$name", filter.Name);
        command.Parameters.AddWithValue("$owner", (object?)filter.OwnerUserId ?? DBNull.Value);
        command.Parameters.AddWithValue("$visibility", filter.Visibility == FilterVisibility.Public ? "public" : "private");
        command.Parameters.AddWithValue("$builtIn", (object?)filter.BuiltIn ?? DBNull.Value);
        command.Parameters.AddWithValue("$conditions", (filter.Conditions ?? throw new ArgumentException("A filter is written with conditions.", nameof(filter))).ToJson());
        command.Parameters.AddWithValue("$revision", filter.Revision);
        command.Parameters.AddWithValue("$createdBy", (object?)filter.CreatedBy ?? DBNull.Value);
        command.Parameters.AddWithValue("$created", filter.Created.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$updated", filter.Updated.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$note", (object?)filter.Note ?? DBNull.Value);
        command.Parameters.AddWithValue("$module", (object?)filter.Module ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    /// <summary>Places the filter at the end of the user's list, unless they placed it already; inside a caller's transaction.</summary>
    /// <returns>True when a place was made.</returns>
    public static bool Place(SqliteConnection connection, SqliteTransaction transaction, string userId, string filterId)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO filter_places (user_id, filter_id, position)
            VALUES ($user, $filter, (SELECT COALESCE(MAX(position) + 1, 0) FROM filter_places WHERE user_id = $user))
            ON CONFLICT (user_id, filter_id) DO NOTHING;
            """;
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$filter", filterId);
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>The private filters of every user but <paramref name="userId"/>: what an admin may list, never write.</summary>
    public IReadOnlyList<Filter> OthersPrivate(string userId)
    {
        ArgumentNullException.ThrowIfNull(userId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM filters WHERE owner_user_id IS NOT NULL AND owner_user_id <> $user ORDER BY owner_user_id, created_ms, id;";
        command.Parameters.AddWithValue("$user", userId);
        return Read(command);
    }

    /// <summary>An admin's public filter: it belongs to the box, keeps <paramref name="createdBy"/>, and is placed at the end of every user's list.</summary>
    public (Filter? Filter, FilterRefusal Refusal) AddPublic(string createdBy, string name, FilterConditions conditions)
    {
        ArgumentNullException.ThrowIfNull(createdBy);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(conditions);
        DateTimeOffset now = DateTimeOffset.FromUnixTimeMilliseconds(time.GetUtcNow().ToUnixTimeMilliseconds());
        var filter = new Filter(GlobalIds.New(now, Random), name, null, FilterVisibility.Public, null, conditions, 1, createdBy, now, now);
        try
        {
            return database.Write((connection, transaction) =>
            {
                Insert(connection, transaction, filter);
                PlaceForEveryone(connection, transaction, filter.Id);
                return ((Filter?)filter, FilterRefusal.None);
            });
        }
        catch (SqliteException failure) when (failure.SqliteErrorCode == 19 && failure.Message.Contains("UNIQUE", StringComparison.Ordinal))
        {
            return (null, FilterRefusal.NameTaken);
        }
    }

    /// <summary>
    /// Changes a filter's name, conditions and visibility. The revision goes up only when the conditions' text changes. A private filter
    /// made public leaves its owner, keeps <c>created_by</c>, and is placed at the end of every user's list; a public one is never made
    /// private. Built-ins are not changed, and a module's filter keeps its name and its list. <paramref name="conditions"/> null keeps the stored ones as they are, whatever their version (so
    /// a rename of a filter this release cannot read never turns it into every event).
    /// </summary>
    public (Filter? Filter, FilterRefusal Refusal) Change(string id, string name, FilterConditions? conditions, FilterVisibility visibility,
        Func<SqliteConnection, SqliteTransaction, bool>? check = null)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(name);
        long now = time.GetUtcNow().ToUnixTimeMilliseconds();
        try
        {
            return database.Write((connection, transaction) =>
            {
                if (Find(connection, transaction, id) is not { } stored)
                {
                    return ((Filter?)null, FilterRefusal.NotFound);
                }

                if (stored.BuiltIn is not null)
                {
                    return (null, FilterRefusal.BuiltIn);
                }

                if (stored.Module is not null && name != stored.Name)
                {
                    return (null, FilterRefusal.OfModule);
                }

                if (stored.Visibility == FilterVisibility.Public && visibility == FilterVisibility.Private)
                {
                    return (null, FilterRefusal.NotToPrivate);
                }

                if (stored is { Module: not null, Conditions: { } held } && conditions is not null
                    && !KeepsToItsLists(conditions, held, ListsOf(connection, transaction, id)))
                {
                    return (null, FilterRefusal.KeepsItsList);
                }

                if (check is not null && !check(connection, transaction))
                {
                    return (null, FilterRefusal.Checked);
                }

                string? text = conditions?.ToJson();
                bool changed = text is not null && ConditionsText(connection, transaction, id) != text;
                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.Transaction = transaction;
                    command.CommandText = """
                        UPDATE filters SET name = $name, conditions = COALESCE($conditions, conditions), revision = revision + $bump, updated_ms = $now,
                            visibility = $visibility, owner_user_id = CASE WHEN $visibility = 'public' THEN NULL ELSE owner_user_id END
                        WHERE id = $id;
                        """;
                    command.Parameters.AddWithValue("$id", id);
                    command.Parameters.AddWithValue("$name", name);
                    command.Parameters.AddWithValue("$conditions", (object?)text ?? DBNull.Value);
                    command.Parameters.AddWithValue("$bump", changed ? 1 : 0);
                    command.Parameters.AddWithValue("$now", now);
                    command.Parameters.AddWithValue("$visibility", visibility == FilterVisibility.Public ? "public" : "private");
                    command.ExecuteNonQuery();
                }

                if (stored.Visibility == FilterVisibility.Private && visibility == FilterVisibility.Public)
                {
                    PlaceForEveryone(connection, transaction, id);
                }

                return (Find(connection, transaction, id), FilterRefusal.None);
            });
        }
        catch (SqliteException failure) when (failure.SqliteErrorCode == 19 && failure.Message.Contains("UNIQUE", StringComparison.Ordinal))
        {
            return (null, FilterRefusal.NameTaken);
        }
    }

    /// <summary>
    /// Whether a module's filter still names its own lists and no new one. One it names already from before (<paramref name="held"/>) may stay, so
    /// that the rest can be changed and it can be taken off; a second list condition beside the first may not, as nothing would match both.
    /// </summary>
    private static bool KeepsToItsLists(FilterConditions sent, FilterConditions held, List<string> own)
    {
        IReadOnlyList<string> now = ListMatchCondition.Named(sent.All), before = ListMatchCondition.Named(held.All);
        return !sent.All.OfType<ListMatchCondition>().Skip(1).Any()
            && own.All(list => now.Contains(list, StringComparer.Ordinal) || !before.Contains(list, StringComparer.Ordinal))
            && now.All(list => own.Contains(list, StringComparer.Ordinal) || before.Contains(list, StringComparer.Ordinal));
    }

    /// <summary>The lists whose own filter this is.</summary>
    private static List<string> ListsOf(SqliteConnection connection, SqliteTransaction transaction, string filterId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT id FROM lists WHERE rule_id = $id;";
        command.Parameters.AddWithValue("$id", filterId);
        using SqliteDataReader reader = command.ExecuteReader();
        var lists = new List<string>();
        while (reader.Read())
        {
            lists.Add(reader.GetString(0));
        }

        return lists;
    }

    /// <summary>Deletes a filter, with its places, subscriptions and rules (the keys cascade). Built-ins are not deleted, nor is a module's filter: its list takes it along.</summary>
    public FilterRefusal Remove(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return database.Write((connection, transaction) =>
        {
            if (Find(connection, transaction, id) is not { } stored)
            {
                return FilterRefusal.NotFound;
            }

            if (stored.BuiltIn is not null)
            {
                return FilterRefusal.BuiltIn;
            }

            if (stored.Module is not null)
            {
                return FilterRefusal.OfModule;
            }

            // The new tables are the truth; a filter that is still an alert rule's or a feed view's takes its old row with it, so the
            // old routes, which answer for one release, do not show it or bring it back. The built-in camera events rule is never deleted.
            if (AlertRuleStore.List(connection, transaction).FirstOrDefault(rule => rule.Id == id) is { } rule)
            {
                if (rule.Builtin is not null)
                {
                    return FilterRefusal.BuiltIn;
                }

                AlertRuleStore.Delete(connection, transaction, rule);
            }

            if (stored.OwnerUserId is { } owner)
            {
                using SqliteCommand view = connection.CreateCommand();
                view.Transaction = transaction;
                view.CommandText = "DELETE FROM feed_views WHERE id = $id AND user_id = $user;";
                view.Parameters.AddWithValue("$id", id);
                view.Parameters.AddWithValue("$user", owner);
                if (view.ExecuteNonQuery() > 0)
                {
                    Alerts.FilterSync.ViewGone(connection, transaction, id, owner);
                    return FilterRefusal.None;
                }
            }

            Delete(connection, transaction, id);
            return FilterRefusal.None;
        });
    }

    /// <summary>
    /// Puts the user's places as given, in that order: every filter named must be one they may use and not a system filter, each once. A
    /// filter left out loses its place (it is listed after the placed ones).
    /// </summary>
    public FilterRefusal SetPlaces(string userId, IReadOnlyList<FilterPlace> places)
    {
        ArgumentNullException.ThrowIfNull(userId);
        ArgumentNullException.ThrowIfNull(places);
        if (places.Select(place => place.FilterId).Distinct(StringComparer.Ordinal).Count() != places.Count)
        {
            return FilterRefusal.BadPlace;
        }

        return database.Write((connection, transaction) =>
        {
            using (SqliteCommand usable = connection.CreateCommand())
            {
                usable.Transaction = transaction;
                usable.CommandText = "SELECT id FROM filters WHERE (owner_user_id IS NULL OR owner_user_id = $user) AND (built_in IS NULL OR built_in NOT LIKE 'system:%');";
                usable.Parameters.AddWithValue("$user", userId);
                var ids = new HashSet<string>(StringComparer.Ordinal);
                using SqliteDataReader reader = usable.ExecuteReader();
                while (reader.Read())
                {
                    ids.Add(reader.GetString(0));
                }

                if (!places.All(place => ids.Contains(place.FilterId)))
                {
                    return FilterRefusal.BadPlace;
                }
            }

            using (SqliteCommand clear = connection.CreateCommand())
            {
                clear.Transaction = transaction;
                clear.CommandText = "DELETE FROM filter_places WHERE user_id = $user;";
                clear.Parameters.AddWithValue("$user", userId);
                clear.ExecuteNonQuery();
            }

            using SqliteCommand insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO filter_places (user_id, filter_id, position, pinned, hidden) VALUES ($user, $filter, $position, $pinned, $hidden);";
            insert.Parameters.AddWithValue("$user", userId);
            SqliteParameter filter = insert.Parameters.Add("$filter", SqliteType.Text);
            SqliteParameter position = insert.Parameters.Add("$position", SqliteType.Integer);
            SqliteParameter pinned = insert.Parameters.Add("$pinned", SqliteType.Integer);
            SqliteParameter hidden = insert.Parameters.Add("$hidden", SqliteType.Integer);
            for (int i = 0; i < places.Count; i++)
            {
                filter.Value = places[i].FilterId;
                position.Value = i;
                pinned.Value = places[i].Pinned ? 1 : 0;
                hidden.Value = places[i].Hidden ? 1 : 0;
                insert.ExecuteNonQuery();
            }

            return FilterRefusal.None;
        });
    }

    /// <summary>The filter of this id inside a caller's transaction; null when there is none.</summary>
    public static Filter? Find(SqliteConnection connection, SqliteTransaction? transaction, string id)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {Columns} FROM filters WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return Read(command).FirstOrDefault();
    }

    /// <summary>The stored text of a filter's conditions, as written; null when there is no such filter.</summary>
    public static string? ConditionsText(SqliteConnection connection, SqliteTransaction? transaction, string id)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT conditions FROM filters WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar() as string;
    }

    /// <summary>
    /// Every filter whose conditions name the person <paramref name="fromId"/> names <paramref name="intoId"/> instead, once (a merge of two
    /// people), inside a caller's transaction; each by its id, with its revision raised as for any change of its conditions. A
    /// filter this release cannot read is left as stored. How many changed; none the second time.
    /// </summary>
    public static int RepointPerson(SqliteConnection connection, SqliteTransaction transaction, string fromId, string intoId, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(fromId);
        ArgumentNullException.ThrowIfNull(intoId);
        int changed = 0;
        foreach (Filter filter in All(connection, transaction))
        {
            if (filter.Conditions is not { } conditions || !IdentityMatchCondition.Named(conditions.All).Contains(fromId, StringComparer.Ordinal))
            {
                continue;
            }

            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE filters SET conditions = $conditions, revision = revision + 1, updated_ms = $now WHERE id = $id;";
            command.Parameters.AddWithValue("$conditions", FilterScope.Repoint(conditions, fromId, intoId).ToJson());
            command.Parameters.AddWithValue("$now", nowMs);
            command.Parameters.AddWithValue("$id", filter.Id);
            changed += command.ExecuteNonQuery();
        }

        return changed;
    }

    /// <summary>Deletes a filter inside a caller's transaction (its places, subscriptions and rules cascade).</summary>
    public static void Delete(SqliteConnection connection, SqliteTransaction transaction, string id)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM filters WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>Places a public filter at the end of every user's list, where they have not placed it; inside a caller's transaction.</summary>
    public static void PlaceForEveryone(SqliteConnection connection, SqliteTransaction transaction, string filterId)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var users = new List<string>();
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT id FROM users ORDER BY id;";
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                users.Add(reader.GetString(0));
            }
        }

        foreach (string user in users)
        {
            Place(connection, transaction, user, filterId);
        }
    }

    private static int Count(SqliteConnection connection, SqliteTransaction? transaction, string userId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM filters WHERE owner_user_id = $user;";
        command.Parameters.AddWithValue("$user", userId);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static List<Filter> Read(SqliteCommand command)
    {
        var filters = new List<Filter>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            filters.Add(new Filter(
                reader.GetString(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetString(3) == "public" ? FilterVisibility.Public : FilterVisibility.Private,
                reader.IsDBNull(4) ? null : reader.GetString(4),
                FilterConditions.FromJson(reader.GetString(5)),
                reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(8)),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(9)))
            {
                Note = reader.IsDBNull(10) ? null : reader.GetString(10),
                Module = reader.IsDBNull(11) ? null : reader.GetString(11),
            });
        }

        return filters;
    }
}
