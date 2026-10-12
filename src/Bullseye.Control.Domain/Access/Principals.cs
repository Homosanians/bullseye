namespace Bullseye.Control.Domain.Access;

/// <summary>What a user may do, in rising order. Scopes say to which cameras.</summary>
public enum Role
{
    Viewer,
    Editor,
    Admin,
}

/// <summary>
/// A user. A viewer uses only <paramref name="ViewScope"/>. An editor uses both
/// scopes and may always view what they may edit, whatever the view scope says. An
/// admin has no scopes: both are ignored.
/// </summary>
public sealed record User(string Id, Role Role, CameraScope ViewScope, CameraScope EditScope)
{
    public static User Admin(string id) => new(id, Role.Admin, CameraScope.All, CameraScope.All);

    public static User Editor(string id, CameraScope viewScope, CameraScope editScope) =>
        new(id, Role.Editor, viewScope, editScope);

    public static User Viewer(string id, CameraScope viewScope) => new(id, Role.Viewer, viewScope, CameraScope.None);
}

/// <summary>
/// An API token. It acts as the user who owns it, optionally narrowed: a role cap
/// lowers the role, and a scope limits the cameras for viewing and editing alike.
/// Neither can widen anything, because both are applied on top of the owner's
/// access as it is when a decision is made.
/// </summary>
/// <param name="RoleCap">The highest role the token acts with, or null for the owner's role.</param>
/// <param name="Scope">The cameras the token may touch, or null for all the owner may.</param>
public sealed record ApiToken(string Id, string OwnerId, Role? RoleCap = null, CameraScope? Scope = null);

/// <summary>Who is asking: a user, or a token together with the user who owns it.</summary>
public sealed record Principal(User User, ApiToken? Token = null);
