namespace Bullseye.Control.Domain.Access;

/// <summary>Everything access control decides. The first six concern one camera.</summary>
public enum AccessAction
{
    ViewLive,
    ViewRecordings,
    Export,
    ViewEvents,
    EditCamera,
    DeleteCamera,
    AddCamera,
    ManageUsers,
    ChangeSystemSettings,

    /// <summary>Set a camera stream's encoder over ONVIF (codec, resolution, frame rate, bitrate): admins only, for a camera being adopted too.</summary>
    TuneStream,

    /// <summary>
    /// Change a camera's PTZ setup: save, rename, rewrite and remove its presets, set its home, calibrate its view: admins, and editors
    /// with the camera in their edit scope. Viewers may not. Moving is <see cref="MovePtz"/>.
    /// </summary>
    ControlPtz,

    /// <summary>Run the PTZ self-test, which moves the camera and writes a test preset to it: admins only, for the cameras in their scope.</summary>
    TestPtz,

    /// <summary>Open the app at all: every signed-in user, whatever their permissions.</summary>
    UseApp,

    /// <summary>Delete a camera's recorded footage: needs the DeleteFootage permission and the camera in view.</summary>
    DeleteFootage,

    /// <summary>
    /// Reach the cases at all: needs Playback (D2). What the user may do with them is the <see cref="FeatureRules.Cases"/> feature's
    /// level, decided by <see cref="AccessControl.DecideFeature"/> on top (permissions layer 1).
    /// </summary>
    ManageCases,

    /// <summary>Read the audit log: admins only.</summary>
    ViewAudit,

    /// <summary>Talk through a camera's speaker: needs the Talk permission (and Live) and the camera in view or edit scope, like live view. No role gate: the permission decides.</summary>
    Talk,

    /// <summary>
    /// Move a camera (pan, tilt, zoom, focus), read its PTZ and presets, and go to a preset or home: needs the Ptz permission (and Live)
    /// and the camera in view or edit scope, like live view. No role gate: the permission decides.
    /// </summary>
    MovePtz,

    /// <summary>Switch the mode (Home or Away) or go back to the schedule: needs the SwitchMode permission. No camera is involved.</summary>
    SwitchMode,
}

/// <summary>Why a decision came out as it did. Goes to the audit log with the decision.</summary>
public enum AccessReason
{
    /// <summary>Allowed: admins may do everything on every camera.</summary>
    Admin,

    /// <summary>Allowed: the camera is in the view scope.</summary>
    InViewScope,

    /// <summary>Allowed: the camera is in the edit scope.</summary>
    InEditScope,

    /// <summary>Allowed: the role is enough and no camera is involved.</summary>
    RoleAllows,

    /// <summary>Denied: the action needs an editor.</summary>
    RoleTooLow,

    /// <summary>Denied: only an admin may do this.</summary>
    AdminOnly,

    /// <summary>Denied: the camera is outside the view scope.</summary>
    OutsideViewScope,

    /// <summary>Denied: the camera is outside the edit scope.</summary>
    OutsideEditScope,

    /// <summary>Denied: the action concerns a camera and none was named.</summary>
    CameraRequired,

    /// <summary>Denied: the token does not belong to the user it was presented with.</summary>
    TokenOwnerMismatch,

    /// <summary>Denied: the owner may do this, but the token was made narrower.</summary>
    TokenTooNarrow,

    /// <summary>Denied: the action is not one this version knows.</summary>
    UnknownAction,

    /// <summary>Denied: the camera id is not in canonical form, so it names no stored camera.</summary>
    InvalidCameraId,

    /// <summary>Denied: nobody is asking; the principal or its user is missing.</summary>
    NoPrincipal,

    /// <summary>Denied: the user lacks the permission the action needs, or one it depends on.</summary>
    PermissionMissing,

    /// <summary>Denied: the user's level of the feature is below what the request needs (permissions layer 1).</summary>
    FeatureLevelTooLow,
}

public readonly record struct AccessDecision(bool Allowed, AccessReason Reason);

/// <summary>
/// The access decision: one pure function of who asks, what they want to do, and the
/// camera it concerns. Applied everywhere a camera's data leaves the box.
///
/// Spec choices:
/// <list type="bullet">
/// <item>Export follows viewing: whoever may watch a camera's recordings may export them.</item>
/// <item>A camera action without a camera is denied for everyone, admins included; it
/// is a malformed request, not a question of access.</item>
/// <item>Every token has a role of its own (owner ruling, 2026-10-13) and acts with the
/// lower of that role and its owner's current role. So a camera-scoped token can manage
/// users or change system settings only when it was made an admin token on purpose and
/// its owner is still an admin.</item>
/// <item>A token's scope limits viewing and editing alike. An admin's token with a
/// scope is held to that scope on camera actions.</item>
/// <item>Whether a token is expired or revoked is the caller's check: it needs a clock
/// and a store, and this function has neither.</item>
/// </list>
/// </summary>
public static class AccessControl
{
    public static bool ConcernsCamera(AccessAction action) =>
        action is AccessAction.ViewLive
            or AccessAction.ViewRecordings
            or AccessAction.Export
            or AccessAction.ViewEvents
            or AccessAction.EditCamera
            or AccessAction.DeleteCamera
            or AccessAction.DeleteFootage
            or AccessAction.ControlPtz
            or AccessAction.TestPtz
            or AccessAction.Talk
            or AccessAction.MovePtz;

    /// <summary>The permission an action needs of a non-admin owner, or None when it needs none.</summary>
    private static Permissions Needed(AccessAction action) => action switch
    {
        AccessAction.ViewLive or AccessAction.ViewEvents => Permissions.Live,
        AccessAction.ViewRecordings or AccessAction.ManageCases => Permissions.Playback,
        AccessAction.Export => Permissions.PlaybackDownload,
        AccessAction.DeleteFootage => Permissions.DeleteFootage,
        AccessAction.EditCamera or AccessAction.AddCamera or AccessAction.ControlPtz => Permissions.EditDeviceSettings,
        AccessAction.DeleteCamera => Permissions.RemoveDevice,
        AccessAction.Talk => Permissions.Talk,
        AccessAction.MovePtz => Permissions.Ptz,
        AccessAction.SwitchMode => Permissions.SwitchMode,
        _ => Permissions.None,
    };

    /// <summary>
    /// Decides one request. For a token, pass the owner as they are now: the token's
    /// access is its own narrowing on top of the owner's current access, so narrowing
    /// the owner narrows every token they own at the next decision.
    /// </summary>
    /// <remarks>
    /// <paramref name="cameraId"/> must be the stored id of an existing camera, in canonical
    /// form (<see cref="CameraIds.IsCanonical"/>). Any other spelling is denied, never
    /// matched loosely, so a deny list cannot be passed with "Gate" or " gate". Nothing
    /// here throws: a missing principal or user is a denial with a reason.
    /// </remarks>
    public static AccessDecision Decide(Principal? who, AccessAction action, string? cameraId = null)
    {
        if (who?.User is not User owner)
        {
            return Deny(AccessReason.NoPrincipal);
        }

        AccessDecision asOwner = Evaluate(owner, owner.Role, tokenScope: null, action, cameraId);
        if (who.Token is not ApiToken token)
        {
            return asOwner;
        }

        // Two missing ids are not the same owner.
        if (token.OwnerId is null || owner.Id is null || !string.Equals(token.OwnerId, owner.Id, StringComparison.Ordinal))
        {
            return Deny(AccessReason.TokenOwnerMismatch);
        }

        if (!asOwner.Allowed)
        {
            return asOwner;
        }

        // The lower of the token's role and its owner's current role. A token role
        // outside the enum ranks below every role and is denied everything.
        Role role = Rank(token.Role) < Rank(owner.Role) ? token.Role : owner.Role;
        AccessDecision asToken = Evaluate(owner, role, token.Scope, action, cameraId);
        return asToken.Allowed ? asToken : Deny(AccessReason.TokenTooNarrow);
    }

    /// <summary>
    /// The decision for the owner's scopes, acted on with <paramref name="role"/> (the
    /// owner's own, or a token's lower one) and limited to <paramref name="tokenScope"/> when there is one.
    /// </summary>
    private static AccessDecision Evaluate(User owner, Role role, CameraScope? tokenScope, AccessAction action, string? cameraId)
    {
        if (Rank(role) < 0)
        {
            return Deny(AccessReason.RoleTooLow);
        }

        // The owner's permissions come first: an admin holds them all, anyone else needs the
        // action's permission and its whole parent chain, so a set that is not closed never
        // grants more than its closed part. A token acting with a lower role than its owner
        // is held to what that role holds by default as well, so it never does what its own
        // role alone could not (an editor token on an admin cannot delete a camera).
        Permissions needed = Needed(action);
        Permissions held = owner.Role == Role.Admin ? Permissions.All : owner.Permissions;
        if (Rank(role) < Rank(owner.Role))
        {
            held &= PermissionRules.DefaultFor(role);
        }

        bool permitted = needed == Permissions.None || PermissionRules.Holds(held, needed);

        // Every action is named in a switch below. An action nobody named is denied,
        // so a value added to the enum later allows nothing until it is given a rule.
        if (!ConcernsCamera(action))
        {
            // A request that names no camera is judged on permissions first.
            if (!permitted)
            {
                return Deny(AccessReason.PermissionMissing);
            }

            switch (action)
            {
                case AccessAction.AddCamera:
                    return role switch
                    {
                        Role.Admin => Allow(AccessReason.Admin),
                        Role.Editor => Allow(AccessReason.RoleAllows),
                        _ => Deny(AccessReason.RoleTooLow),
                    };

                case AccessAction.ManageCases:
                    // D2: Playback on at least one camera. The user's view scope (or, for an
                    // editor, edit scope) and the token's scope must each hold a camera.
                    bool ownerReaches = owner.Role == Role.Admin
                        || HasCamera(owner.ViewScope)
                        || (role == Role.Editor && owner.Role == Role.Editor && HasCamera(owner.EditScope));
                    if (!ownerReaches || (tokenScope is not null && !HasCamera(tokenScope)))
                    {
                        return Deny(AccessReason.OutsideViewScope);
                    }

                    return Allow(role == Role.Admin ? AccessReason.Admin : AccessReason.RoleAllows);

                case AccessAction.UseApp:
                case AccessAction.SwitchMode:
                    return Allow(role == Role.Admin ? AccessReason.Admin : AccessReason.RoleAllows);

                case AccessAction.ManageUsers:
                case AccessAction.ChangeSystemSettings:
                case AccessAction.ViewAudit:
                case AccessAction.TuneStream:
                    return role == Role.Admin ? Allow(AccessReason.Admin) : Deny(AccessReason.AdminOnly);

                default:
                    return Deny(AccessReason.UnknownAction);
            }
        }

        if (string.IsNullOrEmpty(cameraId))
        {
            return Deny(AccessReason.CameraRequired);
        }

        if (!CameraIds.IsCanonical(cameraId))
        {
            return Deny(AccessReason.InvalidCameraId);
        }

        // The camera is well formed; now what the user may do at all.
        if (!permitted)
        {
            return Deny(AccessReason.PermissionMissing);
        }

        // What the owner's own role and scopes give on this camera, cut down to the token's scope.
        bool ownerIsAdmin = owner.Role == Role.Admin;
        bool inToken = tokenScope is null || tokenScope.Contains(cameraId);
        bool inView = inToken && (ownerIsAdmin || (owner.ViewScope?.Contains(cameraId) ?? false));
        bool inEdit = inToken && (ownerIsAdmin || (owner.Role == Role.Editor && (owner.EditScope?.Contains(cameraId) ?? false)));

        switch (action)
        {
            case AccessAction.ControlPtz:
                if (role == Role.Viewer)
                {
                    return Deny(AccessReason.RoleTooLow);
                }

                return inEdit
                    ? Allow(role == Role.Admin ? AccessReason.Admin : AccessReason.InEditScope)
                    : Deny(AccessReason.OutsideEditScope);

            case AccessAction.TestPtz:
                if (role != Role.Admin)
                {
                    return Deny(AccessReason.AdminOnly);
                }

                return inEdit ? Allow(AccessReason.Admin) : Deny(AccessReason.OutsideEditScope);

            case AccessAction.EditCamera:
                if (role == Role.Viewer)
                {
                    return Deny(AccessReason.RoleTooLow);
                }

                return inEdit
                    ? Allow(role == Role.Admin ? AccessReason.Admin : AccessReason.InEditScope)
                    : Deny(AccessReason.OutsideEditScope);

            case AccessAction.DeleteCamera:
                // Q12: no longer admin-only. It needs RemoveDevice (checked above) and the camera in the edit scope.
                if (role == Role.Viewer)
                {
                    return Deny(AccessReason.RoleTooLow);
                }

                return inEdit
                    ? Allow(role == Role.Admin ? AccessReason.Admin : AccessReason.InEditScope)
                    : Deny(AccessReason.OutsideEditScope);

            case AccessAction.DeleteFootage:
            case AccessAction.ViewLive:
            case AccessAction.ViewRecordings:
            case AccessAction.Export:
            case AccessAction.ViewEvents:
            case AccessAction.Talk:
            case AccessAction.MovePtz:
                // Whoever may edit a camera may always view it.
                if (!inView && !inEdit)
                {
                    return Deny(AccessReason.OutsideViewScope);
                }

                return Allow(
                    role == Role.Admin ? AccessReason.Admin
                    : inView ? AccessReason.InViewScope
                    : AccessReason.InEditScope);

            default:
                return Deny(AccessReason.UnknownAction);
        }
    }

    /// <summary>
    /// Decides whether <paramref name="who"/> may use <paramref name="feature"/> at <paramref name="needed"/> or above (permissions
    /// layer 1). An admin manages every feature. A token acts with its owner's level, and when its role is below its owner's, no higher
    /// than that role's default (as <see cref="Decide"/> holds its permissions to its role's), so a viewer token never changes anything
    /// an owner's view-only preset could not. A token's camera scope does not narrow a feature: a feature is not one camera's.
    /// </summary>
    public static AccessDecision DecideFeature(Principal? who, UserFeature feature, FeatureLevel needed)
    {
        ArgumentNullException.ThrowIfNull(feature);
        if (who?.User is not User owner)
        {
            return Deny(AccessReason.NoPrincipal);
        }

        if (!Enum.IsDefined(needed))
        {
            return Deny(AccessReason.UnknownAction);
        }

        FeatureLevel level = FeatureRules.LevelOf(owner, feature);
        Role role = owner.Role;
        if (who.Token is ApiToken token)
        {
            if (token.OwnerId is null || owner.Id is null || !string.Equals(token.OwnerId, owner.Id, StringComparison.Ordinal))
            {
                return Deny(AccessReason.TokenOwnerMismatch);
            }

            if (Rank(token.Role) < 0)
            {
                return Deny(AccessReason.RoleTooLow);
            }

            if (Rank(token.Role) < Rank(owner.Role))
            {
                role = token.Role;
                FeatureLevel cap = FeatureRules.DefaultFor(feature, token.Role, PermissionRules.DefaultFor(token.Role));
                if (cap < level)
                {
                    if (cap < needed && level >= needed)
                    {
                        return Deny(AccessReason.TokenTooNarrow);
                    }

                    level = cap;
                }
            }
        }

        if (level < needed)
        {
            return Deny(AccessReason.FeatureLevelTooLow);
        }

        return Allow(role == Role.Admin ? AccessReason.Admin : AccessReason.RoleAllows);
    }

    /// <summary>True when the scope can reach at least one camera: anything but a "none except" list with nothing in it.</summary>
    private static bool HasCamera(CameraScope? scope) =>
        scope is not null && (scope.Kind == ScopeKind.AllExcept || scope.Cameras.Count > 0);

    private static int Rank(Role role) => role switch
    {
        Role.Viewer => 0,
        Role.Editor => 1,
        Role.Admin => 2,
        _ => -1,
    };

    private static AccessDecision Allow(AccessReason reason) => new(true, reason);

    private static AccessDecision Deny(AccessReason reason) => new(false, reason);
}

/// <summary>
/// What happens to scopes when the set of cameras changes. Each function returns the
/// updated record and leaves its argument alone; the caller applies it to every user
/// and token and stores the results.
/// </summary>
public static class ScopeRules
{
    /// <summary>
    /// A camera was added. The id first leaves both of the user's lists: an id left
    /// behind by a delete that was missed must not hand the new camera to whoever could
    /// see the old one. After that "all except" scopes take the camera in and "none
    /// except" scopes leave it out. Then the one grant: an editor who added the camera
    /// gets it in their edit scope, and with that may view it. An admin who adds a
    /// camera changes no scope. Apply this to every user, and
    /// <see cref="CameraAdded(ApiToken, string)"/> to every token.
    ///
    /// Spec choice: the camera joins the editor's scope, not the scope of a token the
    /// editor may have used to add it; a token limited to a list stays limited to it.
    /// </summary>
    /// <exception cref="ArgumentException">The id is not canonical.</exception>
    public static User CameraAdded(User user, string cameraId, string? addedByUserId)
    {
        ArgumentNullException.ThrowIfNull(user);
        RequireCanonical(cameraId);

        User clean = CameraDeleted(user, cameraId);
        bool addedIt = clean.Role == Role.Editor
            && addedByUserId is not null
            && string.Equals(clean.Id, addedByUserId, StringComparison.Ordinal);
        return addedIt
            ? clean with { EditScope = (clean.EditScope ?? CameraScope.None).Including(cameraId) }
            : clean;
    }

    /// <summary>
    /// A camera was added: its id leaves the token's list, so a stale entry cannot let
    /// the token reach the new camera. A token limited to a list stays outside it.
    /// </summary>
    /// <exception cref="ArgumentException">The id is not canonical.</exception>
    public static ApiToken CameraAdded(ApiToken token, string cameraId)
    {
        ArgumentNullException.ThrowIfNull(token);
        RequireCanonical(cameraId);

        return CameraDeleted(token, cameraId);
    }

    /// <summary>
    /// A camera was deleted: its id leaves both of the user's lists, so a later camera
    /// that reuses the id is treated like any new camera.
    /// </summary>
    public static User CameraDeleted(User user, string cameraId)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(cameraId);

        return user with
        {
            ViewScope = user.ViewScope?.Forgetting(cameraId)!,
            EditScope = user.EditScope?.Forgetting(cameraId)!,
        };
    }

    /// <summary>A camera was deleted: its id leaves the token's list.</summary>
    public static ApiToken CameraDeleted(ApiToken token, string cameraId)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(cameraId);

        return token with { Scope = token.Scope?.Forgetting(cameraId) };
    }

    private static void RequireCanonical(string? cameraId)
    {
        if (!CameraIds.IsCanonical(cameraId))
        {
            throw new ArgumentException($"'{cameraId}' is not a canonical camera id.", nameof(cameraId));
        }
    }
}
