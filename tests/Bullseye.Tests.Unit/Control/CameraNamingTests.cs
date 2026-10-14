using Bullseye.Control.Domain.Cameras;
using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Control;

public class CameraNamingTests
{
    [Theory]
    [InlineData("Gate", "gate")]
    [InlineData("  Front Gate  ", "front-gate")]
    [InlineData("Größe/Ünïcode №5", "gr-e-n-code-5")]
    [InlineData("---", "camera")]
    [InlineData("", "camera")]
    [InlineData("камера", "camera")]
    [InlineData("_hidden", "hidden")]
    [InlineData("Gate_2", "gate-2")]
    public void A_name_becomes_an_id_that_can_be_a_directory(string name, string expected)
    {
        string id = CameraNaming.Slug(name);

        Assert.Equal(expected, id);
        Assert.True(SegmentPath.IsValidCameraId(id));
    }

    [Theory]
    [InlineData("NUL", "nul-camera")]
    [InlineData("con", "con-camera")]
    [InlineData("Aux", "aux-camera")]
    [InlineData("prn", "prn-camera")]
    [InlineData("COM1", "com1-camera")]
    [InlineData("com0", "com0-camera")]
    [InlineData("LPT9", "lpt9-camera")]
    [InlineData("lpt0", "lpt0-camera")]
    public void A_name_windows_keeps_for_a_device_becomes_an_id_that_is_not_one(string name, string expected)
    {
        string id = CameraNaming.Slug(name);

        Assert.Equal(expected, id);
        Assert.True(SegmentPath.IsValidCameraId(id));
    }

    [Fact]
    public void A_very_long_name_is_cut_to_what_an_id_may_be()
    {
        string id = CameraNaming.Slug(new string('a', 500));

        Assert.Equal(64, id.Length);
        Assert.True(SegmentPath.IsValidCameraId(id));
        Assert.True(SegmentPath.IsValidCameraId(CameraNaming.Slug(new string('a', 63) + " b")));
    }

    [Fact]
    public void A_second_camera_of_the_same_name_gets_a_numbered_id()
    {
        Assert.Equal("gate", CameraNaming.Unique("Gate", []));
        Assert.Equal("gate-2", CameraNaming.Unique("Gate", ["gate"]));
        Assert.Equal("gate-4", CameraNaming.Unique("gate", ["gate", "gate-2", "gate-3"]));
        Assert.Equal("nul-camera-2", CameraNaming.Unique("nul", ["nul-camera"]));

        string longest = CameraNaming.Unique(new string('a', 500), [new string('a', 64)]);
        Assert.True(SegmentPath.IsValidCameraId(longest));
        Assert.EndsWith("-2", longest, StringComparison.Ordinal);
        Assert.Equal(64, longest.Length);
    }

    [Fact]
    public void A_cut_slug_that_ends_in_a_separator_is_numbered_without_a_double_one()
    {
        // 61 letters, then "-b": cut to make room for "-2", the separator before it goes too.
        string name = new string('a', 61) + " bbb";
        string first = CameraNaming.Slug(name);

        string second = CameraNaming.Unique(name, [first]);

        Assert.DoesNotContain("--", second, StringComparison.Ordinal);
        Assert.True(SegmentPath.IsValidCameraId(second));
    }

    [Fact]
    public void The_most_pixels_are_main_the_fewest_sub_and_a_single_profile_is_both()
    {
        Assert.Equal(("p1", "p2"), StreamRoleDefaults.Choose([("p1", 3840, 2160), ("p2", 640, 360), ("p3", 1280, 720)]));
        Assert.Equal(("only", "only"), StreamRoleDefaults.Choose([("only", null, null)]));

        // Sizes the camera did not report: the first profile is main and the second sub, which is how cameras list them.
        Assert.Equal(("a", "b"), StreamRoleDefaults.Choose([("a", null, null), ("b", null, null)]));

        // Equal sizes keep the camera's order.
        Assert.Equal(("a", "b"), StreamRoleDefaults.Choose([("a", 640, 360), ("b", 640, 360), ("c", 640, 360)]));
        Assert.Throws<ArgumentException>(() => StreamRoleDefaults.Choose([]));
    }
}
