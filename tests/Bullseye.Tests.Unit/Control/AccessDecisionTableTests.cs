using Bullseye.Control.Domain.Access;

namespace Bullseye.Tests.Unit.Control;

public class AccessDecisionTableTests
{
    private const string Gate = "gate";
    private const string Yard = "yard";

    private const Permissions Live = Permissions.Live;
    private const Permissions Playback = Permissions.Playback;

    /// <summary>
    /// Builds the user a level and a set give, the way the app will: the role is derived, the
    /// view scope is the gate (or nothing), the edit scope is the gate where the set allows editing.
    /// </summary>
    private static User UserFor(AccessLevel level, Permissions set, bool emptyViewScope = false)
    {
        Role role = PermissionRules.RoleFor(level, set);
        CameraScope view = emptyViewScope ? CameraScope.NoneExcept() : CameraScope.NoneExcept(Gate);
        CameraScope edit = set.HasFlag(Permissions.EditDeviceSettings) ? CameraScope.NoneExcept(Gate) : CameraScope.None;
        return role == Role.Admin
            ? User.Admin("u")
            : new User("u", role, view, edit) { Permissions = set };
    }

    public static TheoryData<AccessLevel, Permissions, bool, AccessAction, string?, bool, AccessReason> Table
    {
        get
        {
            var d = new TheoryData<AccessLevel, Permissions, bool, AccessAction, string?, bool, AccessReason>();
            AccessLevel live = AccessLevel.LiveOnly;
            AccessLevel view = AccessLevel.ViewOnly;
            AccessLevel custom = AccessLevel.Custom;
            Permissions liveSet = PermissionRules.Preset(AccessLevel.LiveOnly);
            Permissions viewSet = PermissionRules.Preset(AccessLevel.ViewOnly);

            // Live only.
            d.Add(live, liveSet, false, AccessAction.ViewLive, Gate, true, AccessReason.InViewScope);
            d.Add(live, liveSet, false, AccessAction.ViewLive, Yard, false, AccessReason.OutsideViewScope);
            d.Add(live, liveSet, false, AccessAction.ViewRecordings, Gate, false, AccessReason.PermissionMissing);
            d.Add(live, liveSet, false, AccessAction.Export, Gate, false, AccessReason.PermissionMissing);
            d.Add(live, liveSet, false, AccessAction.DeleteFootage, Gate, false, AccessReason.PermissionMissing);
            d.Add(live, liveSet, false, AccessAction.ViewEvents, Gate, true, AccessReason.InViewScope);
            d.Add(live, liveSet, false, AccessAction.ManageCases, null, false, AccessReason.PermissionMissing);
            d.Add(live, liveSet, false, AccessAction.UseApp, null, true, AccessReason.RoleAllows);
            d.Add(live, liveSet, false, AccessAction.AddCamera, null, false, AccessReason.PermissionMissing);
            d.Add(live, liveSet, false, AccessAction.ViewAudit, null, false, AccessReason.AdminOnly);

            // View only.
            d.Add(view, viewSet, false, AccessAction.ViewRecordings, Gate, true, AccessReason.InViewScope);
            d.Add(view, viewSet, false, AccessAction.ViewRecordings, Yard, false, AccessReason.OutsideViewScope);
            d.Add(view, viewSet, false, AccessAction.Export, Gate, true, AccessReason.InViewScope);
            d.Add(view, viewSet, false, AccessAction.ManageCases, null, true, AccessReason.RoleAllows);
            d.Add(view, viewSet, false, AccessAction.EditCamera, Gate, false, AccessReason.PermissionMissing);

            // Custom sets.
            d.Add(custom, Live | Playback, false, AccessAction.Export, Gate, false, AccessReason.PermissionMissing);
            d.Add(custom, Live | Playback | Permissions.DeleteFootage, false, AccessAction.DeleteFootage, Gate, true, AccessReason.InViewScope);

            Permissions edit = Live | Permissions.EditDeviceSettings;
            d.Add(custom, edit, false, AccessAction.EditCamera, Gate, true, AccessReason.InEditScope);
            d.Add(custom, edit, false, AccessAction.EditCamera, Yard, false, AccessReason.OutsideEditScope);
            d.Add(custom, edit, false, AccessAction.AddCamera, null, true, AccessReason.RoleAllows);
            d.Add(custom, edit, false, AccessAction.DeleteCamera, Gate, false, AccessReason.PermissionMissing);

            Permissions remove = edit | Permissions.RemoveDevice;
            d.Add(custom, remove, false, AccessAction.DeleteCamera, Gate, true, AccessReason.InEditScope);
            d.Add(custom, remove, false, AccessAction.DeleteCamera, Yard, false, AccessReason.OutsideEditScope);

            // Whoever may edit may view, with an empty view scope.
            d.Add(custom, edit, true, AccessAction.ViewLive, Gate, true, AccessReason.InEditScope);
            d.Add(custom, edit, true, AccessAction.ViewRecordings, Gate, false, AccessReason.PermissionMissing);

            // Sending events is a module's alone: the one action Full does not give.
            d.Add(AccessLevel.Full, Permissions.All, false, AccessAction.SendEvents, Gate, false, AccessReason.ModuleOnly);
            d.Add(AccessLevel.Full, Permissions.All, false, AccessAction.SendEvents, Yard, false, AccessReason.ModuleOnly);
            d.Add(AccessLevel.Full, Permissions.All, false, AccessAction.SendEvents, null, false, AccessReason.CameraRequired);

            // Full: every other action.
            foreach (AccessAction action in Enum.GetValues<AccessAction>().Where(action => action != AccessAction.SendEvents))
            {
                if (AccessControl.ConcernsCamera(action))
                {
                    d.Add(AccessLevel.Full, Permissions.All, false, action, Gate, true, AccessReason.Admin);
                    d.Add(AccessLevel.Full, Permissions.All, false, action, Yard, true, AccessReason.Admin);
                    d.Add(AccessLevel.Full, Permissions.All, false, action, null, false, AccessReason.CameraRequired);
                }
                else
                {
                    d.Add(AccessLevel.Full, Permissions.All, false, action, null, true, AccessReason.Admin);
                }
            }

            // A user stored with no permissions.
            d.Add(custom, Permissions.None, false, AccessAction.ViewLive, Gate, false, AccessReason.PermissionMissing);
            d.Add(custom, Permissions.None, false, AccessAction.UseApp, null, true, AccessReason.RoleAllows);

            // Admin-only actions for everyone else.
            foreach ((AccessLevel level, Permissions set) in new[]
            {
                (live, liveSet),
                (view, viewSet),
                (custom, edit),
                (custom, remove),
                (custom, Permissions.None),
            })
            {
                d.Add(level, set, false, AccessAction.ManageUsers, null, false, AccessReason.AdminOnly);
                d.Add(level, set, false, AccessAction.ChangeSystemSettings, null, false, AccessReason.AdminOnly);
            }

            return d;
        }
    }

    [Theory]
    [MemberData(nameof(Table))]
    public void Every_level_action_and_scope_gives_the_documented_answer(
        AccessLevel level,
        Permissions set,
        bool emptyViewScope,
        AccessAction action,
        string? camera,
        bool allowed,
        AccessReason reason)
    {
        User user = UserFor(level, set, emptyViewScope);

        AccessDecision decision = AccessControl.Decide(new Principal(user), action, camera);

        Assert.Equal(new AccessDecision(allowed, reason), decision);
    }

    [Fact]
    public void A_set_that_is_not_closed_still_decides_by_the_flags_it_holds()
    {
        // A stored row damaged by hand: PlaybackDownload without Playback.
        var user = new User("u", Role.Viewer, CameraScope.NoneExcept(Gate), CameraScope.None)
        {
            Permissions = Live | Permissions.PlaybackDownload,
        };

        Assert.Equal(
            new AccessDecision(false, AccessReason.PermissionMissing),
            AccessControl.Decide(new Principal(user), AccessAction.Export, Gate));
        Assert.Equal(
            new AccessDecision(true, AccessReason.InViewScope),
            AccessControl.Decide(new Principal(user), AccessAction.ViewLive, Gate));
    }

    private static User EditorWith(Permissions set) =>
        new("u", Role.Editor, CameraScope.NoneExcept(Gate), CameraScope.NoneExcept(Gate)) { Permissions = set };

    [Fact]
    public void An_editor_with_a_custom_set_lacking_edit_device_settings_may_not_control_ptz()
    {
        User editor = EditorWith(Live | Playback);

        Assert.Equal(
            new AccessDecision(false, AccessReason.PermissionMissing),
            AccessControl.Decide(new Principal(editor), AccessAction.ControlPtz, Gate));
    }

    [Fact]
    public void A_default_editor_may_control_ptz_in_the_edit_scope()
    {
        User editor = User.Editor("e", CameraScope.NoneExcept(Gate), CameraScope.NoneExcept(Gate));

        Assert.Equal(
            new AccessDecision(true, AccessReason.InEditScope),
            AccessControl.Decide(new Principal(editor), AccessAction.ControlPtz, Gate));
        Assert.Equal(
            new AccessDecision(false, AccessReason.OutsideEditScope),
            AccessControl.Decide(new Principal(editor), AccessAction.ControlPtz, Yard));
    }

    [Fact]
    public void Test_ptz_and_tune_stream_stay_admin_only_whatever_the_permissions()
    {
        User editor = EditorWith(Permissions.All);

        Assert.Equal(AccessReason.AdminOnly, AccessControl.Decide(new Principal(editor), AccessAction.TestPtz, Gate).Reason);
        Assert.Equal(AccessReason.AdminOnly, AccessControl.Decide(new Principal(editor), AccessAction.TuneStream).Reason);
    }

    [Fact]
    public void Cases_need_a_view_scope_holding_a_camera()
    {
        Permissions viewSet = PermissionRules.Preset(AccessLevel.ViewOnly);

        Assert.Equal(
            new AccessDecision(false, AccessReason.OutsideViewScope),
            AccessControl.Decide(new Principal(UserFor(AccessLevel.ViewOnly, viewSet, emptyViewScope: true)), AccessAction.ManageCases));
        Assert.Equal(
            new AccessDecision(true, AccessReason.RoleAllows),
            AccessControl.Decide(new Principal(UserFor(AccessLevel.ViewOnly, viewSet)), AccessAction.ManageCases));
    }

    [Fact]
    public void No_token_opens_cases_whatever_its_rights_scope_and_owner()
    {
        // The last one reaches a camera through the edit scope alone.
        (User Owner, AccessReason Reason)[] owners =
        [
            (User.Admin("u"), AccessReason.Admin),
            (UserFor(AccessLevel.ViewOnly, PermissionRules.Preset(AccessLevel.ViewOnly)), AccessReason.RoleAllows),
            (UserFor(AccessLevel.Custom, Live | Playback | Permissions.EditDeviceSettings, emptyViewScope: true), AccessReason.RoleAllows),
        ];
        CameraScope?[] scopes = [null, CameraScope.All, CameraScope.NoneExcept(Gate), CameraScope.None];

        foreach ((User owner, AccessReason reason) in owners)
        {
            Assert.Equal(new AccessDecision(true, reason), AccessControl.Decide(new Principal(owner), AccessAction.ManageCases));
            for (TokenRights rights = TokenRights.None; rights <= TokenRightRules.All; rights++)
            {
                foreach (CameraScope? scope in scopes)
                {
                    Assert.Equal(
                        new AccessDecision(false, AccessReason.TokenTooNarrow),
                        AccessControl.Decide(new Principal(owner, new ApiToken("t", owner.Id, rights, scope)), AccessAction.ManageCases));
                }
            }
        }
    }

    [Fact]
    public void Footage_deletion_is_held_to_the_view_scope_for_a_custom_set()
    {
        User user = UserFor(AccessLevel.Custom, Live | Playback | Permissions.DeleteFootage);

        Assert.Equal(
            new AccessDecision(false, AccessReason.OutsideViewScope),
            AccessControl.Decide(new Principal(user), AccessAction.DeleteFootage, Yard));
    }

    [Fact]
    public void Sets_with_a_missing_parent_deny_the_child_action()
    {
        // DeleteFootage without Playback, and RemoveDevice without EditDeviceSettings.
        User footage = new User("u", Role.Viewer, CameraScope.NoneExcept(Gate), CameraScope.None)
        {
            Permissions = Live | Permissions.DeleteFootage,
        };
        User remove = EditorWith(Live | Permissions.RemoveDevice);

        Assert.Equal(
            new AccessDecision(false, AccessReason.PermissionMissing),
            AccessControl.Decide(new Principal(footage), AccessAction.DeleteFootage, Gate));
        Assert.Equal(
            new AccessDecision(false, AccessReason.PermissionMissing),
            AccessControl.Decide(new Principal(remove), AccessAction.DeleteCamera, Gate));
    }

    [Fact]
    public void A_token_with_every_right_deletes_no_camera_its_editor_owner_may_delete()
    {
        User owner = EditorWith(Live | Permissions.EditDeviceSettings | Permissions.RemoveDevice);
        var token = new ApiToken("t", owner.Id, TokenRightRules.All);

        Assert.Equal(
            new AccessDecision(true, AccessReason.InEditScope),
            AccessControl.Decide(new Principal(owner), AccessAction.DeleteCamera, Gate));
        Assert.Equal(
            new AccessDecision(false, AccessReason.TokenTooNarrow),
            AccessControl.Decide(new Principal(owner, token), AccessAction.DeleteCamera, Gate));
        Assert.False(AccessControl.Decide(new Principal(owner, token), AccessAction.DeleteCamera, Yard).Allowed);
    }

    [Fact]
    public void A_token_that_reads_on_a_custom_editor_owner_may_read_but_not_edit_or_delete()
    {
        User owner = EditorWith(Live | Permissions.EditDeviceSettings | Permissions.RemoveDevice);
        var token = new ApiToken("t", owner.Id, TokenRights.Read | TokenRights.Images);
        var who = new Principal(owner, token);

        Assert.True(AccessControl.Decide(who, AccessAction.ViewEvents, Gate).Allowed);
        Assert.False(AccessControl.Decide(who, AccessAction.ViewLive, Gate).Allowed);
        Assert.False(AccessControl.Decide(who, AccessAction.EditCamera, Gate).Allowed);
        Assert.False(AccessControl.Decide(who, AccessAction.DeleteCamera, Gate).Allowed);
        Assert.False(AccessControl.Decide(who, AccessAction.AddCamera).Allowed);
    }

    public static TheoryData<int> AllSubsets => [.. Enumerable.Range(0, 64)];

    [Theory]
    [MemberData(nameof(AllSubsets))]
    public void Every_subset_of_the_six_permissions_decides_as_the_plain_chain_rules_say(int bits)
    {
        // An independent oracle: bit 0 live, 1 playback, 2 download, 3 delete footage, 4 edit, 5 remove.
        bool live = (bits & 1) != 0;
        bool playback = (bits & 2) != 0;
        bool download = (bits & 4) != 0;
        bool footage = (bits & 8) != 0;
        bool edit = (bits & 16) != 0;
        bool remove = (bits & 32) != 0;

        var set = (Permissions)bits;
        User user = new("u", edit ? Role.Editor : Role.Viewer, CameraScope.NoneExcept(Gate), edit ? CameraScope.NoneExcept(Gate) : CameraScope.None)
        {
            Permissions = set,
        };
        var who = new Principal(user);

        (AccessAction Action, bool Expected)[] cases =
        [
            (AccessAction.ViewLive, live),
            (AccessAction.ViewEvents, live),
            (AccessAction.ViewRecordings, live && playback),
            (AccessAction.Export, live && playback && download),
            (AccessAction.DeleteFootage, live && playback && footage),
            (AccessAction.EditCamera, live && edit),
            (AccessAction.ControlPtz, live && edit),
            (AccessAction.DeleteCamera, live && edit && remove),
        ];
        foreach ((AccessAction action, bool expected) in cases)
        {
            Assert.True(
                expected == AccessControl.Decide(who, action, Gate).Allowed,
                $"set {bits}, {action}: expected {expected}");
        }

        Assert.Equal(live && edit, AccessControl.Decide(who, AccessAction.AddCamera).Allowed);
        Assert.Equal(live && playback, AccessControl.Decide(who, AccessAction.ManageCases).Allowed);
        Assert.True(AccessControl.Decide(who, AccessAction.UseApp).Allowed);
    }

    [Fact]
    public void A_token_with_every_right_on_an_admin_edits_and_deletes_nothing()
    {
        var token = new Principal(User.Admin("a"), new ApiToken("t", "a", TokenRightRules.All));

        Assert.False(AccessControl.Decide(token, AccessAction.DeleteCamera, Gate).Allowed);
        Assert.False(AccessControl.Decide(token, AccessAction.DeleteFootage, Gate).Allowed);
        Assert.False(AccessControl.Decide(token, AccessAction.EditCamera, Gate).Allowed);
    }

    [Fact]
    public void A_token_never_gives_more_than_its_owners_permissions()
    {
        User owner = UserFor(AccessLevel.LiveOnly, Live);
        var token = new ApiToken("t", owner.Id, TokenRightRules.All);

        Assert.Equal(
            new AccessDecision(false, AccessReason.PermissionMissing),
            AccessControl.Decide(new Principal(owner, token), AccessAction.ViewRecordings, Gate));
    }
}
