using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;
using Zone = Bullseye.Control.Domain.Analysis.Zone;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>Day one on a box as main left it: alert zones, the PTZ option and a matrix, and no rule yet.</summary>
public sealed class DayOneMigrationTests
{
    private static readonly ZonePoint[] Square = [new(0.2, 0.5), new(0.8, 0.5), new(0.8, 1)];

    /// <summary>A host whose gate has an alert zone and the PTZ option on, set up and then put back to before day one.</summary>
    private static async Task<ControlHostFixture> AsMainLeftItAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        AlertWalk.AddCamera(host, "gate", "Gate");
        AlertWalk.AddCamera(host, "yard", "Yard");
        SettingsStore settings = host.Services.GetRequiredService<SettingsStore>();
        Assert.True(settings.SaveCamera("gate", new SettingsLayer { DetectionEnabled = true, PtzAwayAlerts = true }).IsSaved);
        Assert.True(settings.SaveCamera("yard", new SettingsLayer { DetectionEnabled = true }).IsSaved);
        Assert.True(settings.SaveGlobal(new SettingsLayer { PtzAwayAlerts = false }).IsSaved);
        Assert.True(host.Services.GetRequiredService<ZoneStore>().Replace("gate", [new Zone("z-gate", "the Gate", ZoneKind.Alert, Square, ["person"], null, null, "zone-1")]));
        host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"DELETE FROM alert_rules; DELETE FROM notification_rules WHERE trigger LIKE 'alert_rule.%'; DELETE FROM meta WHERE key = '{DayOneMigration.DoneKey}';";
            return command.ExecuteNonQuery();
        });
        return host;
    }

    private static DayOneMigration Migration(ControlHostFixture host, Func<string>? ids = null) =>
        ids is null
            ? host.Services.GetRequiredService<DayOneMigration>()
            : new DayOneMigration(
                host.Services.GetRequiredService<ControlDatabase>(),
                host.Services.GetRequiredService<ZoneStore>(),
                host.Services.GetRequiredService<AlertRuleStore>(),
                host.Services.GetRequiredService<AlertRuleInputs>(),
                host.Time,
                Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance)
            { NewId = ids };

    [Fact]
    public async Task It_runs_once()
    {
        await using ControlHostFixture host = await AsMainLeftItAsync();
        AlertRuleStore rules = host.Services.GetRequiredService<AlertRuleStore>();

        Assert.True(Migration(host).Run());
        Assert.Equal(["the Gate", "Objects anywhere", "Camera events ticked Alert"], rules.List().Select(rule => rule.Name));
        Assert.False(Migration(host).Run());
        Assert.Equal(3, rules.List().Count);

        // The admin's pushes stay as they were: an explicit row for each rule made.
        string admin = host.Services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Role == Role.Admin).Id;
        IReadOnlyList<RuleSetting> matrix = host.Services.GetRequiredService<NotificationStore>().Rules(admin, isAdmin: true);
        Assert.All(rules.List().Where(rule => rule.Builtin is null), rule => Assert.True(matrix.Single(row => row.Trigger == rule.MatrixTrigger).Push));
    }

    [Fact]
    public async Task A_failure_leaves_everything_as_it_was()
    {
        await using ControlHostFixture host = await AsMainLeftItAsync();

        // Every rule gets the same id: the second insert breaks the transaction.
        Assert.Throws<SqliteException>(() => Migration(host, () => "same").Run());

        Assert.Empty(host.Services.GetRequiredService<AlertRuleStore>().List());
        Assert.False(Migration(host).HasRun());
        Assert.True(host.Services.GetRequiredService<SettingsStore>().Camera("gate").PtzAwayAlerts);
        Assert.True(Migration(host).Run());
    }

    [Fact]
    public async Task A_day_one_after_a_failure_keeps_the_rules_the_zone_editor_made_meanwhile()
    {
        await using ControlHostFixture host = await AsMainLeftItAsync();
        Assert.Throws<SqliteException>(() => Migration(host, () => "same").Run());

        // Saved while day one waits for the next start: the write-through makes the Gate's rule.
        Assert.True(host.Services.GetRequiredService<ZoneStore>().Replace("gate", [new Zone("z-gate", "the Gate", ZoneKind.Alert, Square, ["person"], null, null, "zone-1")]));
        Assert.True(Migration(host).Run());

        Assert.Equal(
            ["the Gate", "Objects anywhere", "Camera events ticked Alert"],
            host.Services.GetRequiredService<AlertRuleStore>().List().Select(rule => rule.Name));
    }

    [Fact]
    public async Task The_ptz_away_setting_is_gone_from_every_layer()
    {
        await using ControlHostFixture host = await AsMainLeftItAsync();

        Assert.True(Migration(host).Run());

        SettingsStore settings = host.Services.GetRequiredService<SettingsStore>();
        Assert.Null(settings.Camera("gate").PtzAwayAlerts);
        Assert.Null(settings.Camera("yard").PtzAwayAlerts);
        Assert.Null(settings.Global().PtzAwayAlerts);
        Assert.True(settings.Camera("gate").DetectionEnabled);
        Rule gate = host.Services.GetRequiredService<AlertRuleStore>().List().Single(rule => rule.FromZoneId == "z-gate");
        Assert.True(gate.PtzAwayWholeFrame);
    }
}
