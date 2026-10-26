using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Search;

namespace Bullseye.Tests.Unit.Control;

public sealed class EventFilterTests
{
    [Theory]
    [InlineData("onvif_profile_m.person", "onvif_profile_m", "person")]
    [InlineData("onvif_profile_t.vendor.RuleEngine/CellMotion", "onvif_profile_t", "vendor.RuleEngine/CellMotion")]
    [InlineData("system.camera_offline", "system", "camera_offline")]
    public void A_type_splits_at_its_first_dot(string text, string source, string kind)
    {
        Assert.True(EventType.TryParse(text, out EventType type));
        Assert.Equal(new EventType(source, kind), type);
        Assert.Equal(text, type.ToString());
    }

    [Theory]
    [InlineData("person")]
    [InlineData(".person")]
    [InlineData("onvif_profile_m.")]
    [InlineData("")]
    public void A_type_without_a_source_and_a_kind_is_refused(string text) =>
        Assert.False(EventType.TryParse(text, out _));

    [Fact]
    public void No_known_source_contains_a_dot() =>
        Assert.All(new[] { EventSources.System, "onvif_profile_t", "onvif_profile_m" },
            source => Assert.DoesNotContain('.', source));

    [Fact]
    public void The_limits_are_the_contracts()
    {
        Assert.Equal((64, 64, 200, 50, 1000), (EventFilter.MaxCameras, EventFilter.MaxTypes, EventFilter.MaxLimit, EventFilter.DefaultLimit, EventFilter.CountCap));
    }
}
