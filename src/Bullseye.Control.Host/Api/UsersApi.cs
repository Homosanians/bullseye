using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// The users of the box: made, changed, disabled and deleted by admins (action <see cref="AccessAction.ManageUsers"/>
/// on every route). A user made without a password is invited and gets a link that holds a one-time token in its
/// fragment (<c>#/invite/…</c>), so no server or proxy ever logs it. The token is in the creation answer once and
/// nowhere else: not in a log line, not in the database (only its SHA-256 is), not in any later answer.
/// <para>
/// A user is made of a level (full, viewOnly, liveOnly or custom), the permissions (for custom: the set sent, which must
/// keep the nesting; for the others: the preset) and two camera scopes. The scopes are checked against the cameras that
/// exist. No message repeats a submitted value.
/// </para>
/// <para>
/// Permissions layer 1: a user has a level of each feature (<c>GET users/features</c> lists them: the core's cases,
/// and each module's manifest's <c>userAccess</c>). <c>features</c> on a create or change sets levels by feature id, and null clears one
/// back to the preset's default; a user's answer gives every feature's level as it is in effect. An admin manages every feature.
/// </para>
/// </summary>
public static class UsersApi
{
    /// <summary>The largest body a users route reads. A scope names cameras, each at most 64 characters.</summary>
    public const int MaxBodyBytes = 64 * 1024;

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        RouteGroupBuilder users = api.MapGroup(string.Empty).WithTags("Users");

        users.MapGet("users", (HttpContext context, AccountStore accounts) =>
        {
            string you = context.SignedInUser()!.Id;
            IReadOnlyList<UserFeature> features = context.RequestServices.GetRequiredService<ModuleRegistry>().Features;
            return Results.Ok(new ListModel<UserSummaryModel>([.. accounts.ListUsers().Select(user => UserSummaryModel.Of(user, you, features))]));
        })
        .RequireAccess(AccessAction.ManageUsers)
        .WithName("ListUsers")
        .Produces<ListModel<UserSummaryModel>>();

        users.MapGet("users/features", (ModuleRegistry registry) =>
            Results.Ok(new ListModel<UserFeatureModel>([.. registry.Features.Select(feature => UserFeatureModel.Of(feature, registry))])))
        .RequireAccess(AccessAction.ManageUsers)
        .WithName("ListUserFeatures")
        .Produces<ListModel<UserFeatureModel>>();

        users.MapPost("users", CreateAsync)
            .RequireAccess(AccessAction.ManageUsers)
            .WithName("CreateUser")
            .TakesJson<NewUserRequest>()
            .Produces<UserCreatedModel>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        users.MapPatch("users/{userId}", UpdateAsync)
            .RequireAccess(AccessAction.ManageUsers)
            .WithName("UpdateUser")
            .TakesJson<UpdateUserRequest>()
            .Produces<UserSummaryModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        users.MapDelete("users/{userId}", Delete)
            .RequireAccess(AccessAction.ManageUsers)
            .WithName("DeleteUser")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        users.MapPost("users/{userId}/invite", IssueInvite)
            .RequireAccess(AccessAction.ManageUsers)
            .WithName("InviteUser")
            .Produces<InviteModel>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        users.MapPut("users/{userId}/password", SetPasswordAsync)
            .RequireAccess(AccessAction.ManageUsers)
            .WithName("SetUserPassword")
            .TakesJson<SetPasswordRequest>()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static async Task<IResult> CreateAsync(HttpContext context, AccountStore accounts, CameraStore cameras, SettingsStore settings, IMailSender mail, ModuleRegistry registry, ILoggerFactory loggers)
    {
        JsonBody.Read<NewUserRequest> body = await JsonBody.ReadAsync<NewUserRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        NewUserRequest request = body.Value!;
        var errors = new List<FieldError>();
        if (AccountRules.CheckName(request.Name) is { } nameProblem)
        {
            errors.Add(new FieldError("name", nameProblem.Message));
        }

        if (AccountRules.CheckEmail(request.Email) is { } emailProblem)
        {
            errors.Add(new FieldError("email", emailProblem.Message));
        }

        AccessLevel level = AccessLevel.Custom;
        Permissions permissions = Permissions.None;
        if (!UserWire.TryLevel(request.Level, out level))
        {
            errors.Add(new FieldError("level", "Choose full, view only, live only or custom."));
        }
        else
        {
            ReadPermissions(level, request.Permissions, fallback: null, errors, out permissions);
        }

        // A deleted camera's id stays in scopes while its footage is kept (it is still watched by it), so a scope may name it.
        var known = cameras.TakenIds().ToHashSet(StringComparer.Ordinal);
        CameraScope view = CameraScope.All;
        CameraScope edit = CameraScope.None;
        if (level != AccessLevel.Full)
        {
            if (request.ViewScope is null)
            {
                errors.Add(new FieldError("viewScope", "Choose the cameras this user may see."));
            }
            else if (ReadScope(request.ViewScope, "viewScope", known, errors) is { } readView)
            {
                view = readView;
            }

            if (permissions.HasFlag(Permissions.EditDeviceSettings) && request.EditScope is not null
                && ReadScope(request.EditScope, "editScope", known, errors) is { } readEdit)
            {
                edit = readEdit;
            }
        }

        if (request.Password is not null && AccountRules.CheckPassword(request.Password, request.Name) is { } passwordProblem)
        {
            errors.Add(new FieldError("password", passwordProblem.Message));
        }

        Dictionary<string, FeatureLevel?> features = ReadFeatures(request.Features, registry, errors);
        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        Role role = PermissionRules.RoleFor(level, permissions);
        UserRecord created;
        try
        {
            created = accounts.CreateUser(new NewUser(request.Name!, request.Email, role, permissions, view, edit, request.Password)
            {
                // An admin manages every feature: nothing is kept for one.
                Features = role == Role.Admin ? null : features.Where(entry => entry.Value is not null).ToDictionary(entry => entry.Key, entry => entry.Value!.Value, StringComparer.Ordinal),
            });
        }
        catch (AccountConflictException conflict)
        {
            return Taken(conflict);
        }
        catch (ArgumentException)
        {
            // The rules above refuse everything the store refuses; this is only a second line.
            return Problems.Invalid(new FieldError("name", "This user cannot be made as asked."));
        }

        InviteModel? invite = null;
        if (request.Password is null)
        {
            invite = await NewInviteAsync(context, accounts, settings, mail, created, loggers).ConfigureAwait(false);
        }

        UserRecord admin = context.SignedInUser()!;
        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        string levelText = UserWire.LevelText(created.Level);
        string statusText = created.Status.ToString();
        ControlLog.UserCreated(logger, admin.Name, created.Id, levelText, statusText);
        context.Record(context.Audit(AuditActions.UserCreated, $"{admin.Name} created {created.Name} ({levelText}{(invite is null ? string.Empty : ", invited")}).", target: created.Name));
        return Results.Created($"/api/v1/users/{created.Id}", new UserCreatedModel(UserSummaryModel.Of(created, admin.Id, registry.Features), invite));
    }

    private static async Task<IResult> UpdateAsync(string userId, HttpContext context, AccountStore accounts, CameraStore cameras, ModuleRegistry registry, ILoggerFactory loggers)
    {
        JsonBody.Read<UpdateUserRequest> body = await JsonBody.ReadAsync<UpdateUserRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        if (accounts.FindUser(userId) is not { } before)
        {
            return Problems.Missing("The user");
        }

        UpdateUserRequest request = body.Value!;
        var errors = new List<FieldError>();
        if (request.Name is not null && AccountRules.CheckName(request.Name) is { } nameProblem)
        {
            errors.Add(new FieldError("name", nameProblem.Message));
        }

        string? email = null;
        bool clearEmail = false;
        switch (request.Email.ValueKind)
        {
            case JsonValueKind.Undefined:
                break;
            case JsonValueKind.Null:
                clearEmail = true;
                break;
            case JsonValueKind.String:
                email = request.Email.GetString();
                if (string.IsNullOrWhiteSpace(email))
                {
                    clearEmail = true;
                    email = null;
                }
                else if (AccountRules.CheckEmail(email) is { } emailProblem)
                {
                    errors.Add(new FieldError("email", emailProblem.Message));
                }

                break;
            default:
                errors.Add(new FieldError("email", "Give an e-mail address as text, or null to remove it."));
                break;
        }

        // The level the user will have, and the permissions with it; unchanged unless the request says.
        AccessLevel level = before.Level;
        Role? role = null;
        Permissions? permissions = null;
        if (request.Level is not null || request.Permissions is not null)
        {
            if (request.Level is not null && !UserWire.TryLevel(request.Level, out level))
            {
                errors.Add(new FieldError("level", "Choose full, view only, live only or custom."));
            }
            else
            {
                ReadPermissions(level, request.Permissions, before.Permissions, errors, out Permissions set);
                permissions = set;
                role = PermissionRules.RoleFor(level, set);
            }
        }

        Role finalRole = role ?? before.Role;
        // A deleted camera's id stays in scopes while its footage is kept (it is still watched by it), so a scope may name it.
        var known = cameras.TakenIds().ToHashSet(StringComparer.Ordinal);
        CameraScope? view = null;
        CameraScope? edit = null;
        if (finalRole == Role.Admin)
        {
            // An admin has no scopes; one made an admin by this change starts with the plain pair.
            if (before.Role != Role.Admin)
            {
                view = CameraScope.All;
                edit = CameraScope.None;
            }
        }
        else
        {
            if (request.ViewScope is not null)
            {
                view = ReadScope(request.ViewScope, "viewScope", known, errors);
            }
            else if (before.Role == Role.Admin)
            {
                errors.Add(new FieldError("viewScope", "Choose the cameras this user may see."));
            }

            if (request.EditScope is not null)
            {
                Permissions held = permissions ?? before.Permissions;
                if (held.HasFlag(Permissions.EditDeviceSettings))
                {
                    edit = ReadScope(request.EditScope, "editScope", known, errors);
                }
            }
            else if (before.Role == Role.Admin)
            {
                edit = CameraScope.None;
            }
        }

        Dictionary<string, FeatureLevel?> features = ReadFeatures(request.Features, registry, errors);
        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        UserRecord updated;
        IReadOnlyList<AccessToken> revokedTokens;
        try
        {
            updated = accounts.UpdateUser(
                userId,
                new UserChange(request.Name, email, clearEmail, role, permissions, view, edit, request.Disabled, features.Count == 0 ? null : features),
                out revokedTokens);
        }
        catch (AccountConflictException conflict)
        {
            return Taken(conflict);
        }
        catch (LastAdminException)
        {
            return LastAdmin();
        }
        catch (KeyNotFoundException)
        {
            return Problems.Missing("The user");
        }
        catch (ArgumentException)
        {
            return Problems.Invalid(new FieldError("name", "This user cannot be changed as asked."));
        }

        bool featuresChanged = registry.Features.Any(feature => updated.LevelOf(feature) != before.LevelOf(feature));
        bool sessionsEnded = updated.Role != before.Role
            || featuresChanged
            || updated.Permissions != before.Permissions
            || !updated.ViewScope.Equals(before.ViewScope)
            || !updated.EditScope.Equals(before.EditScope)
            || updated.Status != before.Status;
        UserRecord admin = context.SignedInUser()!;
        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        ControlLog.UserChanged(logger, admin.Name, userId, sessionsEnded);

        // Which fields changed, never what they changed to.
        List<string> fields = [];
        if (!string.Equals(updated.Name, before.Name, StringComparison.Ordinal))
        {
            fields.Add("name");
        }

        if (!string.Equals(updated.Email, before.Email, StringComparison.Ordinal))
        {
            fields.Add("email");
        }

        if (updated.Level != before.Level)
        {
            fields.Add("level");
        }

        if (updated.Permissions != before.Permissions)
        {
            fields.Add("permissions");
        }

        if (featuresChanged)
        {
            fields.Add("features");
        }

        if (!updated.ViewScope.Equals(before.ViewScope))
        {
            fields.Add("viewScope");
        }

        if (!updated.EditScope.Equals(before.EditScope))
        {
            fields.Add("editScope");
        }

        if (updated.Status != before.Status)
        {
            fields.Add("status");
        }

        string what = fields.Count == 0 ? "nothing" : string.Join(", ", fields);
        context.Record(context.Audit(AuditActions.UserChanged, $"{admin.Name} changed {updated.Name}: {what}.", target: updated.Name));

        // An admin no more: the access tokens they made were revoked in the same change. Each has its end in its own Activity, found by its id.
        foreach (AccessToken revoked in revokedTokens)
        {
            context.Record(context.Audit(AuditActions.SettingsChanged, $"{updated.Name} is no longer an admin, so the access token {revoked.Name} was revoked.", target: revoked.Id));
        }

        return Results.Ok(UserSummaryModel.Of(updated, admin.Id, registry.Features));
    }

    private static IResult Delete(string userId, HttpContext context, AccountStore accounts, ILoggerFactory loggers)
    {
        UserRecord admin = context.SignedInUser()!;

        // The last admin deleting themselves is the last-admin rule's case; any other admin deleting themselves is not allowed either.
        if (string.Equals(userId, admin.Id, StringComparison.Ordinal) && accounts.ActiveAdminCount() > 1)
        {
            return Problems.Of(StatusCodes.Status409Conflict, Problems.CannotDeleteYourself, "You cannot delete yourself", "Ask another admin to delete this account.");
        }

        string? deletedName = accounts.FindUser(userId)?.Name;
        IReadOnlyList<AccessToken> revokedTokens;
        try
        {
            if (!accounts.DeleteUser(userId, out revokedTokens))
            {
                return Problems.Missing("The user");
            }
        }
        catch (LastAdminException)
        {
            return LastAdmin();
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        ControlLog.UserDeleted(logger, admin.Name, userId);
        context.Record(context.Audit(AuditActions.UserDeleted, $"{admin.Name} deleted {deletedName ?? "a user"}.", target: deletedName));

        // The access tokens the user made went with them, in the same transaction: revoked, their rows kept for the audit.
        foreach (AccessToken revoked in revokedTokens)
        {
            context.Record(context.Audit(AuditActions.SettingsChanged, $"Deleting {deletedName ?? "a user"} revoked the access token {revoked.Name}.", target: revoked.Id));
        }

        return Results.NoContent();
    }

    private static async Task<IResult> IssueInvite(string userId, HttpContext context, AccountStore accounts, SettingsStore settings, IMailSender mail, ILoggerFactory loggers)
    {
        if (accounts.FindUser(userId) is not { } user)
        {
            return Problems.Missing("The user");
        }

        if (user.Status == UserStatus.Disabled)
        {
            return Problems.Invalid(new FieldError("status", "Enable this user before inviting them."));
        }

        InviteModel invite = await NewInviteAsync(context, accounts, settings, mail, user, loggers).ConfigureAwait(false);
        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        string adminName = context.SignedInUser()!.Name;
        ControlLog.InviteIssued(logger, adminName, userId);
        context.Record(context.Audit(AuditActions.InviteSent, $"{adminName} sent an invite to {user.Name}.", target: user.Name));
        return Results.Ok(invite);
    }

    private static async Task<IResult> SetPasswordAsync(string userId, HttpContext context, AccountStore accounts, ILoggerFactory loggers)
    {
        JsonBody.Read<SetPasswordRequest> body = await JsonBody.ReadAsync<SetPasswordRequest>(context, SessionApi.MaxCredentialsBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        if (accounts.FindUser(userId) is not { } user)
        {
            return Problems.Missing("The user");
        }

        if (AccountRules.CheckPassword(body.Value!.NewPassword, user.Name) is { } problem)
        {
            return Problems.Invalid(new FieldError("newPassword", problem.Message));
        }

        try
        {
            accounts.SetPassword(userId, body.Value.NewPassword!, mustChange: true);
        }
        catch (KeyNotFoundException)
        {
            return Problems.Missing("The user");
        }
        catch (ArgumentException)
        {
            return Problems.Invalid(new FieldError("newPassword", "This password cannot be used."));
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        string adminName = context.SignedInUser()!.Name;
        ControlLog.PasswordSetByAdmin(logger, adminName, userId);
        context.Record(context.Audit(AuditActions.PasswordChanged, $"{adminName} set a new password for {user.Name}.", target: user.Name));
        return Results.NoContent();
    }

    /// <summary>
    /// A new invite for a user, with its link. The token is in the link and nowhere else: in the answer, and in the mail when a
    /// mail server is set and the user has an address. A mail that cannot be sent leaves <c>emailed</c> false; the answer is the same.
    /// </summary>
    private static async Task<InviteModel> NewInviteAsync(HttpContext context, AccountStore accounts, SettingsStore settings, IMailSender mail, UserRecord user, ILoggerFactory loggers)
    {
        (string token, DateTimeOffset expires) = accounts.IssueInviteExpiring(user.Id);
        string link = $"{BaseAddress(context, settings)}/#/invite/{token}";
        bool emailed = false;
        string? notice = null;

        // A mailed link is built only from the address the admin set for the box, never from the Host header of this request.
        if (mail.IsConfigured && !string.IsNullOrWhiteSpace(user.Email) && settings.ResolveGlobal().Settings.PublicUrl is null)
        {
            notice = "Set the server's address in Network to send invites by e-mail.";
        }
        else if (mail.IsConfigured && !string.IsNullOrWhiteSpace(user.Email))
        {
            string admin = context.SignedInUser()!.Name;
            var message = new MailMessage(user.Email, "[Bullseye] You are invited", $"{admin} invited you to Bullseye. Choose a password here within 72 hours: {link}");
            emailed = await mail.SendAsync(message, context.RequestAborted).ConfigureAwait(false) is null;
            ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
            ControlLog.InviteMailed(logger, user.Id, emailed);
        }

        return new InviteModel(link, expires, emailed, notice);
    }

    /// <summary>The address people outside the box open it by when one is set, otherwise the one this request came to.</summary>
    private static string BaseAddress(HttpContext context, SettingsStore settings)
    {
        if (settings.ResolveGlobal().Settings.PublicUrl is { } address)
        {
            return SettingsCodec.PublicUrlText(address);
        }

        HttpRequest request = context.Request;
        return $"{request.Scheme}://{request.Host}{request.PathBase}".TrimEnd('/');
    }

    private static IResult Taken(AccountConflictException conflict) =>
        Problems.Invalid(new FieldError(
            conflict.Field,
            conflict.Field == "email" ? "This e-mail address is used by another user." : "This name is used by another user."));

    private static IResult LastAdmin() =>
        Problems.Of(StatusCodes.Status409Conflict, Problems.LastAdmin, "This is the last active admin", "Make another user an admin first.");

    /// <summary>
    /// The permissions for a level. A preset level ignores what was sent; <c>custom</c> reads the names (or, when none were
    /// sent, <paramref name="fallback"/>) and refuses an unknown name, an empty set and every missing parent.
    /// </summary>
    /// <summary>
    /// The feature levels of a request, by feature id (permissions layer 1): each a declared feature's (the core's, or a module's whether
    /// it is on or not), at <c>none</c>, <c>view</c> or <c>manage</c>; null clears the one chosen, so the feature follows the preset again.
    /// No message repeats a submitted value.
    /// </summary>
    private static Dictionary<string, FeatureLevel?> ReadFeatures(IReadOnlyDictionary<string, string?>? requested, ModuleRegistry registry, List<FieldError> errors)
    {
        var levels = new Dictionary<string, FeatureLevel?>(StringComparer.Ordinal);
        foreach ((string id, string? wire) in requested ?? new Dictionary<string, string?>())
        {
            if (registry.Feature(id) is null)
            {
                errors.Add(new FieldError("features", "One of the features is not one Bullseye offers."));
                continue;
            }

            if (wire is null)
            {
                levels[id] = null;
            }
            else if (FeatureRules.TryParse(wire, out FeatureLevel level))
            {
                levels[id] = level;
            }
            else
            {
                errors.Add(new FieldError($"features.{id}", "Choose none, view or manage."));
            }
        }

        return levels;
    }

    private static void ReadPermissions(AccessLevel level, IReadOnlyList<string>? names, Permissions? fallback, List<FieldError> errors, out Permissions set)
    {
        set = Permissions.None;
        if (level != AccessLevel.Custom)
        {
            set = PermissionRules.Preset(level);
            return;
        }

        if (names is null && fallback is null)
        {
            errors.Add(new FieldError("permissions", "Choose the permissions of a custom user."));
            return;
        }

        if (names is null)
        {
            set = fallback!.Value;
        }
        else
        {
            foreach (string name in names)
            {
                if (!PermissionRules.TryParse(name, out Permissions each))
                {
                    errors.Add(new FieldError("permissions", "One of the permissions is not one this server knows."));
                    return;
                }

                set |= each;
            }
        }

        if (set == Permissions.None)
        {
            errors.Add(new FieldError("permissions", "Choose at least one permission."));
            return;
        }

        foreach ((Permissions missing, Permissions neededBy) in PermissionRules.Gaps(set))
        {
            errors.Add(new FieldError("permissions", $"{Describe(neededBy)} needs {Describe(missing)}."));
        }
    }

    private static string Describe(Permissions permission) => permission switch
    {
        Permissions.Live => "Live",
        Permissions.Playback => "Playback",
        Permissions.PlaybackDownload => "Playback download",
        Permissions.DeleteFootage => "Delete footage",
        Permissions.EditDeviceSettings => "Edit device settings",
        Permissions.RemoveDevice => "Remove device",
        Permissions.Talk => "Talk through the camera",
        Permissions.Ptz => "Move the camera (PTZ)",
        Permissions.SwitchMode => "Switch the mode",
        _ => throw new ArgumentOutOfRangeException(nameof(permission), permission, "Not a single permission."),
    };

    /// <summary>A scope from the wire, or null (with an error) when its kind is unknown or it names a camera that does not exist.</summary>
    private static CameraScope? ReadScope(CameraScopeModel model, string field, HashSet<string> known, List<FieldError> errors)
    {
        if (model.Kind is not ("allExcept" or "noneExcept"))
        {
            errors.Add(new FieldError(field, "The kind of a scope is allExcept or noneExcept."));
            return null;
        }

        string[] cameras = [.. model.Cameras ?? []];
        if (cameras.Any(id => !known.Contains(id)))
        {
            errors.Add(new FieldError(field, "This scope names a camera that does not exist."));
            return null;
        }

        return model.Kind == "allExcept" ? CameraScope.AllExcept(cameras) : CameraScope.NoneExcept(cameras);
    }
}
