using Bullseye.Control.Domain.LiveViews;

namespace Bullseye.Tests.Unit.Control;

public class LiveViewPresetsTests
{
    [Theory]
    [InlineData("1x1", 1)]
    [InlineData("2x1", 2)]
    [InlineData("2x2", 4)]
    [InlineData("3x2", 6)]
    [InlineData("3x3", 9)]
    [InlineData("4x3", 12)]
    [InlineData("4x4", 16)]
    [InlineData("5x5", 25)]
    [InlineData("1+5", 6)]
    [InlineData("1+7", 8)]
    [InlineData("1+12", 13)]
    public void Every_preset_has_the_slots_of_its_shape(string name, int slots)
    {
        Assert.True(LiveViewPresets.TryGet(name, out LiveViewPreset preset));

        Assert.Equal(slots, preset.SlotsPerPage);
    }

    [Fact]
    public void The_presets_are_in_the_contracts_order()
    {
        Assert.Equal(
            ["1x1", "2x1", "2x2", "3x2", "3x3", "4x3", "4x4", "5x5", "1+5", "1+7", "1+12"],
            LiveViewPresets.All.Select(p => p.Name));
    }

    [Fact]
    public void An_unknown_preset_is_not_found()
    {
        Assert.False(LiveViewPresets.TryGet("6x6", out _));
    }
}
