using System.Text.RegularExpressions;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Modules;

/// <summary>What a deletion did: the rows gone by <c>database.table</c>, and the database that failed, if one did.</summary>
public sealed record ModuleDataDeletion(IReadOnlyDictionary<string, int> Deleted, string? FailedDatabase, Exception? Failure);

/// <summary>
/// What a core module made that its manifest's <c>tables</c> cannot name: its rows in the core's tables, told apart by their source
/// rather than by a <c>module</c> column, and its files. Detection (1d) is one: its objects predate modules (1f Task 4).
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

    /// <summary>Deletes the module's data and what hangs from it; returns the rows gone by <c>database.table</c>.</summary>
    IReadOnlyDictionary<string, int> Delete();
}

/// <summary>Rows of another module that go with a module's data: <paramref name="Count"/> rows of <paramref name="What"/>, <paramref name="Module"/>'s.</summary>
public sealed record ModuleDataDependent(string Module, string What, int Count);

/// <summary>
/// Deletes what a module made, by its manifest's <c>tables</c> (Q2): in a shared table the rows whose <c>module</c> column names
/// it, and every row of a table that is its own. A table its manifest names that is not there yet (its code has not made it) has
/// nothing to delete. Its settings are kept: they are the box's, not its data. The files its rows name in a <c>crop_ref</c> column
/// (the enrichments' crops, faces among them) are deleted through <paramref name="crops"/> once their database has committed. A core
/// module's own data owner (<see cref="IModuleDataOwner"/>) deletes the rest.
/// </summary>
public sealed class ModuleData(ControlDatabase control, LogDatabase logs, IEnrichmentCrops? crops = null, IEnumerable<IModuleDataOwner>? owners = null)
{
    private readonly IReadOnlyList<IModuleDataOwner> _owners = [.. owners ?? []];

    private const string ModuleColumn = "module";
    private const string CropColumn = "crop_ref";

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
    /// went, by <c>database.table</c>, and the failure of a database that did not go (the ones before it stay deleted).
    /// </summary>
    public ModuleDataDeletion Delete(ModuleManifest module)
    {
        ArgumentNullException.ThrowIfNull(module);
        foreach (ModuleTable table in module.Tables.Where(table => !TableName.IsMatch(table.Table)))
        {
            throw new InvalidOperationException($"The module {module.Id} names the table {table.Table}, which is not a table name.");
        }

        var deleted = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (IGrouping<string, ModuleTable> database in module.Tables.GroupBy(table => table.Database, StringComparer.Ordinal))
        {
            Func<Func<SqliteConnection, SqliteTransaction, Dictionary<string, int>>, Dictionary<string, int>> write = database.Key switch
            {
                "control" => control.Write,
                "logs" => logs.Write,
                _ => throw new InvalidOperationException($"The module {module.Id} names the database {database.Key}, which is not known."),
            };
            var files = new List<string>();
            try
            {
                Dictionary<string, int> counts = write((connection, transaction) =>
                {
                    files.Clear();
                    return database.ToDictionary(
                        table => $"{table.Database}.{table.Table}",
                        table => DeleteFrom(connection, transaction, table, module.Id, files),
                        StringComparer.Ordinal);
                });
                foreach ((string name, int count) in counts)
                {
                    deleted[name] = count;
                }
            }
            catch (SqliteException failure)
            {
                return new ModuleDataDeletion(deleted, database.Key, failure);
            }

            if (files.Count > 0)
            {
                crops?.Delete(files);
            }
        }

        foreach (IModuleDataOwner owner in _owners.Where(owner => owner.ModuleId == module.Id))
        {
            try
            {
                foreach ((string name, int count) in owner.Delete())
                {
                    deleted[name] = count;
                }
            }
            catch (SqliteException failure)
            {
                return new ModuleDataDeletion(deleted, owner.Tables.Count > 0 ? owner.Tables[0].Database : "logs", failure);
            }
        }

        return new ModuleDataDeletion(deleted, null, null);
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
