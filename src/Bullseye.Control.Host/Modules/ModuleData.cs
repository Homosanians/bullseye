using System.Text.RegularExpressions;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Modules;

/// <summary>
/// Deletes what a module made, by its manifest's <c>tables</c> alone (Q2): in a shared table the rows whose <c>module</c> column names
/// it, and every row of a table that is its own. A table its manifest names that is not there yet (its code has not made it) has
/// nothing to delete. Its settings are kept: they are the box's, not its data.
/// </summary>
public sealed class ModuleData(ControlDatabase control, LogDatabase logs)
{
    private const string ModuleColumn = "module";

    /// <summary>A table name as the schema allows it; checked again here, since the name goes into the statement.</summary>
    private static readonly Regex TableName = new("^[a-z][a-z0-9_]{0,63}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>Deletes the module's rows; returns how many went, by <c>database.table</c>.</summary>
    public IReadOnlyDictionary<string, int> Delete(ModuleManifest module)
    {
        ArgumentNullException.ThrowIfNull(module);
        var deleted = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (ModuleTable table in module.Tables)
        {
            if (!TableName.IsMatch(table.Table))
            {
                throw new InvalidOperationException($"The module {module.Id} names the table {table.Table}, which is not a table name.");
            }

            Func<Func<SqliteConnection, SqliteTransaction, int>, int> write = table.Database switch
            {
                "control" => control.Write,
                "logs" => logs.Write,
                _ => throw new InvalidOperationException($"The module {module.Id} names the database {table.Database}, which is not known."),
            };
            deleted[$"{table.Database}.{table.Table}"] = write((connection, transaction) => DeleteFrom(connection, transaction, table, module.Id));
        }

        return deleted;
    }

    private static int DeleteFrom(SqliteConnection connection, SqliteTransaction transaction, ModuleTable table, string moduleId)
    {
        string[] columns = Columns(connection, transaction, table.Table);
        if (columns.Length == 0)
        {
            return 0;
        }

        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        if (table.Shared)
        {
            // A shared table without the module column has no row that is the module's.
            if (!columns.Contains(ModuleColumn, StringComparer.Ordinal))
            {
                return 0;
            }

#pragma warning disable CA2100 // The table name is checked against TableName above; the module id is a parameter.
            command.CommandText = $"DELETE FROM \"{table.Table}\" WHERE \"{ModuleColumn}\" = $module";
#pragma warning restore CA2100
            command.Parameters.AddWithValue("$module", moduleId);
        }
        else
        {
#pragma warning disable CA2100 // The table name is checked against TableName above.
            command.CommandText = $"DELETE FROM \"{table.Table}\"";
#pragma warning restore CA2100
        }

        return command.ExecuteNonQuery();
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
