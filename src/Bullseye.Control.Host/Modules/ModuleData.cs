using System.Text.RegularExpressions;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Modules;

/// <summary>What a deletion did: the rows gone by <c>database.table</c>, and the database that failed, if one did.</summary>
public sealed record ModuleDataDeletion(IReadOnlyDictionary<string, int> Deleted, string? FailedDatabase, Exception? Failure);

/// <summary>
/// Deletes what a module made, by its manifest's <c>tables</c> alone (Q2): in a shared table the rows whose <c>module</c> column names
/// it, and every row of a table that is its own. A table its manifest names that is not there yet (its code has not made it) has
/// nothing to delete. Its settings are kept: they are the box's, not its data. The files its rows name in a <c>crop_ref</c> column
/// (the enrichments' crops, faces among them) are deleted through <paramref name="crops"/> once their database has committed.
/// </summary>
public sealed class ModuleData(ControlDatabase control, LogDatabase logs, IEnrichmentCrops? crops = null)
{
    private const string ModuleColumn = "module";
    private const string CropColumn = "crop_ref";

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
