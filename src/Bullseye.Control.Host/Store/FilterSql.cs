using System.Globalization;
using Bullseye.Control.Domain.Alerts;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// The conditions of a <see cref="ResolvedFilter"/> written into a statement: the feed's, Search's and the event list's one
/// filter. Every value is a parameter. "In zone" and the label read <c>objects</c> (<c>zones_entered</c>, <c>label</c>) through the link the
/// caller names: <c>o.event_id = events.id</c> for an event, <c>o.id = m.object_id</c> for a feed row.
/// </summary>
internal sealed class FilterSql(SqliteCommand command, string prefix)
{
    private int _next;

    /// <summary>The conditions, ANDed; empty when the filter asks nothing.</summary>
    /// <param name="camera">The camera column; null when the camera is not filtered here.</param>
    /// <param name="source">The source expression.</param>
    /// <param name="kind">The kind expression; null when the rows have none.</param>
    /// <param name="objectLink">How an object of the row is found, over the alias <c>o</c>.</param>
    /// <param name="label">The row's own label column, when it has one; else the label is asked of its objects.</param>
    public string Where(ResolvedFilter filter, string? camera, string source, string? kind, string objectLink, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(filter);
        List<string> conditions = [];
        if (camera is not null)
        {
            Pick(conditions, filter.Cameras, camera);
        }

        Pick(conditions, filter.Sources, source);
        if (kind is not null)
        {
            Pick(conditions, filter.Kinds, kind);
        }
        else if (filter.Kinds.Include.Count > 0)
        {
            conditions.Add("0");
        }

        if (label is not null)
        {
            Pick(conditions, filter.Labels, label);
        }
        else
        {
            if (filter.Labels.Include.Count > 0)
            {
                conditions.Add($"EXISTS (SELECT 1 FROM objects o WHERE {objectLink} AND o.label IN ({List(filter.Labels.Include)}))");
            }

            if (filter.Labels.LeaveOut.Count > 0)
            {
                conditions.Add($"NOT EXISTS (SELECT 1 FROM objects o WHERE {objectLink} AND o.label IN ({List(filter.Labels.LeaveOut)}))");
            }
        }

        if (filter.ZoneIn is { } zoneIn)
        {
            conditions.Add(zoneIn.Count == 0 ? "0" : $"EXISTS (SELECT 1 FROM objects o, json_each(o.zones_entered) z WHERE {objectLink} AND z.value IN ({List(zoneIn)}))");
        }

        if (filter.ZoneOut.Count > 0)
        {
            conditions.Add($"NOT EXISTS (SELECT 1 FROM objects o, json_each(o.zones_entered) z WHERE {objectLink} AND z.value IN ({List(filter.ZoneOut)}))");
        }

        return string.Join(" AND ", conditions);
    }

    /// <summary>An include list (null fails it) and a leave-out list (null passes it) over one column.</summary>
    public void Pick(List<string> conditions, Pick<string> pick, string column)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        ArgumentNullException.ThrowIfNull(pick);
        if (pick.Include.Count > 0)
        {
            conditions.Add($"{column} IN ({List(pick.Include)})");
        }

        if (pick.LeaveOut.Count > 0)
        {
            conditions.Add($"({column} IS NULL OR {column} NOT IN ({List(pick.LeaveOut)}))");
        }
    }

    /// <summary>The values as parameters, comma separated.</summary>
    public string List(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        List<string> names = [];
        foreach (string value in values)
        {
            string name = prefix + _next.ToString(CultureInfo.InvariantCulture);
            _next++;
            command.Parameters.AddWithValue(name, value);
            names.Add(name);
        }

        return string.Join(", ", names);
    }
}
