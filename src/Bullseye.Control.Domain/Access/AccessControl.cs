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
    /// Reach the cases at all: needs Playback. What the user may do with them is the <see cref="FeatureRules.Cases"/> feature's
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

    /// <summary>See which mode is on: every signed-in user, like <see cref="UseApp"/>. An action of its own because a token may be given it, and never the whole app.</summary>
    SeeMode,

    /// <summary>Send an event about a camera: an added module's alone, with its right. No person may and no token may, an admin included.</summary>
    SendEvents,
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

    /// <summary>Denied: the camera is outside the view scope, or outside the token's or the module's own cameras.</summary>
    OutsideViewScope,

    /// <summary>Denied: the camera is outside the edit scope.</summary>
    OutsideEditScope,

    /// <summary>Denied: the action concerns a camera and none was named.</summary>
    CameraRequired,

    /// <summary>Denied: the token does not belong to the user it was presented with.</summary>
    TokenOwnerMismatch,

    /// <summary>Denied: the owner may do this, but no token may, or the token's set of rights is not closed. A module's refusals use it alike.</summary>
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

    /// <summary>Denied: a token or a module may do this, but this one was not given the right.</summary>
    TokenRightMissing,

    /// <summary>Denied: only an added module may do this, no person and no token.</summary>
    ModuleOnly,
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
/// <item>A token has rights, not a role. It does what its rights name and its owner may do
/// now, whoever the owner is: an admin's token changes no camera, user or setting.</item>
/// <item>A token's list of cameras limits every camera action, an admin's token included.
/// It does not touch what concerns no camera.</item>
/// <item>An added module is judged by its own rights and cameras alone, before anything looks at a
/// user: it acts for nobody, and it is never an admin.</item>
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
            or AccessAction.MovePtz
            or AccessAction.SendEvents;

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
        if (who?.Module is { } module)
        {
            return EvaluateModule(module, action, cameraId);
        }

        if (who?.User is not User owner)
        {
            return Deny(AccessReason.NoPrincipal);
        }

        return HoldToToken(
            owner,
            who.Token,
            Evaluate(owner, action, cameraId),
            TokenRightRules.NeededFor(action),
            ConcernsCamera(action) ? cameraId : null);
    }

    /// <summary>
    /// What is left of the owner's decision when a token asks. Every decision passes here, so a token is judged in one place. The
    /// owner's own refusal comes back unchanged; <paramref name="needed"/> is None for what no token may do.
    /// </summary>
    private static AccessDecision HoldToToken(User owner, ApiToken? token, AccessDecision asOwner, TokenRights needed, string? cameraId)
    {
        if (token is null)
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

        return HoldToRights(token.Rights, TokenRightRules.IsClosed(token.Rights), token.Scope, needed, cameraId, asOwner);
    }

    /// <summary>
    /// <paramref name="granted"/> when the rights and the list of cameras let it through, for a token and a module alike.
    /// <paramref name="needed"/> is None for what no right opens, <paramref name="cameraId"/> is null for what concerns no camera.
    /// </summary>
    private static AccessDecision HoldToRights(
        TokenRights held,
        bool closed,
        CameraScope? scope,
        TokenRights needed,
        string? cameraId,
        AccessDecision granted)
    {
        // None is asked about first: every set of flags "has" it, so the check for the right would let it through.
        if (needed == TokenRights.None || !closed)
        {
            return Deny(AccessReason.TokenTooNarrow);
        }

        if (!held.HasFlag(needed))
        {
            return Deny(AccessReason.TokenRightMissing);
        }

        return cameraId is null || scope is null || scope.Contains(cameraId)
            ? granted
            : Deny(AccessReason.OutsideViewScope);
    }

    /// <summary>The decision for an added module, by its own rights and cameras.</summary>
    private static AccessDecision EvaluateModule(ModuleActor module, AccessAction action, string? cameraId)
    {
        if (!Enum.IsDefined(action))
        {
            return Deny(AccessReason.UnknownAction);
        }

        return ConcernsCamera(action)
            ? HoldModuleOnCamera(module, ModuleRightRules.NeededFor(action), cameraId)
            : HoldModule(module, ModuleRightRules.NeededFor(action), cameraId: null, AccessReason.RoleAllows);
    }

    /// <summary>What a module may do about one camera: a missing or malformed id is a mistake in the request, whatever its rights.</summary>
    private static AccessDecision HoldModuleOnCamera(ModuleActor module, TokenRights needed, string? cameraId) =>
        CameraFault(cameraId) is { } fault ? Deny(fault) : HoldModule(module, needed, cameraId, AccessReason.InViewScope);

    private static AccessDecision HoldModule(ModuleActor module, TokenRights needed, string? cameraId, AccessReason granted) =>
        HoldToRights(module.Rights, ModuleRightRules.IsClosed(module.Rights), module.Scope, needed, cameraId, Allow(granted));

    /// <summary>What is wrong with the camera id of a request about a camera, or null when it is well formed.</summary>
    private static AccessReason? CameraFault(string? cameraId) =>
        string.IsNullOrEmpty(cameraId) ? AccessReason.CameraRequired
        : !CameraIds.IsCanonical(cameraId) ? AccessReason.InvalidCameraId
        : null;

    /// <summary>The decision for the user themselves, by their role, permissions and scopes.</summary>
    private static AccessDecision Evaluate(User owner, AccessAction action, string? cameraId)
    {
        if (owner.IsNobody)
        {
            return Deny(AccessReason.NoPrincipal);
        }

        Role role = owner.Role;
        if (!Enum.IsDefined(role))
        {
            return Deny(AccessReason.RoleTooLow);
        }

        // The permissions come first: an admin holds them all, anyone else needs the
        // action's permission and its whole parent chain, so a set that is not closed never
        // grants more than its closed part.
        Permissions needed = Needed(action);
        Permissions held = role == Role.Admin ? Permissions.All : owner.Permissions;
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
                    // Playback on at least one camera: the user's view scope (or, for an
                    // editor, edit scope) must hold one.
                    bool reaches = role == Role.Admin
                        || HasCamera(owner.ViewScope)
                        || (role == Role.Editor && HasCamera(owner.EditScope));
                    if (!reaches)
                    {
                        return Deny(AccessReason.OutsideViewScope);
                    }

                    return Allow(role == Role.Admin ? AccessReason.Admin : AccessReason.RoleAllows);

                case AccessAction.UseApp:
                case AccessAction.SeeMode:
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

        if (CameraFault(cameraId) is { } fault)
        {
            return Deny(fault);
        }

        // The camera is well formed; now what the user may do at all.
        if (!permitted)
        {
            return Deny(AccessReason.PermissionMissing);
        }

        // What the role and scopes give on this camera.
        bool inView = role == Role.Admin || (owner.ViewScope?.Contains(cameraId) ?? false);
        bool inEdit = role == Role.Admin || (role == Role.Editor && (owner.EditScope?.Contains(cameraId) ?? false));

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
                // No longer admin-only. It needs RemoveDevice (checked above) and the camera in the edit scope.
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

            case AccessAction.SendEvents:
                return Deny(AccessReason.ModuleOnly);

            default:
                return Deny(AccessReason.UnknownAction);
        }
    }

    /// <summary>
    /// Decides whether <paramref name="who"/> may use <paramref name="feature"/> at <paramref name="needed"/> or above (permissions
    /// layer 1). An admin manages every feature. A token looks at a feature only with <see cref="TokenRights.Names"/>, no further than
    /// its owner may, and never changes one. A token's camera scope does not narrow a feature: a feature is not one camera's. For a
    /// name seen on a camera ask <see cref="DecideName"/>. A module looks with the same right, and never changes one either.
    /// </summary>
    public static AccessDecision DecideFeature(Principal? who, UserFeature feature, FeatureLevel needed)
    {
        ArgumentNullException.ThrowIfNull(feature);
        TokenRights right = needed <= FeatureLevel.View ? TokenRights.Names : TokenRights.None;
        if (who?.Module is { } module)
        {
            return Enum.IsDefined(needed)
                ? HoldModule(module, right, cameraId: null, AccessReason.RoleAllows)
                : Deny(AccessReason.UnknownAction);
        }

        if (who?.User is not User owner)
        {
            return Deny(AccessReason.NoPrincipal);
        }

        return HoldToToken(owner, who.Token, EvaluateFeature(owner, feature, needed), right, cameraId: null);
    }

    /// <summary>
    /// Decides whether <paramref name="who"/> may be told a name that <paramref name="feature"/> gives. It needs the recordings of the
    /// camera the name was seen on, and the feature at View. A token needs <see cref="TokenRights.Names"/> and the camera in its list;
    /// the recordings are asked of its owner only, so a token can be told names and be shown no picture.
    /// A module needs the same right and the camera in its own list, and has no level of a feature to ask about.
    /// </summary>
    /// <param name="who">Who is asking.</param>
    /// <param name="feature">The feature the name belongs to.</param>
    /// <param name="cameraId">
    /// The camera the name was seen on. A missing one is refused like any camera action without a camera, so a caller who has none to
    /// give is told no name.
    /// </param>
    public static AccessDecision DecideName(Principal? who, UserFeature feature, string cameraId)
    {
        ArgumentNullException.ThrowIfNull(feature);
        if (who?.Module is { } module)
        {
            return HoldModuleOnCamera(module, TokenRights.Names, cameraId);
        }

        if (who?.User is not User owner)
        {
            return Deny(AccessReason.NoPrincipal);
        }

        // The camera first: a missing or malformed one is a mistake in the request, whatever the user may do.
        AccessDecision asOwner = Evaluate(owner, AccessAction.ViewRecordings, cameraId);
        if (asOwner.Allowed)
        {
            asOwner = EvaluateFeature(owner, feature, FeatureLevel.View);
        }

        return HoldToToken(owner, who.Token, asOwner, TokenRights.Names, cameraId);
    }

    /// <summary>The decision on a feature for the user themselves, by their level of it.</summary>
    private static AccessDecision EvaluateFeature(User owner, UserFeature feature, FeatureLevel needed)
    {
        if (owner.IsNobody)
        {
            return Deny(AccessReason.NoPrincipal);
        }

        if (!Enum.IsDefined(needed))
        {
            return Deny(AccessReason.UnknownAction);
        }

        if (FeatureRules.LevelOf(owner, feature) < needed)
        {
            return Deny(AccessReason.FeatureLevelTooLow);
        }

        return Allow(owner.Role == Role.Admin ? AccessReason.Admin : AccessReason.RoleAllows);
    }

    /// <summary>True when the scope can reach at least one camera: anything but a "none except" list with nothing in it.</summary>
    private static bool HasCamera(CameraScope? scope) =>
        scope is not null && (scope.Kind == ScopeKind.AllExcept || scope.Cameras.Count > 0);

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
