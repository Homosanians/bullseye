using Bullseye.Control.Domain.Access;

namespace Bullseye.Tests.Unit.Control;

public class AccessControlTests
{
    private const string Camera = "gate";

    private static readonly AccessAction[] AllActions = Enum.GetValues<AccessAction>();

    private static readonly AccessAction[] ViewActions =
    [
        AccessAction.ViewLive,
        AccessAction.ViewRecordings,
        AccessAction.Export,
        AccessAction.ViewEvents,
    ];

    /// <summary>The four ways a scope can relate to one camera.</summary>
    public enum Shape
    {
        AllExceptOthers,
        AllExceptThis,
        NoneExceptThis,
        NoneExceptOthers,
    }

    public static TheoryData<Role, AccessAction, Shape, Shape> FullMatrix
    {
        get
        {
            var data = new TheoryData<Role, AccessAction, Shape, Shape>();
            foreach (Role role in Enum.GetValues<Role>())
            {
                foreach (AccessAction action in AllActions)
                {
                    foreach (Shape view in Enum.GetValues<Shape>())
                    {
                        foreach (Shape edit in Enum.GetValues<Shape>())
                        {
                            data.Add(role, action, view, edit);
                        }
                    }
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(FullMatrix))]
    public void Role_by_action_by_scope_shape(Role role, AccessAction action, Shape view, Shape edit)
    {
        var user = new User("u", role, Scope(view), Scope(edit));
        bool inView = view is Shape.AllExceptOthers or Shape.NoneExceptThis;
        bool inEdit = edit is Shape.AllExceptOthers or Shape.NoneExceptThis;

        AccessDecision decision = AccessControl.Decide(new Principal(user), action, Camera);

        // The spec's table, written out per role.
        AccessDecision expected = (role, action) switch
        {
            (Role.Admin, _) => Allow(AccessReason.Admin),

            (Role.Viewer, AccessAction.ViewLive or AccessAction.ViewRecordings or AccessAction.Export or AccessAction.ViewEvents) =>
                inView ? Allow(AccessReason.InViewScope) : Deny(AccessReason.OutsideViewScope),
            // ControlPtz needs EditDeviceSettings, which a viewer's default set lacks.
            (Role.Viewer, AccessAction.ControlPtz) => Deny(AccessReason.PermissionMissing),
            // Talk (Phase 1e) is in the editor's default set and not in the viewer's.
            (Role.Viewer, AccessAction.Talk) => Deny(AccessReason.PermissionMissing),
            // So is Ptz: an admin ticks it for a viewer by hand.
            (Role.Viewer, AccessAction.MovePtz) => Deny(AccessReason.PermissionMissing),

            // Phase 1b: the viewer's default permissions hold none of these, so the permission is what is missing.
            (Role.Viewer, AccessAction.EditCamera or AccessAction.AddCamera or AccessAction.DeleteCamera or AccessAction.DeleteFootage) =>
                Deny(AccessReason.PermissionMissing),
            // Every shape here leaves the view scope holding at least one camera, so cases are open.
            (Role.Viewer or Role.Editor, AccessAction.UseApp or AccessAction.ManageCases) => Allow(AccessReason.RoleAllows),
            (Role.Editor, AccessAction.DeleteCamera or AccessAction.DeleteFootage) => Deny(AccessReason.PermissionMissing),
            // Switching the mode is the SwitchMode permission's, which neither role holds by default (spec 2026-11-23, O4).
            (Role.Viewer or Role.Editor, AccessAction.SwitchMode) => Deny(AccessReason.PermissionMissing),

            (Role.Editor, AccessAction.ViewLive or AccessAction.ViewRecordings or AccessAction.Export or AccessAction.ViewEvents or AccessAction.Talk or AccessAction.MovePtz) =>
                inView ? Allow(AccessReason.InViewScope)
                : inEdit ? Allow(AccessReason.InEditScope)
                : Deny(AccessReason.OutsideViewScope),
            (Role.Editor, AccessAction.EditCamera or AccessAction.ControlPtz) =>
                inEdit ? Allow(AccessReason.InEditScope) : Deny(AccessReason.OutsideEditScope),
            (Role.Editor, AccessAction.AddCamera) => Allow(AccessReason.RoleAllows),

            _ => Deny(AccessReason.AdminOnly),
        };

        Assert.Equal(expected, decision);
    }

    [Fact]
    public void An_editor_may_view_what_they_may_edit_even_when_the_view_scope_leaves_it_out()
    {
        User editor = User.Editor("e", CameraScope.AllExcept(Camera), CameraScope.NoneExcept(Camera));

        Assert.All(ViewActions, action => Assert.True(Decide(editor, action, Camera).Allowed));
        Assert.True(Decide(editor, AccessAction.EditCamera, Camera).Allowed);
    }

    [Fact]
    public void An_editor_may_view_without_editing()
    {
        User editor = User.Editor("e", CameraScope.All, CameraScope.None);

        Assert.True(Decide(editor, AccessAction.ViewLive, Camera).Allowed);
        Assert.Equal(Deny(AccessReason.OutsideEditScope), Decide(editor, AccessAction.EditCamera, Camera));
    }

    [Fact]
    public void A_viewers_edit_scope_gives_nothing()
    {
        var viewer = new User("v", Role.Viewer, CameraScope.None, CameraScope.All);

        // UseApp names no camera and needs no scope. ManageCases needs a view scope holding a camera, which this one lacks.
        Assert.All(
            AllActions.Where(action => action is not AccessAction.UseApp),
            action => Assert.False(Decide(viewer, action, Camera).Allowed));
    }

    [Theory]
    [InlineData(Role.Viewer)]
    [InlineData(Role.Editor)]
    [InlineData(Role.Admin)]
    public void An_action_on_a_camera_without_a_camera_is_denied(Role role)
    {
        var user = new User("u", role, CameraScope.All, CameraScope.All);

        foreach (AccessAction action in AllActions.Where(AccessControl.ConcernsCamera))
        {
            Assert.Equal(Deny(AccessReason.CameraRequired), Decide(user, action, null));
            Assert.Equal(Deny(AccessReason.CameraRequired), Decide(user, action, string.Empty));
        }
    }

    [Fact]
    public void Actions_that_concern_no_camera_ignore_the_camera()
    {
        User editor = User.Editor("e", CameraScope.None, CameraScope.None);

        Assert.Equal(Allow(AccessReason.RoleAllows), Decide(editor, AccessAction.AddCamera, null));
        Assert.Equal(Allow(AccessReason.RoleAllows), Decide(editor, AccessAction.AddCamera, Camera));
        Assert.Equal(Allow(AccessReason.Admin), Decide(User.Admin("a"), AccessAction.ManageUsers, null));
    }

    [Fact]
    public void An_unknown_action_or_role_is_denied()
    {
        Assert.Equal(Deny(AccessReason.UnknownAction), Decide(User.Admin("a"), (AccessAction)99, Camera));

        var odd = new User("u", (Role)99, CameraScope.All, CameraScope.All);
        Assert.All(AllActions, action => Assert.False(Decide(odd, action, Camera).Allowed));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(19)]
    [InlineData(99)]
    public void An_action_value_outside_the_enum_is_denied_for_every_role_with_or_without_a_camera(int value)
    {
        var action = (AccessAction)value;

        foreach (Role role in Enum.GetValues<Role>())
        {
            var user = new User("u", role, CameraScope.All, CameraScope.All);
            Assert.Equal(Deny(AccessReason.UnknownAction), Decide(user, action, Camera));
            Assert.Equal(Deny(AccessReason.UnknownAction), Decide(user, action, null));
            Assert.Equal(
                Deny(AccessReason.UnknownAction),
                AccessControl.Decide(new Principal(user, new ApiToken("t", "u", role)), action, Camera));
        }
    }

    [Theory]
    [InlineData("Gate")]
    [InlineData("GATE")]
    [InlineData(" gate")]
    [InlineData("gate ")]
    [InlineData("gate\n")]
    [InlineData("\tgate")]
    [InlineData("gаte")] // Cyrillic a
    [InlineData("gate/../yard")]
    public void A_variant_of_a_listed_id_does_not_get_past_an_all_except_list(string variant)
    {
        User viewer = User.Viewer("v", CameraScope.AllExcept(Camera));
        User editor = User.Editor("e", CameraScope.AllExcept(Camera), CameraScope.AllExcept(Camera));
        var token = new Principal(User.Admin("a"), new ApiToken("t", "a", Role.Admin, CameraScope.AllExcept(Camera)));

        Assert.False(CameraScope.AllExcept(Camera).Contains(variant));
        Assert.False(CameraScope.All.Contains(variant));
        foreach (AccessAction action in AllActions.Where(AccessControl.ConcernsCamera))
        {
            Assert.Equal(Deny(AccessReason.InvalidCameraId), Decide(viewer, action, variant));
            Assert.Equal(Deny(AccessReason.InvalidCameraId), Decide(editor, action, variant));
            Assert.Equal(Deny(AccessReason.InvalidCameraId), Decide(User.Admin("a"), action, variant));
            Assert.Equal(Deny(AccessReason.InvalidCameraId), AccessControl.Decide(token, action, variant));
        }
    }

    [Theory]
    [InlineData("Gate")]
    [InlineData(" gate")]
    [InlineData("gate ")]
    [InlineData("")]
    [InlineData(null)]
    public void A_scope_cannot_be_built_with_an_id_that_is_not_canonical(string? id)
    {
        Assert.Throws<ArgumentException>(() => CameraScope.AllExcept(Camera, id!));
        Assert.Throws<ArgumentException>(() => CameraScope.NoneExcept(id!));
        Assert.Throws<ArgumentException>(() => CameraScope.All.Including(id!));
        Assert.Throws<ArgumentException>(() => CameraScope.None.Including(id!));
    }

    [Fact]
    public void A_missing_principal_or_user_is_denied_with_a_reason_and_nothing_throws()
    {
        foreach (AccessAction action in AllActions)
        {
            Assert.Equal(Deny(AccessReason.NoPrincipal), AccessControl.Decide(null, action, Camera));
            Assert.Equal(Deny(AccessReason.NoPrincipal), AccessControl.Decide(new Principal(null!), action, Camera));
            Assert.Equal(
                Deny(AccessReason.NoPrincipal),
                AccessControl.Decide(new Principal(null!, ApiToken.Create("t", null!)), action, Camera));
        }
    }

    [Fact]
    public void A_token_without_an_owner_id_does_not_match_a_user_without_an_id()
    {
        var nameless = new User(null!, Role.Admin, CameraScope.All, CameraScope.All);
        var who = new Principal(nameless, new ApiToken("t", null!, Role.Admin));

        Assert.All(AllActions, action => Assert.Equal(Deny(AccessReason.TokenOwnerMismatch), AccessControl.Decide(who, action, Camera)));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    [InlineData(99)]
    public void A_token_with_a_role_outside_the_enum_is_denied_everything(int cap)
    {
        var who = new Principal(User.Admin("a"), new ApiToken("t", "a", (Role)cap));

        Assert.All(AllActions, action => Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(who, action, Camera)));
    }

    [Fact]
    public void A_user_with_missing_scopes_sees_nothing_and_nothing_throws()
    {
        var broken = new User("u", Role.Editor, null!, null!);

        Assert.False(Decide(broken, AccessAction.ViewLive, Camera).Allowed);
        Assert.False(Decide(broken, AccessAction.EditCamera, Camera).Allowed);
    }

    [Fact]
    public void A_token_with_its_owners_role_and_no_scope_acts_exactly_as_its_owner()
    {
        User editor = User.Editor("e", CameraScope.NoneExcept(Camera), CameraScope.NoneExcept(Camera));
        var token = new ApiToken("t", "e", Role.Editor);

        foreach (AccessAction action in AllActions)
        {
            foreach (string camera in new[] { Camera, "yard" })
            {
                Assert.Equal(Decide(editor, action, camera), AccessControl.Decide(new Principal(editor, token), action, camera));
            }
        }
    }

    [Fact]
    public void A_token_presented_with_another_user_is_denied()
    {
        var token = new ApiToken("t", "someone-else", Role.Admin);

        AccessDecision decision = AccessControl.Decide(new Principal(User.Admin("a"), token), AccessAction.ViewLive, Camera);

        Assert.Equal(Deny(AccessReason.TokenOwnerMismatch), decision);
    }

    [Fact]
    public void A_tokens_scope_narrows_viewing_and_editing()
    {
        User editor = User.Editor("e", CameraScope.All, CameraScope.All);
        var who = new Principal(editor, new ApiToken("t", "e", Role.Editor, CameraScope.NoneExcept(Camera)));

        Assert.Equal(Allow(AccessReason.InViewScope), AccessControl.Decide(who, AccessAction.ViewLive, Camera));
        Assert.Equal(Allow(AccessReason.InEditScope), AccessControl.Decide(who, AccessAction.EditCamera, Camera));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(who, AccessAction.ViewLive, "yard"));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(who, AccessAction.EditCamera, "yard"));
    }

    [Fact]
    public void A_tokens_role_below_its_owners_lowers_the_role()
    {
        var asViewer = new Principal(User.Admin("a"), new ApiToken("t", "a", Role.Viewer));
        var asEditor = new Principal(User.Admin("a"), new ApiToken("t", "a", Role.Editor));

        Assert.True(AccessControl.Decide(asViewer, AccessAction.ViewRecordings, Camera).Allowed);
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(asViewer, AccessAction.EditCamera, Camera));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(asViewer, AccessAction.AddCamera));
        Assert.True(AccessControl.Decide(asEditor, AccessAction.EditCamera, Camera).Allowed);
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(asEditor, AccessAction.DeleteCamera, Camera));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(asEditor, AccessAction.ManageUsers));
    }

    public static TheoryData<Role, Role, AccessAction, bool, bool> TokenMatrix
    {
        get
        {
            var data = new TheoryData<Role, Role, AccessAction, bool, bool>();
            foreach (Role ownerRole in Enum.GetValues<Role>())
            {
                foreach (Role tokenRole in Enum.GetValues<Role>())
                {
                    foreach (AccessAction action in AllActions)
                    {
                        data.Add(ownerRole, tokenRole, action, false, false);
                        data.Add(ownerRole, tokenRole, action, true, false);
                        data.Add(ownerRole, tokenRole, action, false, true);
                        data.Add(ownerRole, tokenRole, action, true, true);
                    }
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(TokenMatrix))]
    public void Owner_role_by_token_role_by_action_by_scope(Role ownerRole, Role tokenRole, AccessAction action, bool inView, bool inEdit)
    {
        // This oracle assumes default owner sets: users built with new User(...) hold their role's
        // default permissions. Custom sets are covered in AccessDecisionTableTests.
        var owner = new User(
            "o",
            ownerRole,
            inView ? CameraScope.NoneExcept(Camera) : CameraScope.None,
            inEdit ? CameraScope.NoneExcept(Camera) : CameraScope.None);

        // The token acts with the lower of the two roles, on the cameras its owner may reach
        // and its own scope lets through.
        Role role = (Role)Math.Min((int)ownerRole, (int)tokenRole);
        bool ownerViews = ownerRole == Role.Admin || inView || (ownerRole == Role.Editor && inEdit);
        bool ownerEdits = ownerRole == Role.Admin || (ownerRole == Role.Editor && inEdit);

        CameraScope?[] tokenScopes =
        [
            null,
            CameraScope.All,
            CameraScope.NoneExcept(Camera),
            CameraScope.AllExcept("yard"),
            CameraScope.None,
            CameraScope.NoneExcept("yard"),
            CameraScope.AllExcept(Camera),
        ];
        foreach (CameraScope? tokenScope in tokenScopes)
        {
            bool inToken = tokenScope?.Contains(Camera) ?? true;
            bool expected = action switch
            {
                AccessAction.ViewLive or AccessAction.ViewRecordings or AccessAction.Export or AccessAction.ViewEvents => ownerViews && inToken,
                AccessAction.Talk or AccessAction.MovePtz => role != Role.Viewer && ownerViews && inToken,
                AccessAction.EditCamera or AccessAction.ControlPtz => role != Role.Viewer && ownerEdits && inToken,
                AccessAction.DeleteCamera or AccessAction.DeleteFootage or AccessAction.TestPtz => role == Role.Admin && inToken,
                AccessAction.UseApp => true,

                // Playback on at least one camera: the owner reaches one and the token's scope lets one through.
                // An editor's edit scope counts only when the token itself acts as an editor.
                AccessAction.ManageCases =>
                    (ownerRole == Role.Admin || inView || (role == Role.Editor && inEdit)) && tokenScope != CameraScope.None,

                // The token's scope is about cameras; it does not touch what concerns none.
                AccessAction.AddCamera => role != Role.Viewer,
                _ => role == Role.Admin,
            };

            bool allowed = AccessControl.Decide(new Principal(owner, new ApiToken("t", "o", tokenRole, tokenScope)), action, Camera).Allowed;

            Assert.True(expected == allowed, $"token scope {tokenScope?.ToString() ?? "none"}: expected {expected}");
        }
    }

    [Fact]
    public void A_new_token_is_a_viewer_unless_a_role_is_chosen()
    {
        Assert.Equal(Role.Viewer, ApiToken.Create("t", "a").Role);
        Assert.Equal(Role.Viewer, ApiToken.Create("t", "a", scope: CameraScope.NoneExcept(Camera)).Role);
        Assert.Equal(Role.Admin, ApiToken.Create("t", "a", Role.Admin).Role);
    }

    [Theory]
    [InlineData(Role.Viewer, false)]
    [InlineData(Role.Editor, false)]
    [InlineData(Role.Admin, true)]
    public void An_admins_camera_scoped_token_has_admin_power_only_when_it_was_made_an_admin_token(Role tokenRole, bool allowed)
    {
        var who = new Principal(User.Admin("a"), new ApiToken("t", "a", tokenRole, CameraScope.NoneExcept(Camera)));

        foreach (AccessAction action in new[] { AccessAction.ManageUsers, AccessAction.ChangeSystemSettings, AccessAction.TuneStream, AccessAction.DeleteCamera, AccessAction.TestPtz })
        {
            AccessDecision decision = AccessControl.Decide(who, action, Camera);
            Assert.Equal(allowed ? Allow(AccessReason.Admin) : Deny(AccessReason.TokenTooNarrow), decision);
        }
    }

    [Fact]
    public void An_admins_camera_scoped_token_made_the_default_way_cannot_manage_users_or_settings()
    {
        var who = new Principal(User.Admin("a"), ApiToken.Create("t", "a", scope: CameraScope.NoneExcept(Camera)));

        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(who, AccessAction.ManageUsers));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(who, AccessAction.ChangeSystemSettings));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(who, AccessAction.AddCamera));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(who, AccessAction.EditCamera, Camera));
        Assert.True(AccessControl.Decide(who, AccessAction.ViewLive, Camera).Allowed);
    }

    [Fact]
    public void A_token_made_with_a_higher_role_than_its_owner_has_acts_with_the_owners()
    {
        var token = new ApiToken("t", "u", Role.Admin);
        User editor = User.Editor("u", CameraScope.All, CameraScope.All);

        Assert.Equal(Deny(AccessReason.AdminOnly), AccessControl.Decide(new Principal(editor, token), AccessAction.ManageUsers));
        Assert.True(AccessControl.Decide(new Principal(editor, token), AccessAction.EditCamera, Camera).Allowed);
        Assert.True(AccessControl.Decide(new Principal(User.Admin("u"), token), AccessAction.ManageUsers).Allowed);
    }

    [Fact]
    public void A_token_cannot_widen_its_owner()
    {
        User viewer = User.Viewer("v", CameraScope.NoneExcept(Camera));
        var who = new Principal(viewer, new ApiToken("t", "v", Role.Admin, CameraScope.All));

        Assert.True(AccessControl.Decide(who, AccessAction.ViewLive, Camera).Allowed);
        Assert.Equal(Deny(AccessReason.OutsideViewScope), AccessControl.Decide(who, AccessAction.ViewLive, "yard"));
        Assert.Equal(Deny(AccessReason.PermissionMissing), AccessControl.Decide(who, AccessAction.EditCamera, Camera));
        Assert.Equal(Deny(AccessReason.AdminOnly), AccessControl.Decide(who, AccessAction.ManageUsers));
    }

    [Fact]
    public void An_admins_token_with_a_scope_is_held_to_that_scope()
    {
        var who = new Principal(User.Admin("a"), new ApiToken("t", "a", Role.Admin, CameraScope.NoneExcept(Camera)));

        Assert.Equal(Allow(AccessReason.Admin), AccessControl.Decide(who, AccessAction.DeleteCamera, Camera));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(who, AccessAction.DeleteCamera, "yard"));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(who, AccessAction.ViewLive, "yard"));
    }

    [Fact]
    public void Narrowing_the_owner_narrows_the_token_at_the_next_decision()
    {
        var token = new ApiToken("t", "e", Role.Editor, CameraScope.NoneExcept(Camera, "yard"));
        User before = User.Editor("e", CameraScope.All, CameraScope.All);
        User scopedDown = before with { ViewScope = CameraScope.NoneExcept("yard"), EditScope = CameraScope.None };
        User demoted = before with { Role = Role.Viewer };

        Assert.True(AccessControl.Decide(new Principal(before, token), AccessAction.EditCamera, Camera).Allowed);
        Assert.Equal(Deny(AccessReason.OutsideViewScope), AccessControl.Decide(new Principal(scopedDown, token), AccessAction.ViewLive, Camera));
        Assert.True(AccessControl.Decide(new Principal(scopedDown, token), AccessAction.ViewLive, "yard").Allowed);
        Assert.Equal(Deny(AccessReason.PermissionMissing), AccessControl.Decide(new Principal(demoted, token), AccessAction.EditCamera, Camera));
    }

    [Fact]
    public void A_camera_scope_is_one_of_two_shapes()
    {
        Assert.True(CameraScope.All.Contains(Camera));
        Assert.False(CameraScope.None.Contains(Camera));
        Assert.False(CameraScope.AllExcept(Camera).Contains(Camera));
        Assert.True(CameraScope.AllExcept(Camera).Contains("yard"));
        Assert.True(CameraScope.NoneExcept(Camera).Contains(Camera));
        Assert.False(CameraScope.NoneExcept(Camera).Contains("yard"));
        Assert.False(CameraScope.All.Contains(null));
        Assert.False(CameraScope.NoneExcept("gate").Contains("Gate"));
    }

    [Fact]
    public void Scopes_with_the_same_shape_and_list_are_equal()
    {
        Assert.Equal(CameraScope.NoneExcept("a", "b"), CameraScope.NoneExcept("b", "a", "a"));
        Assert.Equal(CameraScope.NoneExcept("a", "b").GetHashCode(), CameraScope.NoneExcept("b", "a").GetHashCode());
        Assert.NotEqual(CameraScope.NoneExcept("a"), CameraScope.AllExcept("a"));
        Assert.NotEqual(CameraScope.NoneExcept("a"), CameraScope.NoneExcept("a", "b"));
        Assert.Equal(User.Viewer("v", CameraScope.NoneExcept("a")), User.Viewer("v", CameraScope.NoneExcept("a")));
    }

    private static AccessDecision Decide(User user, AccessAction action, string? camera) =>
        AccessControl.Decide(new Principal(user), action, camera);

    private static AccessDecision Allow(AccessReason reason) => new(true, reason);

    private static AccessDecision Deny(AccessReason reason) => new(false, reason);

    private static CameraScope Scope(Shape shape) => shape switch
    {
        Shape.AllExceptOthers => CameraScope.AllExcept("yard"),
        Shape.AllExceptThis => CameraScope.AllExcept(Camera, "yard"),
        Shape.NoneExceptThis => CameraScope.NoneExcept(Camera, "yard"),
        _ => CameraScope.NoneExcept("yard"),
    };
}
