using System.Security.Cryptography;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Alerts;

/// <summary>
/// Day one of alert rules (1d Task 15a), once, at the first start of a release that has them, before the dispatcher and the
/// configuration pusher start: today's alert zones, settings and matrix become rules and rows (<see cref="DayOneRules"/>), and
/// <c>detection.ptz_away_alerts</c> moves into the rules, removed from every layer that stored it. All of it is one transaction of the
/// control database, with the <c>meta</c> key <see cref="DoneKey"/> that says it ran: it runs once, and a failure leaves everything as it
/// was, for the next start to try again.
/// </summary>
public sealed class DayOneMigration(ControlDatabase database, ZoneStore zones, AlertRuleStore rules, AlertRuleInputs inputs, TimeProvider time, ILogger logger)
    : IHostedService
{
    /// <summary>The <c>meta</c> key day one writes when it has run.</summary>
    public const string DoneKey = "alert_rules_day_one";

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    /// <summary>Makes new rule ids; a test may give its own.</summary>
    public Func<string>? NewId { get; init; }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            Run();
        }
        catch (SqliteException error)
        {
            ControlLog.AlertRulesDayOneFailed(logger, error.GetType().Name);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Runs day one unless it ran already.</summary>
    /// <returns>True when it ran now.</returns>
    /// <exception cref="SqliteException">Nothing was written.</exception>
    public bool Run()
    {
        if (HasRun())
        {
            return false;
        }

        // Read before the transaction: the stores read on their own connections, and nothing else writes this early in a start.
        IReadOnlyList<DayOneCamera> cameras = [.. inputs.CameraIds().Select(id => inputs.Camera(id, zones.List(id)))];
        IReadOnlyList<DayOneUser> users = inputs.Users();
        Func<string> newId = NewId ?? (() => GlobalIds.New(time.GetUtcNow(), Random));
        // Rules the zone editor's old write-through (gone since a project decision) made while an earlier day one had failed are kept, and not made twice.
        DayOneResult made = DayOneRules.Make(cameras, users, newId, rules.List());
        bool ran = database.Write((connection, transaction) =>
        {
            if (Read(connection, transaction) is not null)
            {
                return false;
            }

            foreach (Domain.Alerts.AlertRule rule in made.Rules)
            {
                rules.Insert(connection, transaction, rule);
            }

            AlertRuleInputs.WriteRows(connection, transaction, made.Rows);
            using (SqliteCommand settings = connection.CreateCommand())
            {
                settings.Transaction = transaction;
                settings.CommandText = $"""
                    UPDATE settings SET json = json_remove(json, '$."{SettingPaths.PtzAwayAlerts}"'), revision = revision + 1
                    WHERE json_valid(json) AND json_type(json, '$."{SettingPaths.PtzAwayAlerts}"') IS NOT NULL;
                    """;
                settings.ExecuteNonQuery();
            }

            using SqliteCommand done = connection.CreateCommand();
            done.Transaction = transaction;
            done.CommandText = "INSERT INTO meta (key, value) VALUES ($key, $value);";
            done.Parameters.AddWithValue("$key", DoneKey);
            done.Parameters.AddWithValue("$value", time.GetUtcNow().ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
            done.ExecuteNonQuery();
            return true;
        });

        if (ran)
        {
            int alertZones = cameras.Sum(camera => camera.Zones.Count(zone => zone.Kind == ZoneKind.Zone));
            ControlLog.AlertRulesDayOne(logger, made.Rules.Count, alertZones, made.Rows.Count);
        }

        return ran;
    }

    /// <summary>True when day one has run on this box.</summary>
    public bool HasRun()
    {
        using SqliteConnection connection = database.Connect();
        return Read(connection, null) is not null;
    }

    private static string? Read(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT value FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", DoneKey);
        return command.ExecuteScalar() as string;
    }
}
