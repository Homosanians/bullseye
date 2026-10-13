using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Media;

public class SegmentPathTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 12, 13, 5, 9, 250, TimeSpan.Zero);

    [Fact]
    public void Formats_camera_stream_day_hour_and_start_time()
    {
        string path = SegmentPath.For(new SegmentId("gate", StreamRole.Main, Start));

        Assert.Equal("gate/main/2026-10-12/13/20261012T130509250Z.mp4", path);
    }

    [Fact]
    public void Day_and_hour_are_utc_whatever_offset_the_caller_used()
    {
        DateTimeOffset moscow = new(2026, 10, 13, 1, 30, 0, TimeSpan.FromHours(3));

        string path = SegmentPath.For(new SegmentId("gate", StreamRole.Sub, moscow));

        Assert.Equal("gate/sub/2026-10-12/22/20261012T223000000Z.mp4", path);
    }

    [Fact]
    public void The_repeated_hour_of_a_daylight_saving_change_gets_two_directories()
    {
        // Berlin, 25 October 2026: 02:30 happens twice, first in summer time, then in winter time.
        DateTimeOffset firstPass = new(2026, 10, 25, 2, 30, 0, TimeSpan.FromHours(2));
        DateTimeOffset secondPass = new(2026, 10, 25, 2, 30, 0, TimeSpan.FromHours(1));

        string first = SegmentPath.For(new SegmentId("gate", StreamRole.Main, firstPass));
        string second = SegmentPath.For(new SegmentId("gate", StreamRole.Main, secondPass));

        Assert.StartsWith("gate/main/2026-10-25/00/", first, StringComparison.Ordinal);
        Assert.StartsWith("gate/main/2026-10-25/01/", second, StringComparison.Ordinal);
    }

    [Fact]
    public void A_path_parses_back_to_the_same_segment()
    {
        var id = new SegmentId("yard_2", StreamRole.Sub, Start);

        Assert.True(SegmentPath.TryParse(SegmentPath.For(id), out SegmentId parsed));
        Assert.Equal(id, parsed);
    }

    [Fact]
    public void Windows_separators_are_accepted()
    {
        Assert.True(SegmentPath.TryParse(@"gate\main\2026-10-12\13\20261012T130509250Z.mp4", out SegmentId parsed));
        Assert.Equal(new SegmentId("gate", StreamRole.Main, Start), parsed);
    }

    [Theory]
    [InlineData("con")]
    [InlineData("prn")]
    [InlineData("aux")]
    [InlineData("nul")]
    [InlineData("com0")]
    [InlineData("com1")]
    [InlineData("com9")]
    [InlineData("lpt0")]
    [InlineData("lpt1")]
    [InlineData("lpt9")]
    [InlineData("nul.txt")]
    public void A_camera_id_that_is_a_windows_device_name_is_rejected_on_every_system(string cameraId)
    {
        Assert.False(SegmentPath.IsValidCameraId(cameraId));
        Assert.Throws<ArgumentException>(() => SegmentPath.For(new SegmentId(cameraId, StreamRole.Main, Start)));
    }

    [Theory]
    [InlineData("console")]
    [InlineData("com")]
    [InlineData("com10")]
    [InlineData("nul1")]
    [InlineData("lpt")]
    [InlineData("aux-1")]
    [InlineData("my-con")]
    public void A_camera_id_that_only_starts_like_a_device_name_is_valid(string cameraId)
    {
        Assert.True(SegmentPath.IsValidCameraId(cameraId));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Gate")]
    [InlineData("..")]
    [InlineData("../etc")]
    [InlineData("a/b")]
    [InlineData("a b")]
    [InlineData("-gate")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void A_camera_id_that_could_leave_its_directory_is_rejected(string cameraId)
    {
        Assert.False(SegmentPath.IsValidCameraId(cameraId));
        Assert.Throws<ArgumentException>(() => SegmentPath.For(new SegmentId(cameraId, StreamRole.Main, Start)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("gate/main/2026-10-12/13")]
    [InlineData("gate/main/2026-10-12/13/20261012T130509250Z.mkv")]
    [InlineData("gate/main/2026-10-12/14/20261012T130509250Z.mp4")]
    [InlineData("gate/main/2026-10-13/13/20261012T130509250Z.mp4")]
    [InlineData("gate/other/2026-10-12/13/20261012T130509250Z.mp4")]
    [InlineData("../main/2026-10-12/13/20261012T130509250Z.mp4")]
    [InlineData("gate/main/2026-10-12/13/not-a-time.mp4")]
    public void A_path_outside_the_layout_does_not_parse(string? path)
    {
        Assert.False(SegmentPath.TryParse(path, out _));
    }
}
