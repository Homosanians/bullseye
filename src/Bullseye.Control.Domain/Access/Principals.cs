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
    // Record equality compares this backing field, so two users with the same effective
    // permissions, one explicit and one by default, are not equal. That is intended:
    // equality is used in tests only.
    private readonly Permissions? _permissions;

    /// <summary>What the user may do. When nobody sets it, it follows the role (the original rights).</summary>
    public Permissions Permissions
    {
        get => _permissions ?? PermissionRules.DefaultFor(Role);
        init => _permissions = value;
    }

    /// <summary>
    /// The feature levels chosen for the user, by feature id (permissions layer 1). A feature not in it follows the user's preset
    /// (<see cref="FeatureRules.DefaultFor"/>); an admin manages every feature whatever it says. Read it through
    /// <see cref="FeatureRules.LevelOf"/>.
    /// </summary>
    public FeatureLevelDictionary Features { get; init; } = FeatureLevelDictionary.None;

    public static User Admin(string id) => new(id, Role.Admin, CameraScope.All, CameraScope.All);

    public static User Editor(string id, CameraScope viewScope, CameraScope editScope) =>
        new(id, Role.Editor, viewScope, editScope);

    public static User Viewer(string id, CameraScope viewScope) => new(id, Role.Viewer, viewScope, CameraScope.None);
}

/// <summary>
/// An API token. It acts as the user who owns it, with a role of its own and
/// optionally a camera scope. Neither can widen anything, because both are applied on
/// top of the owner's access as it is when a decision is made.
/// </summary>
/// <param name="Id">The token's id.</param>
/// <param name="OwnerId">The id of the user who owns it.</param>
/// <param name="Role">
/// The role the token was made with. Every token states one; there is no "same as the
/// owner". The token acts with the lower of this role and its owner's current role, so
/// only a token made as <see cref="Access.Role.Admin"/> can ever do what only admins may.
/// </param>
/// <param name="Scope">
/// The cameras the token may touch, for viewing and editing alike, or null for all the
/// owner may. It can only narrow.
/// </param>
public sealed record ApiToken(string Id, string OwnerId, Role Role, CameraScope? Scope = null)
{
    /// <summary>
    /// Makes a token the way the "new token" form does: viewer unless a higher role is
    /// chosen on purpose.
    /// </summary>
    public static ApiToken Create(string id, string ownerId, Role role = Role.Viewer, CameraScope? scope = null) =>
        new(id, ownerId, role, scope);
}

/// <summary>Who is asking: a user, or a token together with the user who owns it.</summary>
public sealed record Principal(User User, ApiToken? Token = null);
