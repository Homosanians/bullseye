using Bullseye.Control.Onvif;
using Bullseye.Tools.CameraProbe;

namespace Bullseye.Tests.Unit.CameraProbe;

public class CameraRosterTests
{
    private static readonly CameraRoster Roster = new(
    [
        Device("http://192.0.2.10/onvif/device_service"),
        Device("http://192.0.2.11:8080/onvif/device_service"),
        Device("http://camera.example/onvif/device_service"),
    ]);

    private static DiscoveredDevice Device(string service) => new(new Uri(service), null, null);

    [Fact]
    public void Cameras_are_numbered_from_one_in_the_order_given()
    {
        Assert.Equal([1, 2, 3], Roster.Cameras.Select(camera => camera.Index));
        Assert.Equal(["camera 1", "camera 2", "camera 3"], Roster.Cameras.Select(camera => camera.Name));
        Assert.Equal("192.0.2.11", Roster.Cameras[1].Device.DeviceService.Host);
    }

    [Fact]
    public void The_mapping_has_one_line_per_camera_with_its_index_and_host()
    {
        Assert.Equal(
            ["camera 1 = 192.0.2.10", "camera 2 = 192.0.2.11:8080", "camera 3 = camera.example"],
            Roster.MappingLines());
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("3", 3)]
    [InlineData("192.0.2.11", 2)]
    [InlineData("192.0.2.11:8080", 2)]
    [InlineData("CAMERA.example", 3)]
    [InlineData("http://192.0.2.10/onvif/device_service", 1)]
    public void A_camera_is_chosen_by_its_index_or_its_host(string selector, int expected)
    {
        Assert.Equal(expected, Roster.Resolve(selector)?.Index);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("4")]
    [InlineData("192.0.2.1")]
    [InlineData("")]
    public void A_selector_that_names_no_camera_chooses_none(string selector)
    {
        Assert.Null(Roster.Resolve(selector));
    }

    [Fact]
    public void The_logging_scope_names_the_camera_by_its_index_only()
    {
        Assert.Equal("2", Roster.Cameras[1].ScopeValue);
    }
}
