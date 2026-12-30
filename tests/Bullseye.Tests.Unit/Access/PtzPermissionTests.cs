using Bullseye.Control.Domain.Access;

namespace Bullseye.Tests.Unit.AccessRules;

public class PtzPermissionTests
{
    private const string Porch = "porch";
    private const string Yard = "yard";

    [Fact]
    public void Ptz_needs_live_and_full_includes_it_and_view_only_does_not()
    {
        Assert.Equal(Permissions.Live, PermissionRules.Parent(Permissions.Ptz));
        Assert.Equal([(Permissions.Live, Permissions.Ptz)], PermissionRules.Gaps(Permissions.Ptz));
        Assert.True(PermissionRules.Preset(AccessLevel.Full).HasFlag(Permissions.Ptz));
        Assert.False(PermissionRules.Preset(AccessLevel.ViewOnly).HasFlag(Permissions.Ptz));
        Assert.False(PermissionRules.Preset(AccessLevel.LiveOnly).HasFlag(Permissions.Ptz));
        Assert.False(PermissionRules.DefaultFor(Role.Viewer).HasFlag(Permissions.Ptz));
        Assert.True(PermissionRules.DefaultFor(Role.Editor).HasFlag(Permissions.Ptz));
        Assert.Equal("ptz", PermissionRules.WireName(Permissions.Ptz));
        Assert.True(PermissionRules.TryParse("ptz", out Permissions parsed));
        Assert.Equal(Permissions.Ptz, parsed);
        Assert.Equal(AccessLevel.Custom, PermissionRules.LevelOf(Role.Viewer, PermissionRules.Preset(AccessLevel.ViewOnly) | Permissions.Ptz));
    }

    [Fact]
    public void A_viewer_with_ptz_may_move_cameras_in_view_and_not_change_their_presets()
    {
        User viewer = User.Viewer("v", CameraScope.NoneExcept(Porch)) with { Permissions = PermissionRules.Preset(AccessLevel.ViewOnly) | Permissions.Ptz };

        Assert.Equal(new AccessDecision(true, AccessReason.InViewScope), Decide(viewer, AccessAction.MovePtz, Porch));
        Assert.Equal(AccessReason.OutsideViewScope, Decide(viewer, AccessAction.MovePtz, Yard).Reason);
        Assert.False(Decide(viewer, AccessAction.ControlPtz, Porch).Allowed);
        Assert.False(Decide(viewer, AccessAction.TestPtz, Porch).Allowed);
    }

    [Fact]
    public void A_viewer_without_ptz_may_not_move_and_ptz_without_live_grants_nothing()
    {
        User viewer = User.Viewer("v", CameraScope.All) with { Permissions = PermissionRules.Preset(AccessLevel.ViewOnly) };
        User ptzOnly = User.Viewer("p", CameraScope.All) with { Permissions = Permissions.Ptz };

        Assert.Equal(AccessReason.PermissionMissing, Decide(viewer, AccessAction.MovePtz, Porch).Reason);
        Assert.Equal(AccessReason.PermissionMissing, Decide(ptzOnly, AccessAction.MovePtz, Porch).Reason);
    }

    [Fact]
    public void An_editor_moves_cameras_in_view_or_edit_and_changes_presets_only_in_edit()
    {
        User editor = User.Editor("e", CameraScope.NoneExcept(Porch), CameraScope.NoneExcept(Yard)) with { Permissions = PermissionRules.DefaultFor(Role.Editor) };

        Assert.Equal(AccessReason.InViewScope, Decide(editor, AccessAction.MovePtz, Porch).Reason);
        Assert.Equal(AccessReason.InEditScope, Decide(editor, AccessAction.MovePtz, Yard).Reason);
        Assert.Equal(AccessReason.OutsideEditScope, Decide(editor, AccessAction.ControlPtz, Porch).Reason);
        Assert.True(Decide(editor, AccessAction.ControlPtz, Yard).Allowed);

        // An editor whose Ptz was cleared may not move.
        User still = editor with { Permissions = PermissionRules.DefaultFor(Role.Editor) & ~Permissions.Ptz };
        Assert.Equal(AccessReason.PermissionMissing, Decide(still, AccessAction.MovePtz, Yard).Reason);
    }

    [Fact]
    public void No_token_on_an_admin_may_move_a_camera()
    {
        User admin = User.Admin("a");

        Assert.Equal(AccessReason.TokenTooNarrow, AccessControl.Decide(new Principal(admin, new ApiToken("k", "a", TokenRightRules.All)), AccessAction.MovePtz, Porch).Reason);
        Assert.False(AccessControl.Decide(new Principal(admin, new ApiToken("k", "a", TokenRights.Read | TokenRights.Images)), AccessAction.MovePtz, Porch).Allowed);
        Assert.Equal(AccessReason.CameraRequired, AccessControl.Decide(new Principal(admin), AccessAction.MovePtz).Reason);
    }

    private static AccessDecision Decide(User user, AccessAction action, string camera) => AccessControl.Decide(new Principal(user), action, camera);
}
