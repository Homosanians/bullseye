using Bullseye.Control.Domain.Access;

namespace Bullseye.Tests.Unit.Control;

public class ScopeRulesTests
{
    private const string NewCamera = "porch";

    [Fact]
    public void A_new_camera_is_inside_all_except_scopes_and_outside_none_except_scopes()
    {
        User wide = User.Viewer("wide", CameraScope.AllExcept("yard"));
        User narrow = User.Viewer("narrow", CameraScope.NoneExcept("yard"));

        User wideAfter = ScopeRules.CameraAdded(wide, NewCamera, addedByUserId: "admin");
        User narrowAfter = ScopeRules.CameraAdded(narrow, NewCamera, addedByUserId: "admin");

        Assert.Equal(wide, wideAfter);
        Assert.Equal(narrow, narrowAfter);
        Assert.True(Allowed(wideAfter, AccessAction.ViewLive, NewCamera));
        Assert.False(Allowed(narrowAfter, AccessAction.ViewLive, NewCamera));
    }

    [Theory]
    [InlineData(ScopeKind.NoneExcept)]
    [InlineData(ScopeKind.AllExcept)]
    public void A_camera_an_editor_adds_joins_that_editors_edit_scope(ScopeKind editShape)
    {
        // The all-except case lists the id as an exception, as a stale list might.
        CameraScope edit = editShape == ScopeKind.NoneExcept ? CameraScope.NoneExcept("yard") : CameraScope.AllExcept("yard", NewCamera);
        User editor = User.Editor("e", CameraScope.NoneExcept("yard"), edit);

        User after = ScopeRules.CameraAdded(editor, NewCamera, addedByUserId: "e");

        Assert.Equal(editShape, after.EditScope.Kind);
        Assert.True(Allowed(after, AccessAction.EditCamera, NewCamera));
        Assert.True(Allowed(after, AccessAction.ViewRecordings, NewCamera));
        Assert.False(Allowed(after, AccessAction.DeleteCamera, NewCamera));
        Assert.Equal(editor.ViewScope, after.ViewScope);
        Assert.Equal(Allowed(editor, AccessAction.EditCamera, "yard"), Allowed(after, AccessAction.EditCamera, "yard"));
    }

    [Fact]
    public void A_camera_another_editor_adds_changes_nothing_for_this_editor()
    {
        User other = User.Editor("other", CameraScope.NoneExcept("yard"), CameraScope.NoneExcept("yard"));

        User after = ScopeRules.CameraAdded(other, NewCamera, addedByUserId: "e");

        Assert.Equal(other, after);
        Assert.False(Allowed(after, AccessAction.EditCamera, NewCamera));
    }

    [Fact]
    public void A_camera_an_admin_adds_changes_no_scope()
    {
        User admin = User.Admin("a");
        User editor = User.Editor("e", CameraScope.NoneExcept("yard"), CameraScope.NoneExcept("yard"));

        Assert.Equal(admin, ScopeRules.CameraAdded(admin, NewCamera, addedByUserId: "a"));
        Assert.Equal(editor, ScopeRules.CameraAdded(editor, NewCamera, addedByUserId: "a"));
    }

    [Fact]
    public void A_viewer_named_as_the_one_who_added_a_camera_gains_nothing()
    {
        User viewer = User.Viewer("v", CameraScope.None);

        Assert.Equal(viewer, ScopeRules.CameraAdded(viewer, NewCamera, addedByUserId: "v"));
    }

    [Fact]
    public void A_deleted_camera_leaves_every_list_of_a_user()
    {
        User editor = User.Editor("e", CameraScope.AllExcept("gate", "yard"), CameraScope.NoneExcept("gate", "yard"));

        User after = ScopeRules.CameraDeleted(editor, "gate");

        Assert.Equal(CameraScope.AllExcept("yard"), after.ViewScope);
        Assert.Equal(CameraScope.NoneExcept("yard"), after.EditScope);
    }

    [Fact]
    public void A_deleted_camera_leaves_a_tokens_list()
    {
        var scoped = new ApiToken("t", "e", TokenRightRules.All, CameraScope.NoneExcept("gate", "yard"));
        var plain = new ApiToken("p", "e", TokenRights.Read | TokenRights.Images);

        Assert.Equal(CameraScope.NoneExcept("yard"), ScopeRules.CameraDeleted(scoped, "gate").Scope);
        Assert.Equal(plain, ScopeRules.CameraDeleted(plain, "gate"));
    }

    [Fact]
    public void A_camera_that_reuses_a_deleted_id_starts_like_any_new_camera()
    {
        User excluded = User.Viewer("x", CameraScope.AllExcept("gate"));
        User included = User.Viewer("i", CameraScope.NoneExcept("gate"));

        User excludedAfter = ScopeRules.CameraAdded(ScopeRules.CameraDeleted(excluded, "gate"), "gate", "admin");
        User includedAfter = ScopeRules.CameraAdded(ScopeRules.CameraDeleted(included, "gate"), "gate", "admin");

        Assert.True(Allowed(excludedAfter, AccessAction.ViewLive, "gate"));
        Assert.False(Allowed(includedAfter, AccessAction.ViewLive, "gate"));
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("e")]
    public void After_a_missed_delete_a_camera_with_the_same_id_gives_nobody_access_they_were_not_given(string addedBy)
    {
        // "gate" was deleted, but nobody ran the delete rule: every list still names it.
        User viewer = User.Viewer("v", CameraScope.NoneExcept("gate", "yard"));
        User editor = User.Editor("e", CameraScope.NoneExcept("gate"), CameraScope.NoneExcept("gate", "yard"));
        User other = User.Editor("o", CameraScope.NoneExcept("gate"), CameraScope.NoneExcept("gate"));
        var token = new ApiToken("t", "a", TokenRightRules.All, CameraScope.NoneExcept("gate", "yard"));
        Assert.True(Allowed(viewer, AccessAction.ViewLive, "gate"));
        Assert.True(AccessControl.Decide(new Principal(User.Admin("a"), token), AccessAction.ViewEvents, "gate").Allowed);

        User viewerAfter = ScopeRules.CameraAdded(viewer, "gate", addedBy);
        User editorAfter = ScopeRules.CameraAdded(editor, "gate", addedBy);
        User otherAfter = ScopeRules.CameraAdded(other, "gate", addedBy);
        ApiToken tokenAfter = ScopeRules.CameraAdded(token, "gate");

        bool editorAddedIt = addedBy == "e";
        Assert.False(Allowed(viewerAfter, AccessAction.ViewLive, "gate"));
        Assert.Equal(editorAddedIt, Allowed(editorAfter, AccessAction.ViewLive, "gate"));
        Assert.Equal(editorAddedIt, Allowed(editorAfter, AccessAction.EditCamera, "gate"));
        Assert.False(Allowed(otherAfter, AccessAction.ViewLive, "gate"));
        Assert.False(Allowed(otherAfter, AccessAction.EditCamera, "gate"));
        Assert.False(AccessControl.Decide(new Principal(User.Admin("a"), tokenAfter), AccessAction.ViewLive, "gate").Allowed);
        Assert.Equal(
            new AccessDecision(false, AccessReason.OutsideViewScope),
            AccessControl.Decide(new Principal(User.Admin("a"), tokenAfter), AccessAction.ViewEvents, "gate"));

        // Nothing else moved.
        Assert.Equal(CameraScope.NoneExcept("yard"), viewerAfter.ViewScope);
        Assert.Equal(CameraScope.NoneExcept("yard"), tokenAfter.Scope);
        Assert.True(Allowed(editorAfter, AccessAction.EditCamera, "yard"));
    }

    [Fact]
    public void A_stale_exception_does_not_keep_a_new_camera_out_of_an_all_except_scope()
    {
        User viewer = User.Viewer("v", CameraScope.AllExcept("gate"));
        var token = new ApiToken("t", "v", TokenRights.Read | TokenRights.Images, CameraScope.AllExcept("gate"));

        User after = ScopeRules.CameraAdded(viewer, "gate", "admin");
        ApiToken tokenAfter = ScopeRules.CameraAdded(token, "gate");

        Assert.True(AccessControl.Decide(new Principal(after, tokenAfter), AccessAction.ViewEvents, "gate").Allowed);
    }

    [Fact]
    public void A_missing_adder_never_matches_a_user_without_an_id()
    {
        var nameless = new User(null!, Role.Editor, CameraScope.None, CameraScope.None);

        User after = ScopeRules.CameraAdded(nameless, NewCamera, addedByUserId: null);

        Assert.False(Allowed(after, AccessAction.EditCamera, NewCamera));
    }

    [Theory]
    [InlineData("Porch")]
    [InlineData(" porch")]
    [InlineData("")]
    public void A_camera_cannot_be_added_under_an_id_that_is_not_canonical(string id)
    {
        Assert.Throws<ArgumentException>(() => ScopeRules.CameraAdded(User.Editor("e", CameraScope.None, CameraScope.None), id, "e"));
        Assert.Throws<ArgumentException>(() => ScopeRules.CameraAdded(new ApiToken("t", "e", TokenRights.Read | TokenRights.Images), id));
    }

    [Fact]
    public void Deleting_a_camera_nobody_lists_changes_nothing()
    {
        User editor = User.Editor("e", CameraScope.AllExcept("yard"), CameraScope.NoneExcept("yard"));

        Assert.Equal(editor, ScopeRules.CameraDeleted(editor, "gate"));
    }

    private static bool Allowed(User user, AccessAction action, string camera) =>
        AccessControl.Decide(new Principal(user), action, camera).Allowed;
}
