using Bullseye.Control.Domain.Search;

namespace Bullseye.Tests.Unit.Control;

public sealed class LanePlanTests
{
    [Fact]
    public void Any_camera_and_any_type_is_one_lane()
    {
        IReadOnlyList<Lane>? lanes = LanePlan.Plan(null, null);

        Assert.Equal([new Lane(null, false, null)], lanes);
    }

    [Fact]
    public void Two_cameras_and_three_types_are_six_lanes()
    {
        EventType[] types = [new("onvif_profile_m", "person"), new("onvif_profile_m", "vehicle"), new("onvif_profile_t", "motion")];

        IReadOnlyList<Lane>? lanes = LanePlan.Plan(["gate", "yard"], types);

        Assert.NotNull(lanes);
        Assert.Equal(6, lanes.Count);
        Assert.Equal(6, lanes.Distinct().Count());
        Assert.All(lanes, lane => Assert.False(lane.NoCamera));
        Assert.Equal(["gate", "yard"], lanes.Select(lane => lane.Camera).Distinct());
        Assert.Equal(types, lanes.Select(lane => lane.Type!.Value).Distinct());
    }

    [Fact]
    public void No_lane_is_ever_about_no_camera()
    {
        IReadOnlyList<Lane>? lanes = LanePlan.Plan(["gate"], null);

        Assert.Equal([new Lane("gate", false, null)], lanes);
    }

    [Fact]
    public void No_cameras_or_no_types_are_no_lanes()
    {
        Assert.Empty(LanePlan.Plan([], null)!);
        Assert.Empty(LanePlan.Plan(["gate"], [])!);
    }

    [Fact]
    public void More_than_256_lanes_returns_null()
    {
        string[] cameras = [.. Enumerable.Range(0, 17).Select(i => $"cam-{i}")];
        EventType[] types = [.. Enumerable.Range(0, 16).Select(i => new EventType("onvif_profile_m", $"kind-{i}"))];

        Assert.Equal(256, LanePlan.Plan(cameras[..16], types)!.Count);
        Assert.Null(LanePlan.Plan(cameras, types));
    }
}
