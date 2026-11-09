using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>A camera's live filters are mapped once while its rules and zones stay the same (F2 review, L2).</summary>
public sealed class LiveFilterCacheTests
{
    private static Rule Stays(int seconds, bool enabled = true) => new("r", "Loitering", enabled, null,
        RuleConditions.Any with { Zones = Pick.Only(ZonePick.ByName("Gate")) }, new RuleTrigger(RuleTriggerKind.Stays, seconds), null, null,
        NoticeLevel.Normal, true, null, false, false, null, [], 0);

    private static FilterContext Zones(string name) => new([new("gate", "z-gate", name)], TimeZoneInfo.Utc);

    [Fact]
    public void The_same_rules_read_again_give_the_same_set_and_a_change_gives_a_new_one()
    {
        var cache = new LiveFilterCache();

        LiveSet first = cache.For("gate", [Stays(30)], Zones("Gate"));
        LiveSet again = cache.For("gate", [Stays(30)], Zones("Gate"));
        LiveSet changed = cache.For("gate", [Stays(45)], Zones("Gate"));
        LiveSet off = cache.For("gate", [Stays(45, enabled: false)], Zones("Gate"));
        LiveSet renamed = cache.For("gate", [Stays(45)], Zones("Porch"));

        Assert.Same(first, again);
        Assert.Equal([new DwellThreshold("z-gate", 30_000)], first.Thresholds);
        Assert.Equal([new DwellThreshold("z-gate", 45_000)], changed.Thresholds);
        Assert.Empty(off.Filters);
        Assert.Empty(renamed.Thresholds);
    }
}
