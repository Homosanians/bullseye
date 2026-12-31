using System.Text.RegularExpressions;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Modules;

/// <summary>
/// What a deletion did: the rows gone by <c>database.table</c>, and the database that failed, if one did. <see cref="Dependents"/> are the
/// other modules' rows that went with it, as deleted. <see cref="Refused"/>: those rows were not the ones the confirmation named, so
/// nothing went, and <see cref="Dependents"/> are the rows as they are now.
/// </summary>
public sealed record ModuleDataDeletion(IReadOnlyDictionary<string, int> Deleted, string? FailedDatabase, Exception? Failure)
{
    public IReadOnlyList<ModuleDataDependent> Dependents { get; init; } = [];

    public bool Refused { get; init; }
}

/// <summary>What a data owner deleted: rows by <c>database.table</c>, other modules' rows as deleted, or a refusal (the count changed).</summary>
public sealed record ModuleDataOwnerDeletion(IReadOnlyDictionary<string, int> Rows, IReadOnlyList<ModuleDataDependent> Dependents, bool Refused);

/// <summary>
/// What a core module made that its manifest's <c>tables</c> cannot name: its rows in the core's tables, told apart by their source
/// rather than by a <c>module</c> column, and its files. Detection is one: its objects predate modules.
/// </summary>
public interface IModuleDataOwner
{
    /// <summary>The module whose data this is, by its manifest's id.</summary>
    string ModuleId { get; }

    /// <summary>The tables it deletes rows from, shown with the manifest's on Settings › Modules.</summary>
    IReadOnlyList<ModuleTable> Tables { get; }

    /// <summary>
    /// What of other modules goes with its data, by the module whose rows they are and what they are, so the confirmation says so
    /// before anything is deleted. None when nothing of another module hangs from its rows.
    /// </summary>
    IReadOnlyList<ModuleDataDependent> Dependents();

    /// <summary>
    /// Deletes the module's data and what hangs from it, in one transaction that counts the other modules' rows again first: when they
    /// are not <paramref name="expectedDependents"/>, nothing goes and the answer is refused with the rows as they are now.
    /// </summary>
    ModuleDataOwnerDeletion Delete(int expectedDependents);
}

/// <summary>Rows of another module that go with a module's data: <paramref name="Count"/> rows of <paramref name="What"/>, <paramref name="Module"/>'s.</summary>
public sealed record ModuleDataDependent(string Module, string What, int Count);

/// <summary>
/// Deletes what a module made, by its manifest's <c>tables</c>: in a shared table the rows whose <c>module</c> column names
/// it, and every row of a table that is its own. A table its manifest names that is not there yet (its code has not made it) has
/// nothing to delete. Its settings are kept: they are the box's, not its data. The files its rows name in a <c>crop_ref</c> column
/// (the enrichments' crops, faces among them) are deleted through <paramref name="crops"/> once their database has committed. A core
/// module's own data owner (<see cref="IModuleDataOwner"/>) deletes the rest.
/// </summary>
public sealed class ModuleData(ControlDatabase control, LogDatabase logs, IEnrichmentCrops? crops = null, IEnumerable<IModuleDataOwner>? owners = null)
{
    private readonly IReadOnlyList<IModuleDataOwner> _owners = [.. owners ?? []];

    /// <summary>Told the event-data key of an enriching module's part once it is deleted from the log, so what holds open events lets go of it too.</summary>
    public Action<string>? EnrichmentDeleted { get; init; }

    private const string ModuleColumn = "module";
    private const string CropColumn = "crop_ref";
    private const string Logs = "logs";

    /// <summary>The tables the module's data is in: its manifest's, then those its data owner deletes from.</summary>
    public IReadOnlyList<ModuleTable> TablesOf(ModuleManifest module)
    {
        ArgumentNullException.ThrowIfNull(module);
        return [.. module.Tables, .. _owners.Where(owner => owner.ModuleId == module.Id).SelectMany(owner => owner.Tables)];
    }

    /// <summary>What of other modules would go with the module's data (its owner's word); none for a module without an owner.</summary>
    public IReadOnlyList<ModuleDataDependent> DependentsOf(ModuleManifest module)
    {
        ArgumentNullException.ThrowIfNull(module);
        return [.. _owners.Where(owner => owner.ModuleId == module.Id).SelectMany(owner => owner.Dependents()).Where(dependent => dependent.Count > 0)];
    }

    /// <summary>A table name as the schema allows it; checked again here, since the name goes into the statement.</summary>
    private static readonly Regex TableName = new("^[a-z][a-z0-9_]{0,63}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>
    /// Deletes the module's rows, one transaction per database: all of a database's tables go together or none do. Returns how many
    /// went, by <c>database.table</c>, and the failure of a database that did not go (the ones before it stay deleted). Its data owner
    /// goes first, so other modules' rows that are not <paramref name="expectedDependents"/> stop it before anything is deleted.
    /// </summary>
    public ModuleDataDeletion Delete(ModuleManifest module, int expectedDependents = 0)
    {
        ArgumentNullException.ThrowIfNull(module);
        foreach (ModuleTable table in module.Tables.Where(table => !TableName.IsMatch(table.Table)))
        {
            throw new InvalidOperationException($"The module {module.Id} names the table {table.Table}, which is not a table name.");
        }

        var deleted = new Dictionary<string, int>(StringComparer.Ordinal);
        var dependents = new List<ModuleDataDependent>();
        foreach (IModuleDataOwner owner in _owners.Where(owner => owner.ModuleId == module.Id))
        {
            ModuleDataOwnerDeletion done;
            try
            {
                done = owner.Delete(expectedDependents);
            }
            catch (SqliteException failure)
            {
                return new ModuleDataDeletion(deleted, owner.Tables.Count > 0 ? owner.Tables[0].Database : "logs", failure);
            }

            if (done.Refused)
            {
                return new ModuleDataDeletion(deleted, null, null) { Dependents = done.Dependents, Refused = true };
            }

            foreach ((string name, int count) in done.Rows)
            {
                deleted[name] = count;
            }

            dependents.AddRange(done.Dependents);
        }

        // A module with tier-2 work also has its events in the log (its manifest's tier2.event, those it retired, and what it added
        // to objects' own events): they go in the log's transaction.
        string[] databases = [.. module.Tables.Select(table => table.Database).Concat(module.Tier2 is null ? [] : [Logs]).Distinct(StringComparer.Ordinal)];
        foreach (string name in databases)
        {
            ModuleTable[] database = [.. module.Tables.Where(table => table.Database == name)];
            Func<Func<SqliteConnection, SqliteTransaction, Dictionary<string, int>>, Dictionary<string, int>> write = name switch
            {
                "control" => control.Write,
                Logs => logs.Write,
                _ => throw new InvalidOperationException($"The module {module.Id} names the database {name}, which is not known."),
            };
            var files = new List<string>();
            try
            {
                Dictionary<string, int> counts = write((connection, transaction) =>
                {
                    files.Clear();

                    // The filters born with its lists go first, with their subscriptions: they matched only those lists.
                    int born = name == "control" && database.Any(table => table.Table == "lists") ? DeleteBornFilters(connection, transaction, module.Id) : 0;
                    Dictionary<string, int> rows = database.ToDictionary(
                        table => $"{table.Database}.{table.Table}",
                        table => DeleteFrom(connection, transaction, table, module.Id, files),
                        StringComparer.Ordinal);
                    if (name == Logs && module.Tier2 is { } tier2)
                    {
                        rows[$"{Logs}.events"] = DeleteEvents(connection, transaction, module, tier2);
                    }

                    if (born > 0)
                    {
                        rows["control.filters"] = born;
                    }

                    return rows;
                });
                foreach ((string table, int count) in counts)
                {
                    deleted[table] = count;
                }
            }
            catch (SqliteException failure)
            {
                return new ModuleDataDeletion(deleted, name, failure) { Dependents = dependents };
            }

            if (files.Count > 0)
            {
                crops?.Delete(files);
            }
        }

        if (module.Tier2 is { EnrichesObjectEvent: true })
        {
            EnrichmentDeleted?.Invoke(EventEnrichment.KeyOf(module.Id));
        }

        return new ModuleDataDeletion(deleted, null, null) { Dependents = dependents };
    }

    /// <summary>The filters born with the module's lists (their <c>rule_id</c>), with their places and subscriptions; how many went.</summary>
    private static int DeleteBornFilters(SqliteConnection connection, SqliteTransaction transaction, string moduleId)
    {
        if (Columns(connection, transaction, "lists").Length == 0)
        {
            return 0;
        }

        var ids = new List<string>();
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT rule_id FROM lists WHERE module = $module AND rule_id IS NOT NULL;";
            command.Parameters.AddWithValue("$module", moduleId);
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                ids.Add(reader.GetString(0));
            }
        }

        int deleted = 0;
        foreach (string id in ids.Where(id => FilterStore.Find(connection, transaction, id) is { BuiltIn: null }))
        {
            FilterStore.Delete(connection, transaction, id);
            deleted++;
        }

        return deleted;
    }

    /// <summary>
    /// The module's tier-2 events (its manifest's <c>tier2.event</c>) and those it retired: a read's text goes with the module's data. What it
    /// added to objects' own events goes too; those events are the detector's and stay. Returns the events deleted.
    /// </summary>
    private static int DeleteEvents(SqliteConnection connection, SqliteTransaction transaction, ModuleManifest module, ModuleTier2 tier2)
    {
        int deleted = 0;
        foreach ((string source, string kind) in module.RetiredEventKinds.Select(RetiredEventKinds.Parts).Concat(tier2.Event is null ? Array.Empty<(string, string)>() : [tier2.EventParts]))
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM events WHERE source = $source AND kind = $kind;";
            command.Parameters.AddWithValue("$source", source);
            command.Parameters.AddWithValue("$kind", kind);
            deleted += command.ExecuteNonQuery();
        }

        if (tier2.EnrichesObjectEvent)
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;

            // No event takes a change number (EventStore) for it: it may be the whole log, and nothing happened to the events themselves.
            command.CommandText = "UPDATE events SET data = json_remove(data, $path) WHERE json_extract(data, $path) IS NOT NULL;";
            command.Parameters.AddWithValue("$path", EventFacts.PathOf(EventEnrichment.KeyOf(module.Id)));
            command.ExecuteNonQuery();
        }

        return deleted;
    }

    private static int DeleteFrom(SqliteConnection connection, SqliteTransaction transaction, ModuleTable table, string moduleId, List<string> files)
    {
        string[] columns = Columns(connection, transaction, table.Table);
        if (columns.Length == 0)
        {
            return 0;
        }

        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        string returning = columns.Contains(CropColumn, StringComparer.Ordinal) ? $" RETURNING \"{CropColumn}\"" : string.Empty;
        if (table.Shared)
        {
            // A shared table without the module column has no row that is the module's.
            if (!columns.Contains(ModuleColumn, StringComparer.Ordinal))
            {
                return 0;
            }

#pragma warning disable CA2100 // The table name is checked against TableName above; the module id is a parameter.
            command.CommandText = $"DELETE FROM \"{table.Table}\" WHERE \"{ModuleColumn}\" = $module{returning}";
#pragma warning restore CA2100
            command.Parameters.AddWithValue("$module", moduleId);
        }
        else
        {
#pragma warning disable CA2100 // The table name is checked against TableName above.
            command.CommandText = $"DELETE FROM \"{table.Table}\"{returning}";
#pragma warning restore CA2100
        }

        if (returning.Length == 0)
        {
            return command.ExecuteNonQuery();
        }

        int rows = 0;
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows++;
            if (!reader.IsDBNull(0))
            {
                files.Add(reader.GetString(0));
            }
        }

        return rows;
    }

    /// <summary>The columns of a table, or none when there is no such table.</summary>
    private static string[] Columns(SqliteConnection connection, SqliteTransaction transaction, string table)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT name FROM pragma_table_info($table)";
        command.Parameters.AddWithValue("$table", table);
        using SqliteDataReader reader = command.ExecuteReader();
        var columns = new List<string>();
        while (reader.Read())
        {
            columns.Add(reader.GetString(0));
        }

        return [.. columns];
    }
}
