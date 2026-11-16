using System.Collections.Concurrent;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Filters;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// A filter's query form run over the log database ("every other filter is a query when someone opens it"): the events it lets
/// through, read through the reader's scope, newest first, paged by the last id. F5's feed, Search and timeline marks read through it. It
/// opens its own read connections and never takes the writer lock.
/// </summary>
public sealed class FilterQuery(LogDatabase database)
{
    /// <summary>The ids of the events below <paramref name="before"/> (none: from the newest) that the filter lets through, at most <paramref name="limit"/>.</summary>
    public IReadOnlyList<string> EventIds(Filter filter, FilterReader reader, FilterContext context, string? before, int limit)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(context);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        var sql = new FilterSqlWriter();
        string where = filter.Sql(sql, reader, context);
        if (before is not null)
        {
            where += $" AND e.id < {sql.Value(before)}";
        }

        command.CommandText = $"SELECT e.id FROM events e WHERE {where} ORDER BY e.id DESC LIMIT {sql.Value(limit)};";
        FilterSqlFunctions.Bind(command, sql);
        var ids = new List<string>();
        using SqliteDataReader rows = command.ExecuteReader();
        while (rows.Read())
        {
            ids.Add(rows.GetString(0));
        }

        return ids;
    }

    /// <summary>
    /// "Would have matched N times in the last 24 h" (F5): how many events started since <paramref name="since"/> the filter lets
    /// through, counted up to <paramref name="cap"/> (then <c>Capped</c>, "at least"), and the newest <paramref name="rows"/> of them.
    /// </summary>
    public (int Count, bool Capped, IReadOnlyList<FilterPreviewRow> Rows) Preview(Filter filter, FilterReader reader, FilterContext context, DateTimeOffset since, int cap, int rows,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(context);
        using SqliteConnection connection = database.Connect();

        // A closed request stops the statement where it is, rather than at its end.
        using CancellationTokenRegistration stop = cancellation.Register(() => SQLitePCL.raw.sqlite3_interrupt(connection.Handle));
        int count;
        string lower = Bullseye.Control.Domain.Events.EventIds.Prefix(since);
        using (SqliteCommand command = connection.CreateCommand())
        {
            BuildCount(command, filter, reader, context, since, cap);
            count = Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }

        cancellation.ThrowIfCancellationRequested();
        var newest = new List<FilterPreviewRow>();
        using (SqliteCommand command = connection.CreateCommand())
        {
            var sql = new FilterSqlWriter();
            string where = filter.Sql(sql, reader, context);
            command.CommandText = $"""
                SELECT e.id, e.camera_id, e.start_ms, e.source, e.kind, o.id, o.label, o.zones_entered, e.end_ms
                FROM events e LEFT JOIN objects o ON o.id = (SELECT id FROM objects WHERE event_id = e.id ORDER BY id LIMIT 1)
                WHERE e.id >= $lower AND e.start_ms >= $since AND {where} ORDER BY e.id DESC LIMIT $rows;
                """;
            FilterSqlFunctions.Bind(command, sql);
            command.Parameters.AddWithValue("$since", since.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$rows", rows);
            command.Parameters.AddWithValue("$lower", lower);
            using SqliteDataReader reader2 = command.ExecuteReader();
            while (reader2.Read() && !cancellation.IsCancellationRequested)
            {
                string[] zones = reader2.IsDBNull(7) ? [] : System.Text.Json.JsonSerializer.Deserialize<string[]>(reader2.GetString(7)) ?? [];
                newest.Add(new FilterPreviewRow(
                    reader2.GetString(0),
                    reader2.IsDBNull(1) ? null : reader2.GetString(1),
                    DateTimeOffset.FromUnixTimeMilliseconds(reader2.GetInt64(2)),
                    reader2.GetString(3),
                    reader2.GetString(4),
                    reader2.IsDBNull(5) ? null : reader2.GetString(5),
                    reader2.IsDBNull(6) ? null : reader2.GetString(6),
                    zones)
                {
                    End = reader2.IsDBNull(8) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader2.GetInt64(8)),
                });
            }
        }

        return (count, count >= cap, newest);
    }

    /// <summary>The preview's count as SQLite plans it, one line per step: built by the code that counts, so a plan test cannot drift from it.</summary>
    internal IReadOnlyList<string> PlanPreview(Filter filter, FilterReader reader, FilterContext context, DateTimeOffset since)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        BuildCount(command, filter, reader, context, since, 1);
        command.CommandText = "EXPLAIN QUERY PLAN " + command.CommandText;
        var lines = new List<string>();
        using SqliteDataReader rows = command.ExecuteReader();
        while (rows.Read())
        {
            lines.Add(rows.GetString(3));
        }

        return lines;
    }

    /// <summary>
    /// The count of the events started since <paramref name="since"/> the filter lets through, up to <paramref name="cap"/>. An event's id begins
    /// with its start, so the id range keeps the read on the key, never a scan of the whole log (<c>start_ms</c> has no index).
    /// </summary>
    private static void BuildCount(SqliteCommand command, Filter filter, FilterReader reader, FilterContext context, DateTimeOffset since, int cap)
    {
        var sql = new FilterSqlWriter();
        string where = filter.Sql(sql, reader, context);
        command.CommandText = $"SELECT COUNT(*) FROM (SELECT 1 FROM events e WHERE e.id >= $lower AND e.start_ms >= $since AND {where} LIMIT $cap);";
        command.Parameters.AddWithValue("$lower", Bullseye.Control.Domain.Events.EventIds.Prefix(since));
        FilterSqlFunctions.Bind(command, sql);
        command.Parameters.AddWithValue("$since", since.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$cap", cap);
    }
}

/// <summary>One event a filter's preview found: the event, its camera, when, its source and kind, and its first object's label and zones.</summary>
public sealed record FilterPreviewRow(string EventId, string? CameraId, DateTimeOffset At, string Source, string Kind, string? ObjectId, string? Label, IReadOnlyList<string> Zones)
{
    /// <summary>When the event ended; null while it goes on.</summary>
    public DateTimeOffset? End { get; init; }
}

/// <summary>What a statement with a filter's query form needs of its connection and command.</summary>
public static class FilterSqlFunctions
{
    private static readonly ConcurrentDictionary<string, WeekSchedule?> Schedules = new(StringComparer.Ordinal);

    private static readonly ConcurrentDictionary<string, TimeZoneInfo?> Zones = new(StringComparer.Ordinal);

    /// <summary>
    /// Gives the connection <see cref="FilterSqlWriter.WeekOnFunction"/>: <c>(days, start_ms, zone)</c>, read on the wall clock of the zone
    /// named (the box's <c>time.zone</c>, a statement's parameter). A zone this machine does not know is never on. Every log database
    /// connection has it (<see cref="LogDatabase.Connect"/>).
    /// </summary>
    public static void Register(SqliteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        connection.CreateFunction(
            FilterSqlWriter.WeekOnFunction,
            (string days, long startMs, string zone) =>
                Schedule(days) is { } schedule && Zone(zone) is { } wallClock && schedule.IsOn(DateTimeOffset.FromUnixTimeMilliseconds(startMs), wallClock) ? 1L : 0L,
            isDeterministic: true);
        // 1g D14: the describes condition's cosine, the vector search's own computation (SmartSearch.VectorSearch.CosineOfStored).
        connection.CreateFunction<byte[]?, byte[]?, double?>(
            FilterSqlWriter.CosineFunction,
            SmartSearch.VectorSearch.CosineOfStored,
            isDeterministic: true);
    }

    private static TimeZoneInfo? Zone(string id) => Zones.GetOrAdd(id, name =>
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(name);
        }
        catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return null;
        }
    });

    /// <summary>Binds the writer's values to the command.</summary>
    public static void Bind(SqliteCommand command, FilterSqlWriter sql)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(sql);
        foreach ((string name, object value) in sql.Parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }
    }

    /// <summary>The seven days of 24 hours, joined, as the time condition writes them; parsed once per text.</summary>
    private static WeekSchedule? Schedule(string days)
    {
        // A box has few schedules; a cache past this many is emptied rather than grown.
        if (Schedules.Count > 1024)
        {
            Schedules.Clear();
        }

        return Parse(days);
    }

    private static WeekSchedule? Parse(string days) => Schedules.GetOrAdd(days, text =>
        text.Length == WeekSchedule.DaysInWeek * WeekSchedule.HoursInDay
        && WeekSchedule.TryParse([.. Enumerable.Range(0, WeekSchedule.DaysInWeek).Select(day => text.Substring(day * WeekSchedule.HoursInDay, WeekSchedule.HoursInDay))], out WeekSchedule? parsed)
            ? parsed
            : null);
}
