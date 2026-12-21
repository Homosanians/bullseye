using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Notifications;

/// <summary>
/// The quieter health defaults (<see cref="NotificationRules.Defaults"/>): a camera recording its sub stream only keeps recording, at less detail, and a camera's own
/// recovery is no news but from offline, so neither is pushed to an admin by default any more. A box made before them has its admins
/// subscribed by push to those filters (<see cref="HealthSystemFilters"/> or the move to subscriptions made the rows). Once, in one transaction
/// with the <c>meta</c> key <see cref="DoneKey"/>, each admin's subscription to one of them is removed when it is still exactly as the old
/// defaults made it: set by its user, its own channels push only, not paused, no quiet hours, never changed since it was made. Anything else is the user's choice and
/// stays; so does anyone else's. It waits for <see cref="HealthSystemFilters.DoneKey"/>, and a failure writes nothing and is tried again at the
/// next start.
/// </summary>
public sealed class QuietHealthPushes(ControlDatabase database, ILogger logger) : IHostedService
{
    /// <summary>The <c>meta</c> key the run writes when it has run.</summary>
    public const string DoneKey = "quiet_health_pushes";

    /// <summary>The triggers the older defaults pushed to admins and these do not.</summary>
    public static IReadOnlyList<string> Triggers { get; } =
    [
        NotificationTriggers.RecordingDegraded,
        NotificationTriggers.RecordingDegradedEnded,
        NotificationTriggers.CameraStreamDownEnded,
        NotificationTriggers.CameraStreamFlappingEnded,
        NotificationTriggers.RecordingGapsEnded,
    ];

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (Run() is int taken and > 0)
            {
                ControlLog.QuietHealthPushesTaken(logger, taken);
            }
        }
#pragma warning disable CA1031 // A failed run writes nothing and is tried again at the next start; it must never stop the host.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.QuietHealthPushesFailed(logger, error.GetType().Name);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Runs unless it ran already, or the health filters were not made yet (the next start tries again).</summary>
    /// <returns>How many subscriptions it removed; null when it did nothing.</returns>
    public int? Run() => database.Write((connection, transaction) =>
    {
        if (Has(connection, transaction, DoneKey) || !Has(connection, transaction, HealthSystemFilters.DoneKey))
        {
            return (int?)null;
        }

        using SqliteCommand remove = connection.CreateCommand();
        remove.Transaction = transaction;
        string[] names = [.. Triggers.Select((_, index) => $"$f{index}")];
        remove.CommandText = $"""
            DELETE FROM subscriptions
            WHERE filter_id IN ({string.Join(", ", names)})
              AND set_by = 'self' AND channels = '["push"]' AND COALESCE(follows_level, 0) = 0 AND created_ms = updated_ms
              AND paused_until_ms IS NULL AND quiet_hours IS NULL
              AND user_id IN (SELECT id FROM users WHERE lower(role) = 'admin');
            """;
        for (int index = 0; index < names.Length; index++)
        {
            remove.Parameters.AddWithValue(names[index], SystemFilters.IdOf(Triggers[index]));
        }

        int removed = remove.ExecuteNonQuery();
        using (SqliteCommand done = connection.CreateCommand())
        {
            done.Transaction = transaction;
            done.CommandText = "INSERT INTO meta (key, value) VALUES ($key, '1') ON CONFLICT (key) DO NOTHING;";
            done.Parameters.AddWithValue("$key", DoneKey);
            done.ExecuteNonQuery();
        }

        return (int?)removed;
    });

    private static bool Has(SqliteConnection connection, SqliteTransaction transaction, string key)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() is not null;
    }
}
