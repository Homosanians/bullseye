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

    /// <summary>
    /// True for the stand-in of a caller who is no person (<see cref="Nobody"/>). Access control refuses it everything, whatever its role,
    /// permissions and scopes say. It is not an account that was switched off: no account is ever this.
    /// </summary>
    public bool IsNobody { get; private init; }

    public static User Admin(string id) => new(id, Role.Admin, CameraScope.All, CameraScope.All);

    public static User Editor(string id, CameraScope viewScope, CameraScope editScope) =>
        new(id, Role.Editor, viewScope, editScope);

    public static User Viewer(string id, CameraScope viewScope) => new(id, Role.Viewer, viewScope, CameraScope.None);

    /// <summary>The user of a request no person makes, so that code which looks only at the user finds someone who may do nothing.</summary>
    public static User Nobody(string id) => Viewer(id, CameraScope.None) with { Permissions = Permissions.None, IsNobody = true };
}

/// <summary>
/// An API token. It acts for the user who owns it, with rights of its own and
/// optionally a list of cameras. Neither can widen anything, because both are applied on
/// top of the owner's access as it is when a decision is made.
/// </summary>
/// <param name="Id">The token's id.</param>
/// <param name="OwnerId">The id of the user who owns it.</param>
/// <param name="Rights">
/// What the token was made for. It has no role: an admin's token does no more than its
/// rights name. A set that is not closed (<see cref="TokenRightRules.IsClosed"/>) allows nothing.
/// </param>
/// <param name="Scope">
/// The cameras the token may read, or null for all the owner may. It can only narrow.
/// </param>
public sealed record ApiToken(string Id, string OwnerId, TokenRights Rights, CameraScope? Scope = null);

/// <summary>
/// An added module. It is an actor of its own: it acts for no user, has no role and is never an admin. Its rights and cameras are the whole
/// of what it may do.
/// </summary>
/// <param name="Source">The source its events carry, which names this module and no other.</param>
/// <param name="Rights">What it was allowed. A set that is not closed (<see cref="ModuleRightRules.IsClosed"/>) allows nothing.</param>
/// <param name="Scope">The cameras it has, or null for every camera, those added later too.</param>
public sealed record ModuleActor(string Source, TokenRights Rights, CameraScope? Scope);

/// <summary>Who is asking: a user, a token together with the user who owns it, or a module, which then decides alone.</summary>
public sealed record Principal(User User, ApiToken? Token = null, ModuleActor? Module = null)
{
    /// <summary>
    /// True for a signed-in person: no token, no module, no stand-in. Ask this, never for a missing token alone, where something is a
    /// person's own or is for people only.
    /// </summary>
    public bool IsPerson => User is { IsNobody: false } && Token is null && Module is null;

    /// <summary>A module asking. Its user is <see cref="User.Nobody"/>, so code that forgets the module is refused.</summary>
    public static Principal Of(ModuleActor module)
    {
        ArgumentNullException.ThrowIfNull(module);
        return new Principal(User.Nobody(module.Source), Module: module);
    }
}
