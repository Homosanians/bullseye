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
/// <item>A token's scope limits viewing and editing alike, and its role cap may lower
/// the role. An admin's token with a scope is held to that scope on camera actions.</item>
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
            or AccessAction.DeleteCamera;

    /// <summary>
    /// Decides one request. For a token, pass the owner as they are now: the token's
    /// access is its own narrowing on top of the owner's current access, so narrowing
    /// the owner narrows every token they own at the next decision.
    /// </summary>
    public static AccessDecision Decide(Principal who, AccessAction action, string? cameraId = null)
    {
        ArgumentNullException.ThrowIfNull(who);
        User owner = who.User ?? throw new ArgumentException("A principal needs a user.", nameof(who));

        AccessDecision asOwner = Evaluate(owner, owner.Role, tokenScope: null, action, cameraId);
        if (who.Token is not ApiToken token)
        {
            return asOwner;
        }

        if (!string.Equals(token.OwnerId, owner.Id, StringComparison.Ordinal))
        {
            return Deny(AccessReason.TokenOwnerMismatch);
        }

        if (!asOwner.Allowed)
        {
            return asOwner;
        }

        Role role = token.RoleCap is Role cap && Rank(cap) < Rank(owner.Role) ? cap : owner.Role;
        AccessDecision asToken = Evaluate(owner, role, token.Scope, action, cameraId);
        return asToken.Allowed ? asToken : Deny(AccessReason.TokenTooNarrow);
    }

    /// <summary>
    /// The decision for the owner's scopes, acted on with <paramref name="role"/> (the
    /// owner's own, or a token's lower one) and limited to <paramref name="tokenScope"/> when there is one.
    /// </summary>
    private static AccessDecision Evaluate(User owner, Role role, CameraScope? tokenScope, AccessAction action, string? cameraId)
    {
        if (!Enum.IsDefined(action))
        {
            return Deny(AccessReason.UnknownAction);
        }

        if (Rank(role) < 0)
        {
            return Deny(AccessReason.RoleTooLow);
        }

        if (!ConcernsCamera(action))
        {
            return action switch
            {
                _ when role == Role.Admin => Allow(AccessReason.Admin),
                AccessAction.AddCamera when role == Role.Editor => Allow(AccessReason.RoleAllows),
                AccessAction.AddCamera => Deny(AccessReason.RoleTooLow),
                _ => Deny(AccessReason.AdminOnly),
            };
        }

        if (string.IsNullOrEmpty(cameraId))
        {
            return Deny(AccessReason.CameraRequired);
        }

        // What the owner's own role and scopes give on this camera, cut down to the token's scope.
        bool ownerIsAdmin = owner.Role == Role.Admin;
        bool inToken = tokenScope is null || tokenScope.Contains(cameraId);
        bool inView = inToken && (ownerIsAdmin || (owner.ViewScope?.Contains(cameraId) ?? false));
        bool inEdit = inToken && (ownerIsAdmin || (owner.Role == Role.Editor && (owner.EditScope?.Contains(cameraId) ?? false)));

        switch (action)
        {
            case AccessAction.EditCamera:
                if (role == Role.Viewer)
                {
                    return Deny(AccessReason.RoleTooLow);
                }

                return inEdit
                    ? Allow(role == Role.Admin ? AccessReason.Admin : AccessReason.InEditScope)
                    : Deny(AccessReason.OutsideEditScope);

            case AccessAction.DeleteCamera:
                if (role != Role.Admin)
                {
                    return Deny(AccessReason.AdminOnly);
                }

                return inEdit ? Allow(AccessReason.Admin) : Deny(AccessReason.OutsideEditScope);

            default:
                // The viewing actions. Whoever may edit a camera may always view it.
                if (!inView && !inEdit)
                {
                    return Deny(AccessReason.OutsideViewScope);
                }

                return Allow(
                    role == Role.Admin ? AccessReason.Admin
                    : inView ? AccessReason.InViewScope
                    : AccessReason.InEditScope);
        }
    }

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
    /// A camera was added. "All except" scopes take it in and "none except" scopes
    /// leave it out without any change, because their lists only hold exceptions. The
    /// one change: an editor who added the camera gets it in their edit scope, and
    /// with that may view it. An admin who adds a camera changes no scope.
    ///
    /// Spec choice: the camera joins the editor's scope, not the scope of a token the
    /// editor may have used to add it; a token limited to a list stays limited to it.
    /// </summary>
    public static User CameraAdded(User user, string cameraId, string addedByUserId)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(cameraId);

        bool addedIt = user.Role == Role.Editor && string.Equals(user.Id, addedByUserId, StringComparison.Ordinal);
        return addedIt
            ? user with { EditScope = (user.EditScope ?? CameraScope.None).Including(cameraId) }
            : user;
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
}
