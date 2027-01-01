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
            // A module's alone: no person may, whatever their role.
            (_, AccessAction.SendEvents) => Deny(AccessReason.ModuleOnly),

            (Role.Admin, _) => Allow(AccessReason.Admin),

            (Role.Viewer, AccessAction.ViewLive or AccessAction.ViewRecordings or AccessAction.Export or AccessAction.ViewEvents) =>
                inView ? Allow(AccessReason.InViewScope) : Deny(AccessReason.OutsideViewScope),
            // ControlPtz needs EditDeviceSettings, which a viewer's default set lacks.
            (Role.Viewer, AccessAction.ControlPtz) => Deny(AccessReason.PermissionMissing),
            // Talk is in the editor's default set and not in the viewer's.
            (Role.Viewer, AccessAction.Talk) => Deny(AccessReason.PermissionMissing),
            // So is Ptz: an admin ticks it for a viewer by hand.
            (Role.Viewer, AccessAction.MovePtz) => Deny(AccessReason.PermissionMissing),

            // The viewer's default permissions hold none of these, so the permission is what is missing.
            (Role.Viewer, AccessAction.EditCamera or AccessAction.AddCamera or AccessAction.DeleteCamera or AccessAction.DeleteFootage) =>
                Deny(AccessReason.PermissionMissing),
            // Every shape here leaves the view scope holding at least one camera, so cases are open.
            (Role.Viewer or Role.Editor, AccessAction.UseApp or AccessAction.SeeMode or AccessAction.ManageCases) => Allow(AccessReason.RoleAllows),
            (Role.Editor, AccessAction.DeleteCamera or AccessAction.DeleteFootage) => Deny(AccessReason.PermissionMissing),
            // Switching the mode is the SwitchMode permission's, which neither role holds by default (2026-11-23).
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

        // UseApp and SeeMode name no camera and need no scope. ManageCases needs a view scope holding a camera, which this one lacks.
        Assert.All(
            AllActions.Where(action => action is not (AccessAction.UseApp or AccessAction.SeeMode)),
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

    public static TheoryData<int> UnknownActions => [-1, (int)AllActions.Max() + 1, 99];

    [Theory]
    [MemberData(nameof(UnknownActions))]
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
                AccessControl.Decide(new Principal(user, new ApiToken("t", "u", TokenRightRules.All)), action, Camera));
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
        var token = new Principal(User.Admin("a"), new ApiToken("t", "a", TokenRightRules.All, CameraScope.AllExcept(Camera)));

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
                AccessControl.Decide(new Principal(null!, new ApiToken("t", null!, TokenRights.Read | TokenRights.Images)), action, Camera));
        }
    }

    [Fact]
    public void A_token_without_an_owner_id_does_not_match_a_user_without_an_id()
    {
        var nameless = new User(null!, Role.Admin, CameraScope.All, CameraScope.All);
        var who = new Principal(nameless, new ApiToken("t", null!, TokenRightRules.All));

        Assert.All(AllActions, action => Assert.Equal(Deny(AccessReason.TokenOwnerMismatch), AccessControl.Decide(who, action, Camera)));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(32)]
    [InlineData(99)]
    public void A_token_with_a_right_outside_the_enum_is_denied_everything(int rights)
    {
        var who = new Principal(User.Admin("a"), new ApiToken("t", "a", (TokenRights)rights));

        Assert.All(
            AllActions.Where(action => action != AccessAction.SendEvents),
            action => Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(who, action, Camera)));

        // The owner may not do this one either, and the owner's refusal is the one told.
        Assert.Equal(Deny(AccessReason.ModuleOnly), AccessControl.Decide(who, AccessAction.SendEvents, Camera));
    }

    [Fact]
    public void A_user_with_missing_scopes_sees_nothing_and_nothing_throws()
    {
        var broken = new User("u", Role.Editor, null!, null!);

        Assert.False(Decide(broken, AccessAction.ViewLive, Camera).Allowed);
        Assert.False(Decide(broken, AccessAction.EditCamera, Camera).Allowed);
    }

    [Fact]
    public void A_token_with_every_right_and_no_scope_acts_as_its_owner_on_what_is_open_to_tokens_and_does_nothing_else()
    {
        User editor = User.Editor("e", CameraScope.NoneExcept(Camera), CameraScope.NoneExcept(Camera));
        var token = new ApiToken("t", "e", TokenRightRules.All);
        AccessAction[] open = [AccessAction.ViewEvents, AccessAction.ViewRecordings, AccessAction.SeeMode, AccessAction.SwitchMode];

        foreach (AccessAction action in AllActions)
        {
            foreach (string camera in new[] { Camera, "yard" })
            {
                AccessDecision asOwner = Decide(editor, action, camera);
                AccessDecision expected = open.Contains(action) || !asOwner.Allowed ? asOwner : Deny(AccessReason.TokenTooNarrow);
                Assert.Equal(expected, AccessControl.Decide(new Principal(editor, token), action, camera));
            }
        }
    }

    [Fact]
    public void A_token_presented_with_another_user_is_denied()
    {
        var token = new ApiToken("t", "someone-else", TokenRightRules.All);

        AccessDecision decision = AccessControl.Decide(new Principal(User.Admin("a"), token), AccessAction.ViewLive, Camera);

        Assert.Equal(Deny(AccessReason.TokenOwnerMismatch), decision);
    }

    [Fact]
    public void A_tokens_scope_narrows_what_it_reads_and_it_edits_nothing()
    {
        User editor = User.Editor("e", CameraScope.All, CameraScope.All);
        var who = new Principal(editor, new ApiToken("t", "e", TokenRightRules.All, CameraScope.NoneExcept(Camera)));

        Assert.Equal(Allow(AccessReason.InViewScope), AccessControl.Decide(who, AccessAction.ViewEvents, Camera));
        Assert.Equal(Allow(AccessReason.InViewScope), AccessControl.Decide(who, AccessAction.ViewRecordings, Camera));
        Assert.Equal(Deny(AccessReason.OutsideViewScope), AccessControl.Decide(who, AccessAction.ViewEvents, "yard"));
        Assert.Equal(Deny(AccessReason.OutsideViewScope), AccessControl.Decide(who, AccessAction.ViewRecordings, "yard"));
        foreach (string camera in new[] { Camera, "yard" })
        {
            Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(who, AccessAction.ViewLive, camera));
            Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(who, AccessAction.EditCamera, camera));
        }
    }

    [Fact]
    public void An_admins_token_does_what_its_rights_name_and_edits_nothing()
    {
        var reads = new Principal(User.Admin("a"), new ApiToken("t", "a", TokenRights.Read | TokenRights.Images));
        var everything = new Principal(User.Admin("a"), new ApiToken("t", "a", TokenRightRules.All));

        Assert.True(AccessControl.Decide(reads, AccessAction.ViewRecordings, Camera).Allowed);
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(reads, AccessAction.EditCamera, Camera));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(reads, AccessAction.AddCamera));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(everything, AccessAction.EditCamera, Camera));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(everything, AccessAction.DeleteCamera, Camera));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(everything, AccessAction.ManageUsers));
    }

    public static TheoryData<Role, TokenRights, AccessAction, bool, bool> TokenMatrix
    {
        get
        {
            var data = new TheoryData<Role, TokenRights, AccessAction, bool, bool>();
            foreach (Role ownerRole in Enum.GetValues<Role>())
            {
                foreach (TokenRights rights in new[] { TokenRights.Read, TokenRights.Read | TokenRights.Images, TokenRightRules.All })
                {
                    foreach (AccessAction action in AllActions)
                    {
                        data.Add(ownerRole, rights, action, false, false);
                        data.Add(ownerRole, rights, action, true, false);
                        data.Add(ownerRole, rights, action, false, true);
                        data.Add(ownerRole, rights, action, true, true);
                    }
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(TokenMatrix))]
    public void Owner_role_by_token_rights_by_action_by_scope(Role ownerRole, TokenRights rights, AccessAction action, bool inView, bool inEdit)
    {
        // This oracle assumes default owner sets: users built with new User(...) hold their role's
        // default permissions. Custom sets are covered in AccessDecisionTableTests.
        var owner = new User(
            "o",
            ownerRole,
            inView ? CameraScope.NoneExcept(Camera) : CameraScope.None,
            inEdit ? CameraScope.NoneExcept(Camera) : CameraScope.None);

        // The token reads the cameras its owner may view and its own scope lets through.
        bool ownerViews = ownerRole == Role.Admin || inView || (ownerRole == Role.Editor && inEdit);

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
                AccessAction.ViewEvents => ownerViews && inToken,
                AccessAction.ViewRecordings => rights != TokenRights.Read && ownerViews && inToken,

                // The token's scope is about cameras; it does not touch what concerns none.
                AccessAction.SeeMode => rights == TokenRightRules.All,
                AccessAction.SwitchMode => rights == TokenRightRules.All && ownerRole == Role.Admin,

                // Live view, talking, moving, editing, cases and the rest are open to no token.
                _ => false,
            };

            bool allowed = AccessControl.Decide(new Principal(owner, new ApiToken("t", "o", rights, tokenScope)), action, Camera).Allowed;

            Assert.True(expected == allowed, $"token scope {tokenScope?.ToString() ?? "none"}: expected {expected}");
        }
    }

    [Fact]
    public void A_token_with_no_rights_may_do_nothing_whoever_owns_it()
    {
        foreach (CameraScope? scope in new[] { null, CameraScope.NoneExcept(Camera) })
        {
            var who = new Principal(User.Admin("a"), new ApiToken("t", "a", TokenRights.None, scope));
            Assert.All(AllActions, action => Assert.False(AccessControl.Decide(who, action, Camera).Allowed));
        }
    }

    [Theory]
    [InlineData(TokenRights.Read | TokenRights.Images)]
    [InlineData(TokenRightRules.All)]
    public void An_admins_camera_scoped_token_never_has_admin_power(TokenRights rights)
    {
        var who = new Principal(User.Admin("a"), new ApiToken("t", "a", rights, CameraScope.NoneExcept(Camera)));

        foreach (AccessAction action in new[] { AccessAction.ManageUsers, AccessAction.ChangeSystemSettings, AccessAction.TuneStream, AccessAction.DeleteCamera, AccessAction.TestPtz })
        {
            Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(who, action, Camera));
        }
    }

    [Fact]
    public void An_admins_camera_scoped_token_that_reads_cannot_manage_users_or_settings()
    {
        var who = new Principal(User.Admin("a"), new ApiToken("t", "a", TokenRights.Read | TokenRights.Images, CameraScope.NoneExcept(Camera)));

        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(who, AccessAction.ManageUsers));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(who, AccessAction.ChangeSystemSettings));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(who, AccessAction.AddCamera));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(who, AccessAction.EditCamera, Camera));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(who, AccessAction.ViewLive, Camera));
        Assert.True(AccessControl.Decide(who, AccessAction.ViewEvents, Camera).Allowed);
        Assert.True(AccessControl.Decide(who, AccessAction.ViewRecordings, Camera).Allowed);
    }

    [Fact]
    public void A_token_with_a_right_its_owner_lacks_has_it_only_once_the_owner_does()
    {
        var token = new ApiToken("t", "u", TokenRightRules.All);
        User editor = User.Editor("u", CameraScope.All, CameraScope.All);
        User admin = User.Admin("u");

        Assert.Equal(Deny(AccessReason.PermissionMissing), AccessControl.Decide(new Principal(editor, token), AccessAction.SwitchMode));
        Assert.Equal(Allow(AccessReason.Admin), AccessControl.Decide(new Principal(admin, token), AccessAction.SwitchMode));

        Assert.Equal(Deny(AccessReason.AdminOnly), AccessControl.Decide(new Principal(editor, token), AccessAction.ManageUsers));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(new Principal(editor, token), AccessAction.EditCamera, Camera));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(new Principal(admin, token), AccessAction.ManageUsers));
    }

    [Fact]
    public void A_token_cannot_widen_its_owner()
    {
        User viewer = User.Viewer("v", CameraScope.NoneExcept(Camera));
        var who = new Principal(viewer, new ApiToken("t", "v", TokenRightRules.All, CameraScope.All));

        Assert.True(AccessControl.Decide(who, AccessAction.ViewEvents, Camera).Allowed);
        Assert.Equal(Deny(AccessReason.OutsideViewScope), AccessControl.Decide(who, AccessAction.ViewEvents, "yard"));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(who, AccessAction.ViewLive, Camera));
        Assert.Equal(Deny(AccessReason.OutsideViewScope), AccessControl.Decide(who, AccessAction.ViewLive, "yard"));
        Assert.Equal(Deny(AccessReason.PermissionMissing), AccessControl.Decide(who, AccessAction.EditCamera, Camera));
        Assert.Equal(Deny(AccessReason.AdminOnly), AccessControl.Decide(who, AccessAction.ManageUsers));
    }

    [Fact]
    public void An_admins_token_with_a_scope_is_held_to_that_scope()
    {
        var who = new Principal(User.Admin("a"), new ApiToken("t", "a", TokenRightRules.All, CameraScope.NoneExcept(Camera)));

        Assert.Equal(Allow(AccessReason.Admin), AccessControl.Decide(who, AccessAction.ViewRecordings, Camera));
        Assert.Equal(Deny(AccessReason.OutsideViewScope), AccessControl.Decide(who, AccessAction.ViewRecordings, "yard"));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(who, AccessAction.DeleteCamera, Camera));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(who, AccessAction.DeleteCamera, "yard"));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(who, AccessAction.ViewLive, "yard"));
    }

    [Fact]
    public void Narrowing_the_owner_narrows_the_token_at_the_next_decision()
    {
        var token = new ApiToken("t", "e", TokenRightRules.All, CameraScope.NoneExcept(Camera, "yard"));
        User before = User.Editor("e", CameraScope.All, CameraScope.All);
        User scopedDown = before with { ViewScope = CameraScope.NoneExcept("yard"), EditScope = CameraScope.None };
        User demoted = before with { Role = Role.Viewer };

        Assert.True(AccessControl.Decide(new Principal(before, token), AccessAction.ViewRecordings, Camera).Allowed);
        Assert.Equal(Deny(AccessReason.OutsideViewScope), AccessControl.Decide(new Principal(scopedDown, token), AccessAction.ViewRecordings, Camera));
        Assert.True(AccessControl.Decide(new Principal(scopedDown, token), AccessAction.ViewRecordings, "yard").Allowed);

        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(new Principal(before, token), AccessAction.EditCamera, Camera));
        Assert.Equal(Deny(AccessReason.OutsideViewScope), AccessControl.Decide(new Principal(scopedDown, token), AccessAction.ViewLive, Camera));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(new Principal(scopedDown, token), AccessAction.ViewLive, "yard"));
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
