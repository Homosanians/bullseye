namespace Bullseye.Control.Domain.Modules;

/// <summary>
/// The rules of a manifest's <c>tables</c> (Q2), which say what "Delete this module's data" may delete. A module's own table is named
/// <c>&lt;id&gt;_…</c>, so no module can name a core table or another module's as its own; a shared table is one of the core's tables that
/// carry a <c>module</c> column (<see cref="Shared"/>), where only the rows naming the module are its. A table has one owner
/// (<see cref="Conflicts"/>).
/// </summary>
public static class ModuleTableRules
{
    /// <summary>
    /// The <c>module</c> value of the core's own rows in a shared table, such as the sub-to-main offset jobs of the tier-2 queue: a
    /// manifest id starts with a letter, so no module's data delete can match it.
    /// </summary>
    public const string Core = "_core";

    /// <summary>
    /// The core tables a module may share, each with a <c>module</c> column naming whose a row is: the enrichments, the tier-2 queue, its
    /// use and the re-index runs, and the identities and lists with their cooldowns, of 1f (plates now, faces later); the vectors of
    /// objects and scenes (<c>embeddings</c>, 1h Task 3); the static places a module learns per camera and their sightings (plates precision,
    /// stage 1). A table not listed
    /// here is never shared. The cameras' sub-to-main offsets (<c>camera_stream_offsets</c>) are the core's, never a module's.
    /// </summary>
    public static IReadOnlySet<(string Database, string Table)> Shared { get; } = new HashSet<(string, string)>
    {
        ("logs", "enrichments"),
        ("logs", "embeddings"),
        ("logs", "tier2_jobs"),
        ("logs", "tier2_usage"),
        ("logs", "tier2_catchup"),
        ("control", "identities"),
        ("control", "identity_members"),
        ("control", "lists"),
        ("control", "list_members"),
        ("control", "list_cooldowns"),
        ("control", "reindex_runs"),
        ("control", "tier2_static_places"),
        ("control", "tier2_static_sightings"),
    };

    /// <summary>The problems of one manifest's tables alone.</summary>
    public static IEnumerable<string> Problems(ModuleManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        string who = $"The module {manifest.Id}";
        foreach (ModuleTable table in manifest.Tables)
        {
            if (table.Shared && !Shared.Contains((table.Database, table.Table)))
            {
                yield return $"{who} shares the table {table.Database}.{table.Table}, which is not a core table with a module column.";
            }
            else if (!table.Shared && !table.Table.StartsWith(manifest.Id + "_", StringComparison.Ordinal))
            {
                yield return $"{who} owns the table {table.Database}.{table.Table}; a module's own table is named {manifest.Id}_….";
            }
        }

        foreach (IGrouping<(string, string), ModuleTable> twice in manifest.Tables.GroupBy(table => (table.Database, table.Table)).Where(group => group.Count() > 1))
        {
            yield return $"{who} names the table {twice.Key.Item1}.{twice.Key.Item2} twice.";
        }
    }

    /// <summary>The own tables of a manifest that another module already owns: an own table has one owner.</summary>
    public static IEnumerable<string> Conflicts(ModuleManifest manifest, ModuleManifest other)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(other);
        return manifest.Tables.Where(table => !table.Shared)
            .Where(table => other.Tables.Any(theirs => !theirs.Shared && theirs.Database == table.Database && theirs.Table == table.Table))
            .Select(table => $"The table {table.Database}.{table.Table} is owned by more than one module: {other.Id}, {manifest.Id}.");
    }
}
