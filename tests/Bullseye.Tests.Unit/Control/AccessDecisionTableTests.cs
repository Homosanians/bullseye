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

            // Full: every action.
            foreach (AccessAction action in Enum.GetValues<AccessAction>())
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

    [Fact]
    public void A_lower_role_token_on_an_admin_holds_only_what_its_role_holds()
    {
        var editorToken = new Principal(User.Admin("a"), ApiToken.Create("t", "a", Role.Editor));

        Assert.False(AccessControl.Decide(editorToken, AccessAction.DeleteCamera, Gate).Allowed);
        Assert.False(AccessControl.Decide(editorToken, AccessAction.DeleteFootage, Gate).Allowed);
        Assert.True(AccessControl.Decide(editorToken, AccessAction.EditCamera, Gate).Allowed);
    }

    [Fact]
    public void A_token_never_gives_more_than_its_owners_permissions()
    {
        User owner = UserFor(AccessLevel.LiveOnly, Live);
        var token = ApiToken.Create("t", owner.Id, Role.Admin);

        Assert.Equal(
            new AccessDecision(false, AccessReason.PermissionMissing),
            AccessControl.Decide(new Principal(owner, token), AccessAction.ViewRecordings, Gate));
    }
}
