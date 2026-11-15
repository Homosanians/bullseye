using System.Text;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;
using Zone = Bullseye.Control.Domain.Analysis.Zone;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Zones are places: saving a camera's zones never makes, changes or removes a filter, a rule, a subscription or a notice
/// row, whatever it adds, changes or removes; the filters made from zones by day one stay exactly as they are. "Objects anywhere" is
/// left as it is too: a camera that loses its last zone does not join it, and one given its first zone does not leave it.
/// </summary>
public sealed class ZonePlacesTests
{
    private static readonly ZonePoint[] Square = [new(0.2, 0.5), new(0.8, 0.5), new(0.8, 1), new(0.2, 1)];

    private static Zone Place(string id, string name, ZoneKind kind = ZoneKind.Zone) => new(id, name, kind, Square, [], null, null, "series-1");

    /// <summary>Every row of every table that holds filters, rules, subscriptions and who is told what: as text, in a fixed order.</summary>
    private static string Notifying(AlertWalk walk)
    {
        using SqliteConnection connection = walk.Host.Services.GetRequiredService<ControlDatabase>().Connect();
        var tables = new List<string>();
        using (SqliteCommand list = connection.CreateCommand())
        {
            list.CommandText = """
                SELECT name FROM sqlite_master WHERE type = 'table'
                AND (name LIKE 'filter%' OR name LIKE 'alert_rule%' OR name LIKE 'subscription%' OR name LIKE 'notification%' OR name LIKE 'rule%')
                ORDER BY name;
                """;
            using SqliteDataReader reader = list.ExecuteReader();
            while (reader.Read())
            {
                tables.Add(reader.GetString(0));
            }
        }

        Assert.Contains("filters", tables);
        Assert.Contains("alert_rules", tables);
        var text = new StringBuilder();
        foreach (string table in tables)
        {
            using SqliteCommand rows = connection.CreateCommand();
            rows.CommandText = $"SELECT * FROM \"{table}\" ORDER BY 1, 2;";
            using SqliteDataReader reader = rows.ExecuteReader();
            var lines = new List<string>();
            while (reader.Read())
            {
                lines.Add(string.Join('|', Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "null" : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture))));
            }

            text.Append(table).Append('\n').AppendJoin('\n', lines.Order(StringComparer.Ordinal)).Append('\n');
        }

        return text.ToString();
    }

    private static void Save(AlertWalk walk, params Zone[] zones) => Assert.True(walk.Host.Services.GetRequiredService<ZoneStore>().Replace("gate", zones));

    [Fact]
    public async Task Adding_changing_and_removing_zones_changes_no_filter_rule_or_subscription()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        string before = Notifying(walk);
        Assert.Contains(walk.Host.Services.GetRequiredService<AlertRuleStore>().List(), rule => rule.FromZoneId == AlertWalk.PorchZone);

        // A new zone, the gate made an object mask, the porch removed: day one's rule and filter of each stay as they are.
        Save(walk, Place(AlertWalk.GateZone, "the Gate", ZoneKind.ObjectMask), Place(AlertWalk.DriveZone, "Drive"), Place("z-shed", "Shed"));
        Assert.Equal(before, Notifying(walk));

        // The camera's last zone removed: it does not join Objects anywhere.
        Save(walk);
        Assert.Equal(before, Notifying(walk));
        Assert.DoesNotContain(walk.Host.Services.GetRequiredService<AlertRuleStore>().List(), DayOneRules.IsMadeAnywhere);
    }

    [Fact]
    public async Task A_camera_in_objects_anywhere_stays_in_it_when_it_is_given_its_first_zone()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync(alertZones: false);
        string before = Notifying(walk);
        Rule anywhere = walk.Host.Services.GetRequiredService<AlertRuleStore>().List().Single(DayOneRules.IsMadeAnywhere);
        Assert.Equal(["gate"], anywhere.Conditions.Cameras.Include);

        Save(walk, Place("z-yard", "Yard"), Place(AlertWalk.ExcludeZone, "Hedge", ZoneKind.ObjectMask));

        Assert.Equal(before, Notifying(walk));
    }
}
