using Bullseye.Control.Domain.Search;

namespace Bullseye.Tests.Unit.Control;

public sealed class LanePlanTests
{
    [Fact]
    public void Any_camera_and_any_type_is_one_lane()
    {
        IReadOnlyList<Lane>? lanes = LanePlan.Plan(null, null, false);

        Assert.Equal([new Lane(null, false, null)], lanes);
    }

    [Fact]
    public void Two_cameras_and_three_types_are_six_lanes()
    {
        EventType[] types = [new("onvif_profile_m", "person"), new("onvif_profile_m", "vehicle"), new("system", "camera_offline")];

        IReadOnlyList<Lane>? lanes = LanePlan.Plan(["gate", "yard"], types, false);

        Assert.NotNull(lanes);
        Assert.Equal(6, lanes.Count);
        Assert.Equal(6, lanes.Distinct().Count());
        Assert.All(lanes, lane => Assert.False(lane.NoCamera));
        Assert.Equal(["gate", "yard"], lanes.Select(lane => lane.Camera).Distinct());
        Assert.Equal(types, lanes.Select(lane => lane.Type!.Value).Distinct());
    }

    [Fact]
    public void The_recorder_lane_is_about_no_camera_and_of_system_recorder_unreachable()
    {
        IReadOnlyList<Lane>? lanes = LanePlan.Plan(["gate"], null, true);

        Assert.NotNull(lanes);
        Assert.Equal([new Lane("gate", false, null), new Lane(null, true, new EventType("system", "recorder_unreachable"))], lanes);
    }

    [Fact]
    public void No_cameras_and_no_recorder_lane_are_no_lanes()
    {
        Assert.Empty(LanePlan.Plan([], null, false)!);
        Assert.Empty(LanePlan.Plan(["gate"], [], false)!);
    }

    [Fact]
    public void More_than_256_lanes_returns_null()
    {
        string[] cameras = [.. Enumerable.Range(0, 17).Select(i => $"cam-{i}")];
        EventType[] types = [.. Enumerable.Range(0, 16).Select(i => new EventType("onvif_profile_m", $"kind-{i}"))];

        Assert.Equal(256, LanePlan.Plan(cameras[..16], types, false)!.Count);
        Assert.Null(LanePlan.Plan(cameras, types, false));
        Assert.Null(LanePlan.Plan(cameras[..16], types, true));
    }
}
