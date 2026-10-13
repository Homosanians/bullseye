using Bullseye.Tools.CameraProbe;

namespace Bullseye.Tests.Unit.CameraProbe;

public class ProbeOptionsTests
{
    [Fact]
    public void Without_arguments_nothing_is_switched_on()
    {
        ProbeOptions options = ProbeOptions.Parse([]);

        Assert.False(options.Verbose);
        Assert.False(options.ShowHosts);
        Assert.False(options.Help);
        Assert.Empty(options.DebugCameras);
        Assert.Empty(options.Addresses);
        Assert.Null(options.Problem);
    }

    [Fact]
    public void Flags_and_addresses_are_told_apart()
    {
        ProbeOptions options = ProbeOptions.Parse(["--verbose", "192.0.2.10", "--show-hosts", "http://192.0.2.11/onvif/device_service"]);

        Assert.True(options.Verbose);
        Assert.True(options.ShowHosts);
        Assert.Equal(["192.0.2.10", "http://192.0.2.11/onvif/device_service"], options.Addresses);
    }

    [Fact]
    public void Debug_camera_takes_an_index_or_a_host_and_may_be_given_more_than_once()
    {
        ProbeOptions options = ProbeOptions.Parse(["--debug-camera", "3", "--debug-camera", "192.0.2.10"]);

        Assert.Equal(["3", "192.0.2.10"], options.DebugCameras);
        Assert.Empty(options.Addresses);
        Assert.Null(options.Problem);
    }

    [Fact]
    public void Debug_camera_without_a_value_is_a_problem()
    {
        Assert.NotNull(ProbeOptions.Parse(["--debug-camera"]).Problem);
    }

    [Fact]
    public void An_unknown_option_is_a_problem_and_not_an_address()
    {
        ProbeOptions options = ProbeOptions.Parse(["--show-host"]);

        Assert.NotNull(options.Problem);
        Assert.Empty(options.Addresses);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    public void Help_is_asked_for_either_way(string flag)
    {
        Assert.True(ProbeOptions.Parse([flag]).Help);
    }

    [Fact]
    public void The_usage_line_names_every_option()
    {
        Assert.Contains("--verbose", ProbeOptions.Usage, StringComparison.Ordinal);
        Assert.Contains("--show-hosts", ProbeOptions.Usage, StringComparison.Ordinal);
        Assert.Contains("--debug-camera", ProbeOptions.Usage, StringComparison.Ordinal);
    }
}
