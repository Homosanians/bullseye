using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Alerts;

/// <summary>What day one and the zone editor's write-through read of the box: each camera's detector and zones, and each user's matrix.</summary>
public sealed class AlertRuleInputs(SettingsStore settings, CameraStore cameras, AccountStore accounts, NotificationStore notifications)
{
    /// <summary>The camera as day one reads it, with these zones.</summary>
    public DayOneCamera Camera(string cameraId, IReadOnlyList<Zone> zones)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(zones);
        EffectiveSettings resolved = settings.Resolve(cameraId).Settings;
        return new DayOneCamera(cameraId, cameras.Find(cameraId)?.Name ?? cameraId, zones, resolved.DetectionEnabled, resolved.DetectionLabels, resolved.PtzAwayAlerts);
    }

    /// <summary>True when the camera's own layer or the global one stores <c>detection.ptz_away_alerts</c>: someone set it since day one.</summary>
    public bool StoresPtzAway(string cameraId) => settings.Camera(cameraId).PtzAwayAlerts is not null || settings.Global().PtzAwayAlerts is not null;

    /// <summary>Every camera, in the order they are listed.</summary>
    public IReadOnlyList<string> CameraIds() => [.. cameras.List().Select(camera => camera.Id)];

    /// <summary>Every user with their effective detector rows: stored, or the default (D26), whichever they have.</summary>
    public IReadOnlyList<DayOneUser> Users() =>
    [
        .. accounts.ListUsers().Select(user => new DayOneUser(
            user.Id,
            notifications.Rules(user.Id, user.Role == Role.Admin)
                .Where(row => NotificationTriggers.IsDetectorAlert(row.Trigger) && !NotificationTriggers.IsAlertRule(row.Trigger))
                .ToDictionary(row => row.Trigger, StringComparer.Ordinal))),
    ];

    /// <summary>Writes the users' explicit rows of the rules, inside a caller's transaction.</summary>
    public static void WriteRows(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<DayOneRow> rows)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(rows);
        foreach (DayOneRow row in rows)
        {
            using SqliteCommand insert = connection.CreateCommand();
            insert.Transaction = transaction;
            // A user removed a moment ago has no row to keep: the foreign key would refuse it.
            insert.CommandText = """
                INSERT OR REPLACE INTO notification_rules (user_id, trigger, push, email)
                SELECT $user, $trigger, $push, $email WHERE EXISTS (SELECT 1 FROM users WHERE id = $user);
                """;
            insert.Parameters.AddWithValue("$user", row.UserId);
            insert.Parameters.AddWithValue("$trigger", row.Row.Trigger);
            insert.Parameters.AddWithValue("$push", row.Row.Push ? 1 : 0);
            insert.Parameters.AddWithValue("$email", row.Row.Email ? 1 : 0);
            insert.ExecuteNonQuery();
        }
    }
}
