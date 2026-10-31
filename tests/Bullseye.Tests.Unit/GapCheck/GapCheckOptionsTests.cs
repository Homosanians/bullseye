using Bullseye.Tools.GapCheck;

namespace Bullseye.Tests.Unit.GapCheck;

public class GapCheckOptionsTests
{
    [Fact]
    public void The_defaults_are_a_factor_of_four_and_a_floor_of_250_ms_without_failing_on_stalls()
    {
        Assert.True(GapCheckOptions.TryParse(["/rec"], out GapCheckOptions? options, out _));

        Assert.Equal("/rec", options!.Root);
        Assert.Equal(4, options.StallFactor);
        Assert.Equal(TimeSpan.FromMilliseconds(250), options.StallFloor);
        Assert.False(options.FailOnStalls);
    }

    [Fact]
    public void The_stall_flags_are_read()
    {
        string[] args = ["/rec", "--stall-factor", "2.5", "--stall-floor-ms", "100", "--fail-on-stalls"];

        Assert.True(GapCheckOptions.TryParse(args, out GapCheckOptions? options, out _));

        Assert.Equal(2.5, options!.StallFactor);
        Assert.Equal(TimeSpan.FromMilliseconds(100), options.StallFloor);
        Assert.True(options.FailOnStalls);
    }

    [Fact]
    public void Each_skip_camera_flag_names_one_camera_and_one_without_an_id_is_refused()
    {
        Assert.True(GapCheckOptions.TryParse(["/rec", "--skip-camera", "door", "--skip-camera", "yard"], out GapCheckOptions? options, out _));
        Assert.Equal(["door", "yard"], options!.SkippedCameras);
        Assert.Empty(GapCheckOptions.TryParse(["/rec"], out GapCheckOptions? plain, out _) ? plain!.SkippedCameras : ["not parsed"]);

        Assert.False(GapCheckOptions.TryParse(["/rec", "--skip-camera"], out _, out string error));
        Assert.Contains("--skip-camera", error, StringComparison.Ordinal);
        Assert.False(GapCheckOptions.TryParse(["/rec", "--skip-camera", "--fail-on-stalls"], out _, out _));
    }

    [Theory]
    [InlineData("--stall-factor", "abc")]
    [InlineData("--stall-factor", "0.9")]
    [InlineData("--stall-factor", "NaN")]
    [InlineData("--stall-factor", "100000")]
    [InlineData("--stall-factor", null)]
    [InlineData("--stall-floor-ms", "-1")]
    [InlineData("--stall-floor-ms", "x")]
    [InlineData("--stall-floor-ms", "Infinity")]
    [InlineData("--stall-floor-ms", "999999999")]
    [InlineData("--stall-floor-ms", null)]
    public void An_invalid_stall_value_is_rejected_with_a_message(string flag, string? value)
    {
        string[] args = value is null ? ["/rec", flag] : ["/rec", flag, value];

        Assert.False(GapCheckOptions.TryParse(args, out GapCheckOptions? options, out string error));

        Assert.Null(options);
        Assert.Contains(flag, error, StringComparison.Ordinal);
    }

    [Fact]
    public void The_older_flags_still_work_and_unknown_ones_are_rejected()
    {
        Assert.True(GapCheckOptions.TryParse(
            ["/rec", "--tolerance-ms", "20", "--from", "2026-10-12T08:00:00Z", "--to", "2026-10-12T09:00:00Z"],
            out GapCheckOptions? options,
            out _));
        Assert.Equal(TimeSpan.FromMilliseconds(20), options!.Tolerance);
        Assert.Equal(new DateTimeOffset(2026, 10, 12, 8, 0, 0, TimeSpan.Zero), options.From);
        Assert.Equal(new DateTimeOffset(2026, 10, 12, 9, 0, 0, TimeSpan.Zero), options.To);

        Assert.False(GapCheckOptions.TryParse(["/rec", "--stall-everything"], out _, out _));
        Assert.False(GapCheckOptions.TryParse([], out _, out _));
        Assert.False(GapCheckOptions.TryParse(["/rec", "/other"], out _, out _));
    }
}
