using Bullseye.Control.Domain.Access;

namespace Bullseye.Tests.Unit.Control;

public class PermissionRulesTests
{
    [Fact]
    public void Each_permission_needs_exactly_the_parent_the_plan_names()
    {
        Assert.Equal(Permissions.None, PermissionRules.Parent(Permissions.Live));
        Assert.Equal(Permissions.Live, PermissionRules.Parent(Permissions.Playback));
        Assert.Equal(Permissions.Playback, PermissionRules.Parent(Permissions.PlaybackDownload));
        Assert.Equal(Permissions.Playback, PermissionRules.Parent(Permissions.DeleteFootage));
        Assert.Equal(Permissions.Live, PermissionRules.Parent(Permissions.EditDeviceSettings));
        Assert.Equal(Permissions.EditDeviceSettings, PermissionRules.Parent(Permissions.RemoveDevice));
    }

    [Fact]
    public void A_set_missing_a_parent_reports_each_gap()
    {
        var gaps = PermissionRules.Gaps(Permissions.PlaybackDownload | Permissions.RemoveDevice);

        Assert.Equal(
            [(Permissions.Playback, Permissions.PlaybackDownload), (Permissions.EditDeviceSettings, Permissions.RemoveDevice)],
            gaps);
    }

    [Fact]
    public void A_set_needing_more_than_one_level_reports_only_the_direct_parent()
    {
        var gaps = PermissionRules.Gaps(Permissions.RemoveDevice);

        Assert.Equal([(Permissions.EditDeviceSettings, Permissions.RemoveDevice)], gaps);
    }

    [Theory]
    [InlineData(AccessLevel.Full)]
    [InlineData(AccessLevel.ViewOnly)]
    [InlineData(AccessLevel.LiveOnly)]
    public void Every_preset_is_closed(AccessLevel level)
    {
        Assert.True(PermissionRules.IsClosed(PermissionRules.Preset(level)));
        Assert.Empty(PermissionRules.Gaps(PermissionRules.Preset(level)));
    }

    [Fact]
    public void The_custom_level_has_no_preset()
    {
        Assert.Throws<ArgumentException>(() => PermissionRules.Preset(AccessLevel.Custom));
    }

    [Fact]
    public void The_presets_hold_the_documented_sets()
    {
        Assert.Equal(Permissions.All, PermissionRules.Preset(AccessLevel.Full));
        Assert.Equal(
            Permissions.Live | Permissions.Playback | Permissions.PlaybackDownload,
            PermissionRules.Preset(AccessLevel.ViewOnly));
        Assert.Equal(Permissions.Live, PermissionRules.Preset(AccessLevel.LiveOnly));
    }

    [Fact]
    public void The_derived_role_follows_the_level_and_the_set()
    {
        Assert.Equal(Role.Admin, PermissionRules.RoleFor(AccessLevel.Full, Permissions.All));
        Assert.Equal(
            Role.Editor,
            PermissionRules.RoleFor(AccessLevel.Custom, Permissions.Live | Permissions.EditDeviceSettings));
        Assert.Equal(
            Role.Viewer,
            PermissionRules.RoleFor(AccessLevel.ViewOnly, PermissionRules.Preset(AccessLevel.ViewOnly)));
        Assert.Equal(
            Role.Viewer,
            PermissionRules.RoleFor(AccessLevel.Custom, Permissions.Live | Permissions.Playback));
    }

    [Fact]
    public void The_level_shown_is_the_preset_the_set_equals()
    {
        Assert.Equal(AccessLevel.Full, PermissionRules.LevelOf(Role.Admin, Permissions.Live));
        Assert.Equal(AccessLevel.LiveOnly, PermissionRules.LevelOf(Role.Viewer, Permissions.Live));
        Assert.Equal(
            AccessLevel.ViewOnly,
            PermissionRules.LevelOf(Role.Viewer, Permissions.Live | Permissions.Playback | Permissions.PlaybackDownload));
        Assert.Equal(
            AccessLevel.Custom,
            PermissionRules.LevelOf(Role.Viewer, Permissions.Live | Permissions.Playback));
    }

    [Fact]
    public void Wire_names_round_trip_and_unknown_names_are_refused()
    {
        Assert.False(PermissionRules.TryParse("Live", out _));
        Assert.False(PermissionRules.TryParse(null, out _));
        Assert.False(PermissionRules.TryParse("", out _));

        Assert.True(PermissionRules.TryParse("playbackDownload", out Permissions single));
        Assert.Equal(Permissions.PlaybackDownload, single);

        foreach (Permissions p in new[]
        {
            Permissions.Live, Permissions.Playback, Permissions.PlaybackDownload,
            Permissions.DeleteFootage, Permissions.EditDeviceSettings, Permissions.RemoveDevice,
        })
        {
            Assert.True(PermissionRules.TryParse(PermissionRules.WireName(p), out Permissions back));
            Assert.Equal(p, back);
        }
    }

    [Fact]
    public void A_set_lists_its_wire_names_in_the_order_of_the_enum()
    {
        Assert.Equal(
            ["live", "deleteFootage", "removeDevice"],
            PermissionRules.WireNames(Permissions.RemoveDevice | Permissions.Live | Permissions.DeleteFootage));
        Assert.Empty(PermissionRules.WireNames(Permissions.None));
    }

    [Fact]
    public void A_user_without_a_stated_set_takes_the_default_of_its_role()
    {
        Assert.Equal(Permissions.All, User.Admin("a").Permissions);
        Assert.Equal(
            Permissions.Live | Permissions.Playback | Permissions.PlaybackDownload | Permissions.EditDeviceSettings | Permissions.Talk | Permissions.Ptz,
            User.Editor("e", CameraScope.All, CameraScope.All).Permissions);
        Assert.Equal(PermissionRules.Preset(AccessLevel.ViewOnly), User.Viewer("v", CameraScope.All).Permissions);
        Assert.Equal(Permissions.None, PermissionRules.DefaultFor((Role)99));
    }

    [Fact]
    public void A_stated_set_wins_over_the_default()
    {
        User user = User.Viewer("v", CameraScope.All) with { Permissions = Permissions.Live };

        Assert.Equal(Permissions.Live, user.Permissions);
    }
}
