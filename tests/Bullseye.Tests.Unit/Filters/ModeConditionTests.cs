using System.Net;
using System.Net.Http.Json;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.HomeAway;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// Home and Away, Task 3 (spec 2026-11-23): a filter's Mode condition matches the mode an event started in (<c>events.mode</c>). An event from
/// before modes existed has no mode and matches no Mode condition. The wire form is <c>{"kind": "mode", "include": ["away"]}</c>.
/// </summary>
public sealed class ModeConditionTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 23, 20, 0, 0, TimeSpan.Zero);

    private static readonly FilterContext Context = new([], TimeZoneInfo.Utc);

    private static readonly ModeActor Anna = new(ModeActor.User, "u-anna", "Anna");

    private static FilterEvent In(string? mode) => new("e", "gate", "server_analytics", "person", Start, []) { Mode = mode };

    private static ModeCondition Only(params string[] modes) => new(Pick.Only(modes));

    [Fact]
    public void PassesOnlyIncludedMode()
    {
        Assert.True(Only(BuiltInModes.Away).Passes(In(BuiltInModes.Away), Context));
        Assert.False(Only(BuiltInModes.Away).Passes(In(BuiltInModes.Home), Context));
        Assert.True(Only(BuiltInModes.Home, BuiltInModes.Away).Passes(In(BuiltInModes.Home), Context));
        Assert.Equal("mode", Only(BuiltInModes.Away).Kind);
    }

    [Fact]
    public void NullModeFailsAnyModeCondition()
    {
        Assert.False(Only(BuiltInModes.Away).Passes(In(null), Context));
        Assert.False(Only(BuiltInModes.Home, BuiltInModes.Away).Passes(In(null), Context));
        Assert.False(new ModeCondition(Pick.Any<string>()).Passes(In(null), Context));
    }

    [Fact]
    public void The_wire_form_is_kind_mode_and_include()
    {
        var conditions = new FilterConditions([Only(BuiltInModes.Away)]);

        Assert.Equal("""{"version":1,"all":[{"kind":"mode","include":["away"]}]}""", conditions.ToJson());
        Assert.Equal(conditions.ToJson(), FilterConditions.FromJson("""{"version":1,"all":[{"kind":"mode","include":["away"]}]}""")!.ToJson());
        Assert.Equal(conditions.ToJson(), FilterConditions.FromJson("""{"version":1,"all":[{"kind":"mode","include":["away"],"leaveOut":[]}]}""")!.ToJson());
    }

    [Theory]
    [InlineData("""{"kind":"mode","include":[]}""", "conditions[0].include")]
    [InlineData("""{"kind":"mode","include":["night"]}""", "conditions[0].include[0]")]
    [InlineData("""{"kind":"mode","include":["away"],"leaveOut":["home"]}""", "conditions[0].leaveOut")]
    public void A_mode_condition_names_at_least_one_known_mode_and_leaves_none_out(string condition, string path)
    {
        FilterConditions read = FilterConditions.FromJson($$"""{"version":1,"all":[{{condition}}]}""")!;

        Assert.Contains(FilterConditions.Check(read), problem => problem.Path == path);
    }

    [Fact]
    public async Task KeepFootageVerdictStaysAfterSwitch()
    {
        await using var host = await FiltersApiTests.HostAsync();
        object away = new { version = 1, all = new object[] { new { kind = "mode", include = new[] { BuiltInModes.Away } } } };
        string filter = await FiltersApiTests.MakeAsync(host.Client, "Away", "public", away);
        Assert.Equal(HttpStatusCode.Created, (await host.Client.PostAsJsonAsync($"{FiltersApiTests.Filters}/{filter}/rules", new { kind = "keep_footage" })).StatusCode);
        ModeClock clock = host.Services.GetRequiredService<ModeClock>();
        OpenEvents open = host.Services.GetRequiredService<OpenEvents>();
        EventRules rules = host.Services.GetRequiredService<EventRules>();

        clock.Switch(BuiltInModes.Away, ManualHold.Indefinite, Anna);
        BoxEvent inAway = open.Ensure(CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate", "m1", EventSeverity.Info, "Motion");
        clock.Switch(BuiltInModes.Home, ManualHold.Indefinite, Anna);
        BoxEvent inHome = open.Ensure(CameraEventSources.ProfileT, CameraEventKinds.Motion, "yard", "m2", EventSeverity.Info, "Motion");

        // An update after the switch reads the mode the event started in, never the mode of the moment.
        Assert.True(rules.Note(inAway with { Message = "Motion, still" }).KeepsFootage);
        Assert.True(rules.Of(inAway.Id).KeepsFootage);
        Assert.False(rules.Note(inHome).KeepsFootage);
        Assert.Equal(BuiltInModes.Away, host.Services.GetRequiredService<EventStore>().ModeOf(inAway.Id));
    }
}
