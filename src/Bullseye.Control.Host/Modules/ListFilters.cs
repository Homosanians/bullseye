using System.Globalization;
using System.Security.Cryptography;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Modules;

/// <summary>
/// The filter born with a module's list: a public filter of that module (<see cref="Filter.Module"/>) whose one condition is
/// <c>list_match</c> on the list, named after it, at the filter's own urgency, kept as the list's <c>rule_id</c>. Every step runs inside the
/// list's own transaction: made with the list, renamed with it, deleted with it.
/// </summary>
public static class ListFilters
{
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    /// <summary>
    /// Makes the list's filter and subscribes <paramref name="subscribers"/> (each following their level's channels); its id. No subscriber
    /// (a list made with an API token): the filter alone.
    /// </summary>
    public static string Make(SqliteConnection connection, SqliteTransaction transaction, IdentityList list, string? createdBy, IEnumerable<string> subscribers)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(subscribers);
        DateTimeOffset now = DateTimeOffset.FromUnixTimeMilliseconds(list.Created.ToUnixTimeMilliseconds());
        var filter = new Filter(GlobalIds.New(now, Random), FreeName(connection, transaction, list.Module, list.Name, null), null, FilterVisibility.Public, null,
            new FilterConditions([new ListMatchCondition([list.Id])]), 1, createdBy, now, now)
        { Module = list.Module };
        FilterStore.Insert(connection, transaction, filter);
        FilterStore.PlaceForEveryone(connection, transaction, filter.Id);
        foreach (string user in subscribers.Distinct(StringComparer.Ordinal))
        {
            SubscriptionStore.Insert(connection, transaction, new Subscription(GlobalIds.New(now, Random), user, filter.Id, [], NoticeLevel.Normal, null, null,
                SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null)
            {
                FollowsLevel = true,
                Nudge = 0,
            }, now);
        }

        return filter.Id;
    }

    /// <summary>
    /// Gives the list's filter the list's name, whatever it bears: the list is the only place that names it, so a name a person gave it
    /// when that was allowed would otherwise stay for good.
    /// </summary>
    public static void Rename(SqliteConnection connection, SqliteTransaction transaction, string? filterId, string listName, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (filterId is null || FilterStore.Find(connection, transaction, filterId) is not { BuiltIn: null } filter)
        {
            return;
        }

        string name = FreeName(connection, transaction, filter.Module, listName, filterId);
        if (name == filter.Name)
        {
            return;
        }

        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE filters SET name = $name, updated_ms = $now WHERE id = $id;";
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$id", filterId);
        command.ExecuteNonQuery();
    }

    /// <summary>Deletes the list's filter, with its places and subscriptions; nothing when there is none.</summary>
    public static void Delete(SqliteConnection connection, SqliteTransaction transaction, string? filterId)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (filterId is not null && FilterStore.Find(connection, transaction, filterId) is { BuiltIn: null })
        {
            FilterStore.Delete(connection, transaction, filterId);
        }
    }

    /// <summary>
    /// Gives every list without a filter its filter; how many. A list made before lists had filters (no <c>rule_id</c>) gets every active admin
    /// subscribed (who made the list is not kept). One whose filter is gone, or is a person's own, gets a new one that tells nobody: whoever took
    /// it away may have wanted silence, so each person follows it again by themselves. Idempotent: a list with a filter is left as it is.
    /// </summary>
    public static int Backfill(SqliteConnection connection, SqliteTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var lists = new List<(IdentityList List, bool Lost)>();
        using (SqliteCommand read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = """
                SELECT id, module, name, created_ms, rule_id IS NOT NULL FROM lists
                WHERE NOT EXISTS (SELECT 1 FROM filters WHERE filters.id = lists.rule_id AND filters.visibility = 'public' AND filters.built_in IS NULL)
                ORDER BY created_ms, id;
                """;
            using SqliteDataReader reader = read.ExecuteReader();
            while (reader.Read())
            {
                lists.Add((new IdentityList(reader.GetString(0), reader.GetString(1), reader.GetString(2), null, null, DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3))),
                    reader.GetBoolean(4)));
            }
        }

        if (lists.Count == 0)
        {
            return 0;
        }

        var admins = new List<string>();
        using (SqliteCommand read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT id FROM users WHERE role = 'Admin' AND status = 'active' ORDER BY name_key;";
            using SqliteDataReader reader = read.ExecuteReader();
            while (reader.Read())
            {
                admins.Add(reader.GetString(0));
            }
        }

        foreach ((IdentityList list, bool lost) in lists)
        {
            string filterId = Make(connection, transaction, list, null, lost ? [] : admins);
            using SqliteCommand rule = connection.CreateCommand();
            rule.Transaction = transaction;
            rule.CommandText = "UPDATE lists SET rule_id = $rule WHERE id = $id;";
            rule.Parameters.AddWithValue("$rule", filterId);
            rule.Parameters.AddWithValue("$id", list.Id);
            rule.ExecuteNonQuery();
        }

        return lists.Count;
    }

    /// <summary>The list's name as its filter's, with a number when another filter of the module has it already (list names tell case apart, filter names do not).</summary>
    private static string FreeName(SqliteConnection connection, SqliteTransaction transaction, string? module, string name, string? exceptId)
    {
        HashSet<string> taken = Taken(connection, transaction, module, exceptId);
        int n = 1;
        while (taken.Contains(Key(Numbered(name, n))))
        {
            n++;
        }

        return Numbered(name, n);
    }

    /// <summary>The list's name cut to a filter name's length; from 2 up with the number after it.</summary>
    private static string Numbered(string name, int n)
    {
        string suffix = n == 1 ? string.Empty : string.Create(CultureInfo.InvariantCulture, $" {n}");
        string cut = Cut(name);
        return suffix.Length == 0 ? cut : cut[..Math.Min(cut.Length, FilterLimits.MaxNameLength - suffix.Length)].TrimEnd() + suffix;
    }

    /// <summary>The names the module's own filters have: people's filters and other modules' never stand in its way.</summary>
    private static HashSet<string> Taken(SqliteConnection connection, SqliteTransaction transaction, string? module, string? exceptId) => new(
        FilterStore.All(connection, transaction).Where(filter => filter.OwnerUserId is null && filter.BuiltIn is null && filter.Module == module && filter.Id != exceptId)
            .Select(filter => Key(filter.Name)),
        StringComparer.Ordinal);

    // The filters' unique index folds ASCII letters only, as SQLite's lower() does.
    private static string Key(string text) => string.Concat(text.Select(c => c is >= 'A' and <= 'Z' ? (char)(c + 32) : c));

    private static string Cut(string text) => text.Length <= FilterLimits.MaxNameLength ? text : text[..FilterLimits.MaxNameLength].TrimEnd();
}

/// <summary>At each start, gives the lists without a filter their filters (<see cref="ListFilters.Backfill"/>); a failure is logged and tried at the next start.</summary>
public sealed class ListFilterBackfill(ControlDatabase database, ILogger logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            int made = Run();
            if (made > 0)
            {
                ControlLog.ListFiltersMade(logger, made);
            }
        }
#pragma warning disable CA1031 // A failed backfill writes nothing and is tried again at the next start; it must never stop the host.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.ListFiltersFailed(logger, error.GetType().Name);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Gives every list without a filter its filter; how many.</summary>
    public int Run() => database.Write(ListFilters.Backfill);
}

/// <summary>
/// At start, every watch-list entry's search key is made again with today's fold (<see cref="EnrichmentText.FoldPattern"/>): an entry saved
/// before the script look-alikes (2026-11-15) with a Cyrillic І, Ј or Ѕ or a Greek capital kept the key of the letter itself, so the
/// duplicate check and "Add to list" would miss it. Idempotent: an entry whose key is already today's is not written.
/// </summary>
public sealed class MemberKeyRefresh(IdentityStore identities, ILogger logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            int changed = Run();
            if (changed > 0)
            {
                ControlLog.MemberKeysRekeyed(logger, changed);
            }
        }
#pragma warning disable CA1031 // A failed refresh writes nothing and is tried again at the next start; it must never stop the host.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.MemberKeysRekeyFailed(logger, error.GetType().Name);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Gives every entry today's key; how many changed.</summary>
    public int Run() => identities.Rekey(EnrichmentText.FoldPattern);
}
