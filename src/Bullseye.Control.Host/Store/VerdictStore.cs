using System.Text.Json;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// An event's kept verdict: the rules' verdict, the filters carrying a rule that it passed, and of those the ones whose critical urgency rule
/// acted (ordinal order). A notice or a feed row through a filter is critical when that filter is in <see cref="Critical"/>, as before a
/// match's urgency was its own rule's, not the event's.
/// </summary>
public sealed record StoredVerdict(RuleVerdict Verdict, IReadOnlyList<string> Filters, IReadOnlyList<string> Critical)
{
    /// <summary>No rule acted on the event.</summary>
    public static StoredVerdict None { get; } = new(RuleVerdict.None, [], []);

    /// <summary>Whether a rule acted on the event: only then is it kept.</summary>
    public bool Acted => Verdict != RuleVerdict.None || Filters.Count > 0;

    /// <summary>The verdict of either, sticky: critical when one is, keeping when one keeps, the filters of both.</summary>
    public StoredVerdict With(StoredVerdict other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new StoredVerdict(Verdict.With(other.Verdict), Union(Filters, other.Filters), Union(Critical, other.Critical));
    }

    /// <summary>Whether this verdict says the same as <paramref name="other"/>.</summary>
    public bool Same(StoredVerdict other) =>
        other is not null && Verdict == other.Verdict && Filters.SequenceEqual(other.Filters, StringComparer.Ordinal) && Critical.SequenceEqual(other.Critical, StringComparer.Ordinal);

    private static string[] Union(IEnumerable<string> one, IEnumerable<string> two) => [.. one.Union(two, StringComparer.Ordinal).Order(StringComparer.Ordinal)];
}

/// <summary>
/// The rules' verdicts of events (a precondition of the rules copy), in the log database's <c>event_verdicts</c>: written as each event
/// arrives, sticky, kept across restarts, and purged with the events. Only an event some rule acted on has a row, so they are bounded by the
/// event log.
/// </summary>
public sealed class VerdictStore(LogDatabase database, TimeProvider time)
{
    /// <summary>Keeps the verdict with what the event had: critical and keeping never go back, the filters only grow. Nothing written for no verdict.</summary>
    /// <returns>The verdict as kept now.</returns>
    public StoredVerdict Note(string eventId, StoredVerdict verdict)
    {
        ArgumentNullException.ThrowIfNull(eventId);
        ArgumentNullException.ThrowIfNull(verdict);
        if (!verdict.Acted)
        {
            // Nothing to add: no write, only the read of what is kept.
            return Find(eventId) ?? StoredVerdict.None;
        }

        return database.Write((connection, transaction) =>
        {
            StoredVerdict before = Read(connection, transaction, eventId) ?? StoredVerdict.None;
            StoredVerdict after = before.With(verdict);
            if (after.Same(before))
            {
                return before;
            }

            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO event_verdicts (event_id, urgency, keeps, filters, critical, updated_ms) VALUES ($event, $urgency, $keeps, $filters, $critical, $now)
                ON CONFLICT (event_id) DO UPDATE SET urgency = excluded.urgency, keeps = excluded.keeps, filters = excluded.filters, critical = excluded.critical,
                    updated_ms = excluded.updated_ms;
                """;
            command.Parameters.AddWithValue("$event", eventId);
            command.Parameters.AddWithValue("$urgency", AlertRuleStore.UrgencyName(after.Verdict.Urgency));
            command.Parameters.AddWithValue("$keeps", after.Verdict.KeepsFootage ? 1 : 0);
            command.Parameters.AddWithValue("$filters", JsonSerializer.Serialize(after.Filters));
            command.Parameters.AddWithValue("$critical", JsonSerializer.Serialize(after.Critical));
            command.Parameters.AddWithValue("$now", time.GetUtcNow().ToUnixTimeMilliseconds());
            command.ExecuteNonQuery();
            return after;
        });
    }

    /// <summary>The event's kept verdict; null when no rule acted on it (or the log no longer holds it).</summary>
    public StoredVerdict? Find(string eventId)
    {
        ArgumentNullException.ThrowIfNull(eventId);
        using SqliteConnection connection = database.Connect();
        return Read(connection, null, eventId);
    }

    /// <summary>The events whose kept verdict keeps footage: one read for a whole rebuild of the footage set.</summary>
    public IReadOnlySet<string> Keeping()
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT event_id FROM event_verdicts WHERE keeps = 1;";
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    /// <summary>How many verdicts are kept (a test's look at the bound).</summary>
    public int Count()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM event_verdicts;";
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static StoredVerdict? Read(SqliteConnection connection, SqliteTransaction? transaction, string eventId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT urgency, keeps, filters, critical FROM event_verdicts WHERE event_id = $event;";
        command.Parameters.AddWithValue("$event", eventId);
        using SqliteDataReader reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new StoredVerdict(
            new RuleVerdict(reader.GetString(0) == "critical" ? NoticeLevel.Critical : NoticeLevel.Normal, reader.GetInt64(1) != 0),
            JsonSerializer.Deserialize<string[]>(reader.GetString(2)) ?? [],
            JsonSerializer.Deserialize<string[]>(reader.GetString(3)) ?? []);
    }
}
