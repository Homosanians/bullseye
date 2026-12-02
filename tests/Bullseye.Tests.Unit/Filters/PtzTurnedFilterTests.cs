using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.ControlHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// While a PTZ camera is turned away from its home view (following, moved by hand, after a patrol, or where it points is not known), a filter's
/// zone counts as the whole picture by default (detections still become events during PTZ): an object of its
/// labels anywhere in the picture makes the event, and the event says the camera was turned (<see cref="PtzTurned"/>). A filter may opt out
/// (stay silent while turned). A line has no whole-picture meaning, so a line condition still pauses. At home, the zone is required.
/// </summary>
public sealed class PtzTurnedFilterTests
{
    [Fact]
    public async Task A_zone_filter_on_a_turned_camera_makes_the_event_and_the_event_says_the_camera_was_turned()
    {
        await using FilterParityTests.Parity parity = await FilterParityTests.Parity.StartAsync();
        Rule porch = parity.Add("Porch", RuleConditions.Any with { Zones = Pick.Only(ZonePick.ById(AlertWalk.PorchZone)) }, RuleTrigger.Enters);
        parity.Backfill();

        var person = new FilterParityTests.Walker(parity, 1);
        await person.ConfirmAsync(0.5f, 0.3f, []);
        await person.StandAsync(ptzAway: true);
        await person.MoveAsync(0.5f, 0.5f, []);
        await person.StandAsync(ptzAway: true);

        BoxEvent e = person.Event();
        Assert.Equal([e.Id], parity.ByFilters()[porch.Id]);
        Assert.True(PtzTurned.Of(e.Data));
    }

    [Fact]
    public async Task On_the_filters_rules_a_turned_camera_makes_the_zone_filters_event_urgent()
    {
        // The live path (EventRules): the rules on filters read each event as it is updated, the update that says the camera was turned too.
        await using FilterParityTests.Parity parity = await FilterParityTests.Parity.StartAsync(RulePath.FilterRules);
        IServiceProvider services = parity.Walk.Host.Services;
        Rule porch = parity.Add("Porch", RuleConditions.Any with { Zones = Pick.Only(ZonePick.ById(AlertWalk.PorchZone)) }, RuleTrigger.Enters);
        services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            services.GetRequiredService<AlertRuleStore>().Update(connection, transaction, porch with { Urgency = NoticeLevel.Critical });
            return 0;
        });
        parity.Backfill();
        services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"DELETE FROM filter_rules; DELETE FROM meta WHERE key = '{FilterRuleMigration.DoneKey}';";
            return command.ExecuteNonQuery();
        });
        Assert.NotNull(services.GetRequiredService<FilterRuleMigration>().Run());

        var person = new FilterParityTests.Walker(parity, 1);
        await person.ConfirmAsync(0.5f, 0.3f, []);
        await person.StandAsync(ptzAway: true);
        await person.MoveAsync(0.5f, 0.5f, []);
        await person.StandAsync(ptzAway: true);

        EventRules rules = services.GetRequiredService<EventRules>();
        string id = person.Event().Id;
        DateTime limit = DateTime.UtcNow.AddSeconds(10);
        while (rules.Of(id).Urgency != NoticeLevel.Critical && DateTime.UtcNow < limit)
        {
            await Task.Delay(10);
        }

        Assert.Equal(NoticeLevel.Critical, rules.Of(id).Urgency);
    }

    [Fact]
    public async Task A_filter_that_stays_silent_while_the_camera_is_turned_makes_none()
    {
        await using FilterParityTests.Parity parity = await FilterParityTests.Parity.StartAsync();
        Rule porch = parity.Add("Porch", RuleConditions.Any with { Zones = Pick.Only(ZonePick.ById(AlertWalk.PorchZone)) }, RuleTrigger.Enters);
        parity.Backfill();
        FilterStore filters = parity.Walk.Host.Services.GetRequiredService<FilterStore>();
        Filter filter = filters.Find(porch.Id)!;
        FilterConditions silent = new(
        [
            .. filter.Conditions!.All.Select(condition => condition switch
            {
                ZoneCondition zone => zone with { WholeFrameWhenPtzAway = false },
                MovingCondition moving => moving with { WholeFrameWhenPtzAway = false },
                _ => condition,
            }),
        ]);
        Assert.Equal(FilterRefusal.None, filters.Change(filter.Id, filter.Name, silent, filter.Visibility).Refusal);
        Assert.Contains("\"wholeFrameWhenPtzAway\":false", filters.Find(porch.Id)!.Conditions!.ToJson(), StringComparison.Ordinal);

        var person = new FilterParityTests.Walker(parity, 1);
        await person.ConfirmAsync(0.5f, 0.3f, []);
        await person.StandAsync(ptzAway: true);
        await person.MoveAsync(0.5f, 0.5f, []);
        await person.StandAsync(ptzAway: true);

        Assert.Empty(parity.ByFilters()[porch.Id]);
        // The event itself still says the camera was turned: it is the filter that stays silent.
        Assert.True(PtzTurned.Of(person.Event().Data));
    }

    [Fact]
    public async Task A_line_filter_makes_none_while_the_camera_is_turned()
    {
        await using FilterParityTests.Parity parity = await FilterParityTests.Parity.StartAsync();
        var person = new FilterParityTests.Walker(parity, 1);
        await person.ConfirmAsync(0.5f, 0.3f, []);
        await person.StandAsync(ptzAway: true);
        await person.MoveAsync(0.5f, 0.5f, []);
        await person.StandAsync(ptzAway: true);

        BoxEvent e = person.Event();
        ObjectRow row = parity.Walk.Host.Services.GetRequiredService<ObjectStore>().ByTrack("gate", parity.Walk.TrackId(1), person.Start)!;
        Assert.True(row.PtzAway);
        var read = new FilterEvent(e.Id, e.CameraId, e.Source, e.Kind, e.StartUtc, [new FilterObject(row.Label, row.MaxScore, row.ZonesEntered ?? [], row.PtzAway)], e.Data);
        var line = new FilterConditions([new LabelCondition(Pick.Only("person"), null), new LineCrossedCondition(Pick.Any<string>())]);
        var context = new FilterContext([new FilterZone("gate", AlertWalk.PorchZone, "Porch")], TimeZoneInfo.Utc);
        Assert.False(new Filter("line", "Line", null, FilterVisibility.Public, null, line, 1, null, e.StartUtc, e.StartUtc).Passes(read, FilterReader.Admin, context));
    }

    [Fact]
    public async Task At_home_the_zone_is_required()
    {
        await using FilterParityTests.Parity parity = await FilterParityTests.Parity.StartAsync();
        Rule porch = parity.Add("Porch", RuleConditions.Any with { Zones = Pick.Only(ZonePick.ById(AlertWalk.PorchZone)) }, RuleTrigger.Enters);
        parity.Backfill();

        var outside = new FilterParityTests.Walker(parity, 1);
        await outside.ConfirmAsync(0.5f, 0.3f, []);
        await outside.StandAsync(ptzAway: false);
        await outside.MoveAsync(0.5f, 0.5f, []);
        await outside.StandAsync(ptzAway: false);
        Assert.Empty(parity.ByFilters()[porch.Id]);
        Assert.False(PtzTurned.Of(outside.Event().Data));

        var inside = new FilterParityTests.Walker(parity, 2);
        DateTimeOffset inAt = await inside.WalkInAsync(AlertWalk.PorchZone);
        await inside.StandAsync(ptzAway: false, new FilterParityTests.Visit(AlertWalk.PorchZone, inAt));
        Assert.Equal([inside.Event().Id], parity.ByFilters()[porch.Id]);
    }
}
