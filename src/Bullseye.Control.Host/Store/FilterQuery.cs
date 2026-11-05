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
