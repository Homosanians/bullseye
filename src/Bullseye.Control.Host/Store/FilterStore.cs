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

    /// <summary>The owner has <see cref="FilterLimits.MaxPrivatePerUser"/> private filters already (R10).</summary>
    TooMany,
}

/// <summary>Where a user put a filter (R1): its place in their list, pinned, hidden.</summary>
public sealed record FilterPlace(string FilterId, int Position, bool Pinned, bool Hidden);

/// <summary>
/// The filters of a project decision (<c>filters</c>, <c>filter_places</c>, control database). F1 reads them and adds private ones; the routes, the
/// editing and the audit come with F5. A row whose conditions this release cannot read keeps null conditions and matches nothing. Nothing here
/// is secret. May be used from several threads at once.
/// </summary>
public sealed class FilterStore(ControlDatabase database, TimeProvider time)
{
    private const string Columns = "id, name, owner_user_id, visibility, built_in, conditions, revision, created_by, created_ms, updated_ms";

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
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            INSERT INTO filters ({Columns})
            VALUES ($id, $name, $owner, $visibility, $builtIn, $conditions, $revision, $createdBy, $created, $updated);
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
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(9))));
        }

        return filters;
    }
}
