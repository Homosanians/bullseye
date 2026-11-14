using System.Security.Cryptography;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Filters;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>Why a rule was not written.</summary>
public enum FilterRuleRefusal
{
    /// <summary>Written.</summary>
    None,

    /// <summary>Only admins write rules ("The admin makes such rules").</summary>
    NotAdmin,

    /// <summary>There is no such filter.</summary>
    NoFilter,

    /// <summary>There is no such rule.</summary>
    NoRule,

    /// <summary>The filter has a rule of this kind already: one per filter and kind (F4's precondition for the routes).</summary>
    Exists,

    /// <summary>A rule acts box-wide: it goes on a public filter only, never on conditions a viewer edits (PR 137's review).</summary>
    NotPublic,

    /// <summary>The caller's check inside the write refused it.</summary>
    Checked,
}

/// <summary>
/// The rules on filters (R5), in the control database (<c>filter_rules</c>). Only admins write them: every write here takes the
/// writer and refuses anyone else (there are no routes until F5; they will ask the same). The one-shot migration writes inside its own
/// transaction (<see cref="Insert"/>). A row whose params this release cannot read is kept, and does nothing. May be used from several threads.
/// </summary>
public sealed class FilterRuleStore(ControlDatabase database, TimeProvider time)
{
    private const string Columns = "id, filter_id, kind, params, enabled, off_until_ms, made_by_user_id, created_ms, updated_ms";

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    /// <summary>Every rule, by filter and id.</summary>
    public IReadOnlyList<FilterRule> All()
    {
        using SqliteConnection connection = database.Connect();
        return All(connection, null);
    }

    /// <summary>Every rule, read inside a caller's transaction.</summary>
    public static IReadOnlyList<FilterRule> All(SqliteConnection connection, SqliteTransaction? transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {Columns} FROM filter_rules ORDER BY filter_id, id;";
        var rules = new List<FilterRule>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            string kind = reader.GetString(2);
            rules.Add(new FilterRule(
                reader.GetString(0),
                reader.GetString(1),
                kind,
                FilterRuleParams.FromJson(kind, reader.GetString(3)),
                reader.GetInt64(4) != 0,
                reader.IsDBNull(5) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(5)),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(7)),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(8))));
        }

        return rules;
    }

    /// <summary>Adds a rule inside a caller's transaction (the migration; the admin check is the caller's).</summary>
    public static void Insert(SqliteConnection connection, SqliteTransaction transaction, FilterRule rule)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(rule);
        string paramsJson = FilterRuleParams.ToJson(rule.Params ?? throw new ArgumentException("A rule is written with params this release can read.", nameof(rule)));
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            INSERT INTO filter_rules ({Columns})
            VALUES ($id, $filter, $kind, $params, $enabled, $until, $by, $created, $updated);
            """;
        command.Parameters.AddWithValue("$id", rule.Id);
        command.Parameters.AddWithValue("$filter", rule.FilterId);
        command.Parameters.AddWithValue("$kind", rule.Kind);
        command.Parameters.AddWithValue("$params", paramsJson);
        command.Parameters.AddWithValue("$enabled", rule.On ? 1 : 0);
        command.Parameters.AddWithValue("$until", rule.OffUntil is { } until ? until.ToUnixTimeMilliseconds() : DBNull.Value);
        command.Parameters.AddWithValue("$by", (object?)rule.MadeByUserId ?? DBNull.Value);
        command.Parameters.AddWithValue("$created", rule.Created.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$updated", rule.Updated.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }

    /// <summary>An admin adds a rule of <paramref name="kind"/> to the filter, on.</summary>
    /// <remarks>
    /// A rule acts box-wide, so it goes on public filters only (<see cref="FilterRuleRefusal.NotPublic"/>): never on conditions a viewer edits.
    /// <paramref name="check"/>, when given, runs inside the write before the rule is added; false refuses it (<see cref="FilterRuleRefusal.Checked"/>).
    /// </remarks>
    public (FilterRule? Rule, FilterRuleRefusal Refusal) Add(User writer, string filterId, string kind, FilterRuleParams @params,
        Func<SqliteConnection, SqliteTransaction, bool>? check = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(filterId);
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(@params);
        if (!MayWrite(writer))
        {
            return (null, FilterRuleRefusal.NotAdmin);
        }

        DateTimeOffset now = time.GetUtcNow();
        var rule = new FilterRule(GlobalIds.New(now, Random), filterId, kind, @params, true, null, writer.Id, now, now);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand exists = connection.CreateCommand();
            exists.Transaction = transaction;
            exists.CommandText = "SELECT owner_user_id IS NULL FROM filters WHERE id = $id;";
            exists.Parameters.AddWithValue("$id", filterId);
            if (exists.ExecuteScalar() is not long isPublic)
            {
                return ((FilterRule?)null, FilterRuleRefusal.NoFilter);
            }

            if (isPublic == 0)
            {
                return (null, FilterRuleRefusal.NotPublic);
            }

            // One rule of a kind per filter (F4's precondition 8): checked inside the write, which the database's one writer serialises.
            using SqliteCommand same = connection.CreateCommand();
            same.Transaction = transaction;
            same.CommandText = "SELECT 1 FROM filter_rules WHERE filter_id = $filter AND kind = $kind;";
            same.Parameters.AddWithValue("$filter", filterId);
            same.Parameters.AddWithValue("$kind", kind);
            if (same.ExecuteScalar() is not null)
            {
                return (null, FilterRuleRefusal.Exists);
            }

            if (check is not null && !check(connection, transaction))
            {
                return (null, FilterRuleRefusal.Checked);
            }

            Insert(connection, transaction, rule);
            return (rule, FilterRuleRefusal.None);
        });
    }

    /// <summary>An admin turns a rule on or off, or off until a moment (<paramref name="offUntil"/>, then on again by itself).</summary>
    public FilterRuleRefusal Turn(User writer, string ruleId, bool on, DateTimeOffset? offUntil)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(ruleId);
        if (!MayWrite(writer))
        {
            return FilterRuleRefusal.NotAdmin;
        }

        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE filter_rules SET enabled = $enabled, off_until_ms = $until, updated_ms = $now WHERE id = $id;";
            command.Parameters.AddWithValue("$id", ruleId);
            command.Parameters.AddWithValue("$enabled", on ? 1 : 0);
            command.Parameters.AddWithValue("$until", offUntil is { } until ? until.ToUnixTimeMilliseconds() : DBNull.Value);
            command.Parameters.AddWithValue("$now", time.GetUtcNow().ToUnixTimeMilliseconds());
            return command.ExecuteNonQuery() == 0 ? FilterRuleRefusal.NoRule : FilterRuleRefusal.None;
        });
    }

    /// <summary>An admin removes a rule.</summary>
    public FilterRuleRefusal Remove(User writer, string ruleId)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(ruleId);
        if (!MayWrite(writer))
        {
            return FilterRuleRefusal.NotAdmin;
        }

        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM filter_rules WHERE id = $id;";
            command.Parameters.AddWithValue("$id", ruleId);
            return command.ExecuteNonQuery() == 0 ? FilterRuleRefusal.NoRule : FilterRuleRefusal.None;
        });
    }

    /// <summary>An admin changes a rule in one write: its params (null: kept), on or off, and off until a moment (null: none).</summary>
    /// <param name="check">When given, runs inside the write before the change; false refuses it (<see cref="FilterRuleRefusal.Checked"/>).</param>
    public FilterRuleRefusal Set(User writer, string ruleId, FilterRuleParams? @params, bool on, DateTimeOffset? offUntil,
        Func<SqliteConnection, SqliteTransaction, bool>? check = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(ruleId);
        if (!MayWrite(writer))
        {
            return FilterRuleRefusal.NotAdmin;
        }

        return database.Write((connection, transaction) =>
        {
            if (check is not null && !check(connection, transaction))
            {
                return FilterRuleRefusal.Checked;
            }

            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE filter_rules SET params = COALESCE($params, params), enabled = $enabled, off_until_ms = $until, updated_ms = $now WHERE id = $id;
                """;
            command.Parameters.AddWithValue("$id", ruleId);
            command.Parameters.AddWithValue("$params", @params is null ? DBNull.Value : FilterRuleParams.ToJson(@params));
            command.Parameters.AddWithValue("$enabled", on ? 1 : 0);
            command.Parameters.AddWithValue("$until", offUntil is { } until ? until.ToUnixTimeMilliseconds() : DBNull.Value);
            command.Parameters.AddWithValue("$now", time.GetUtcNow().ToUnixTimeMilliseconds());
            return command.ExecuteNonQuery() == 0 ? FilterRuleRefusal.NoRule : FilterRuleRefusal.None;
        });
    }

    /// <summary>The follow rules (1k D13) that name <paramref name="cameraId"/>, as the write sees them.</summary>
    public static IReadOnlyList<FilterRule> FollowRulesOf(SqliteConnection connection, SqliteTransaction? transaction, string cameraId) =>
        [.. All(connection, transaction).Where(rule => rule.Params is PtzAutotrackParams target && string.Equals(target.CameraId, cameraId, StringComparison.Ordinal))];

    /// <summary>
    /// An admin makes <paramref name="filterId"/> the one filter that starts the camera's follows (1k D13), or none with null, in one write: the rule on that
    /// filter made (or turned on), and the camera's rule on any other filter removed. Two such writes at once never leave two filters starting one camera.
    /// <paramref name="check"/> runs inside the write before a rule is made; false refuses it (<see cref="FilterRuleRefusal.Checked"/>).
    /// </summary>
    public (FilterRule? Made, IReadOnlyList<FilterRule> Removed, FilterRuleRefusal Refusal) PlaceFollow(User writer, string cameraId, string? filterId,
        Func<SqliteConnection, SqliteTransaction, bool>? check = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(cameraId);
        if (!MayWrite(writer))
        {
            return (null, [], FilterRuleRefusal.NotAdmin);
        }

        DateTimeOffset now = time.GetUtcNow();
        return database.Write<(FilterRule?, IReadOnlyList<FilterRule>, FilterRuleRefusal)>((connection, transaction) =>
        {
            IReadOnlyList<FilterRule> current = FollowRulesOf(connection, transaction, cameraId);
            FilterRule? made = null;
            if (filterId is not null)
            {
                if (current.FirstOrDefault(rule => rule.FilterId == filterId) is { } kept)
                {
                    using SqliteCommand on = connection.CreateCommand();
                    on.Transaction = transaction;
                    on.CommandText = "UPDATE filter_rules SET enabled = 1, off_until_ms = NULL, updated_ms = $now WHERE id = $id;";
                    on.Parameters.AddWithValue("$id", kept.Id);
                    on.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
                    on.ExecuteNonQuery();
                }
                else
                {
                    using SqliteCommand exists = connection.CreateCommand();
                    exists.Transaction = transaction;
                    exists.CommandText = "SELECT owner_user_id IS NULL FROM filters WHERE id = $id;";
                    exists.Parameters.AddWithValue("$id", filterId);
                    if (exists.ExecuteScalar() is not long isPublic)
                    {
                        return (null, [], FilterRuleRefusal.NoFilter);
                    }

                    if (isPublic == 0)
                    {
                        return (null, [], FilterRuleRefusal.NotPublic);
                    }

                    if (All(connection, transaction).Any(rule => rule.FilterId == filterId && rule.Kind == FilterRuleKinds.PtzAutotrack))
                    {
                        return (null, [], FilterRuleRefusal.Exists);
                    }

                    if (check is not null && !check(connection, transaction))
                    {
                        return (null, [], FilterRuleRefusal.Checked);
                    }

                    made = new FilterRule(GlobalIds.New(now, Random), filterId, FilterRuleKinds.PtzAutotrack, new PtzAutotrackParams(cameraId), true, null, writer.Id, now, now);
                    Insert(connection, transaction, made);
                }
            }

            FilterRule[] removed = [.. current.Where(rule => rule.FilterId != filterId)];
            foreach (FilterRule rule in removed)
            {
                using SqliteCommand delete = connection.CreateCommand();
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM filter_rules WHERE id = $id;";
                delete.Parameters.AddWithValue("$id", rule.Id);
                delete.ExecuteNonQuery();
            }

            return (made, removed, FilterRuleRefusal.None);
        });
    }

    /// <summary>An admin changes a rule's params (a priority rule's level).</summary>
    public FilterRuleRefusal Change(User writer, string ruleId, FilterRuleParams @params)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(ruleId);
        ArgumentNullException.ThrowIfNull(@params);
        if (!MayWrite(writer))
        {
            return FilterRuleRefusal.NotAdmin;
        }

        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE filter_rules SET params = $params, updated_ms = $now WHERE id = $id;";
            command.Parameters.AddWithValue("$id", ruleId);
            command.Parameters.AddWithValue("$params", FilterRuleParams.ToJson(@params));
            command.Parameters.AddWithValue("$now", time.GetUtcNow().ToUnixTimeMilliseconds());
            return command.ExecuteNonQuery() == 0 ? FilterRuleRefusal.NoRule : FilterRuleRefusal.None;
        });
    }

    /// <summary>The rules of one filter.</summary>
    public IReadOnlyList<FilterRule> Of(string filterId)
    {
        ArgumentNullException.ThrowIfNull(filterId);
        return [.. All().Where(rule => rule.FilterId == filterId)];
    }

    /// <summary>Whether the user may write rules: admins only, by role, whatever their camera scopes.</summary>
    public static bool MayWrite(User writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        return writer.Role == Role.Admin;
    }
}
