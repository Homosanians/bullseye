using Bullseye.Control.Domain.Access;

namespace Bullseye.Tests.Unit.AccessRules;

public class TalkPermissionTests
{
    private const string Porch = "porch";
    private const string Yard = "yard";

    [Fact]
    public void Talk_needs_live_and_full_includes_it()
    {
        Assert.Equal(Permissions.Live, PermissionRules.Parent(Permissions.Talk));
        Assert.Equal([(Permissions.Live, Permissions.Talk)], PermissionRules.Gaps(Permissions.Talk));
        Assert.False(PermissionRules.Holds(Permissions.Talk, Permissions.Talk));
        Assert.True(PermissionRules.Holds(Permissions.Live | Permissions.Talk, Permissions.Talk));
        Assert.True(PermissionRules.Preset(AccessLevel.Full).HasFlag(Permissions.Talk));
        Assert.True(Permissions.All.HasFlag(Permissions.Talk));
        Assert.Equal("talk", PermissionRules.WireName(Permissions.Talk));
        Assert.True(PermissionRules.TryParse("talk", out Permissions parsed));
        Assert.Equal(Permissions.Talk, parsed);
        Assert.Contains("talk", PermissionRules.WireNames(Permissions.All));
    }

    [Fact]
    public void View_only_and_live_only_do_not_include_talk()
    {
        Assert.False(PermissionRules.Preset(AccessLevel.ViewOnly).HasFlag(Permissions.Talk));
        Assert.False(PermissionRules.Preset(AccessLevel.LiveOnly).HasFlag(Permissions.Talk));
        Assert.False(PermissionRules.DefaultFor(Role.Viewer).HasFlag(Permissions.Talk));
        Assert.True(PermissionRules.DefaultFor(Role.Editor).HasFlag(Permissions.Talk));
        Assert.True(PermissionRules.DefaultFor(Role.Admin).HasFlag(Permissions.Talk));

        // Adding talk to a preset makes it Custom.
        Assert.Equal(AccessLevel.Custom, PermissionRules.LevelOf(Role.Viewer, PermissionRules.Preset(AccessLevel.ViewOnly) | Permissions.Talk));
        Assert.Equal(AccessLevel.Custom, PermissionRules.LevelOf(Role.Viewer, Permissions.Live | Permissions.Talk));
    }

    [Fact]
    public void An_editor_may_talk_on_a_camera_in_view_and_a_viewer_may_not()
    {
        User editor = User.Editor("e", CameraScope.NoneExcept(Porch), CameraScope.None) with { Permissions = PermissionRules.DefaultFor(Role.Editor) };
        User viewer = User.Viewer("v", CameraScope.All) with { Permissions = PermissionRules.DefaultFor(Role.Viewer) };

        Assert.True(Decide(editor, Porch).Allowed);
        Assert.Equal(AccessReason.InViewScope, Decide(editor, Porch).Reason);
        Assert.Equal(AccessReason.OutsideViewScope, Decide(editor, Yard).Reason);
        Assert.Equal(AccessReason.PermissionMissing, Decide(viewer, Porch).Reason);
        Assert.Equal(AccessReason.Admin, Decide(User.Admin("a"), Yard).Reason);
        Assert.Equal(AccessReason.CameraRequired, AccessControl.Decide(new Principal(editor), AccessAction.Talk).Reason);
    }

    [Fact]
    public void Talk_without_live_grants_nothing_and_no_token_on_an_editor_may_talk()
    {
        User talkOnly = User.Viewer("t", CameraScope.All) with { Permissions = Permissions.Talk };
        User editor = User.Editor("e", CameraScope.All, CameraScope.None) with { Permissions = PermissionRules.DefaultFor(Role.Editor) };

        Assert.Equal(AccessReason.PermissionMissing, Decide(talkOnly, Porch).Reason);
        Assert.False(AccessControl.Decide(new Principal(editor, new ApiToken("k", "e", TokenRights.Read | TokenRights.Images)), AccessAction.Talk, Porch).Allowed);
        Assert.Equal(AccessReason.TokenTooNarrow, AccessControl.Decide(new Principal(editor, new ApiToken("k", "e", TokenRightRules.All)), AccessAction.Talk, Porch).Reason);
    }

    private static AccessDecision Decide(User user, string camera) => AccessControl.Decide(new Principal(user), AccessAction.Talk, camera);
}
