using System.Net.Mail;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// The mail server as the API gives it. <paramref name="Configured"/> is false (and the rest the defaults) when none is set.
/// There is no password here, ever: <paramref name="PasswordSet"/> says whether one is stored.
/// </summary>
/// <param name="Security"><c>starttls</c> or <c>tls</c>.</param>
public sealed record MailServerModel(bool Configured, string Host, int Port, string Security, string UserName, bool PasswordSet, string FromAddress);

/// <summary>The body of <c>PUT notifications/mail</c>. A <paramref name="Password"/> that is absent or null keeps the stored one, and <c>""</c> clears it.</summary>
public sealed record MailServerRequest(string? Host, int? Port, string? Security, string? UserName, string? Password, string? FromAddress);

/// <summary>
/// The box's mail server (Task 16): read, set and removed by admins only (<see cref="AccessAction.ChangeSystemSettings"/>), each
/// change in the audit. The host and port are checked here and again at every connect: an admin names where the box connects.
/// </summary>
public static class MailApi
{
    public const int MaxBodyBytes = 16 * 1024;
    public const int MaxUserNameLength = 254;
    public const int MaxPasswordLength = 512;

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        RouteGroupBuilder group = api.MapGroup(string.Empty).WithTags("Notifications");

        group.MapGet("notifications/mail", (MailServerStore store) => Results.Ok(Describe(store.Read())))
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .WithName("GetMailServer")
            .Produces<MailServerModel>();

        group.MapPut("notifications/mail", SaveAsync)
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .WithName("SaveMailServer")
            .TakesJson<MailServerRequest>()
            .Produces<MailServerModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapDelete("notifications/mail", Delete)
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .WithName("DeleteMailServer")
            .Produces(StatusCodes.Status204NoContent);
    }

    public static MailServerModel Describe(MailServerSettings? settings) => settings is null
        ? new MailServerModel(false, string.Empty, 587, "starttls", string.Empty, false, string.Empty)
        : new MailServerModel(true, settings.Host, settings.Port, settings.Security == MailSecurity.Tls ? "tls" : "starttls", settings.UserName, settings.PasswordSet, settings.FromAddress);

    private static async Task<IResult> SaveAsync(HttpContext context, MailServerStore store, MailTargets targets, MailFailureAlerts alerts, ILoggerFactory loggers)
    {
        JsonBody.Read<MailServerRequest> body = await JsonBody.ReadAsync<MailServerRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        MailServerRequest request = body.Value!;
        var errors = new List<FieldError>();
        string host = request.Host ?? string.Empty;
        if (host.Length is 0 or > MailTargets.MaxHostLength)
        {
            errors.Add(new FieldError("host", "Give the host name of the mail server, at most 253 characters."));
        }
        else if (host.Contains("://", StringComparison.Ordinal) || host.Contains('/', StringComparison.Ordinal))
        {
            errors.Add(new FieldError("host", "Give the host name only, without http:// or a path."));
        }
        else if (!MailTargets.IsHostName(host))
        {
            errors.Add(new FieldError("host", "The host name may hold letters, digits, dots and hyphens only; the port goes in its own field."));
        }
        else if (!targets.MayTry(host))
        {
            errors.Add(new FieldError("host", "This server does not connect to its own address or to a link-local address."));
        }

        if (request.Port is not { } port || port is < 1 or > 65535)
        {
            errors.Add(new FieldError("port", "The port is a number from 1 to 65535."));
        }

        MailSecurity security = MailSecurity.StartTls;
        if (request.Security is "tls")
        {
            security = MailSecurity.Tls;
        }
        else if (request.Security is not "starttls")
        {
            errors.Add(new FieldError("security", "Choose starttls or tls."));
        }

        string userName = request.UserName ?? string.Empty;
        if (userName.Length > MaxUserNameLength)
        {
            errors.Add(new FieldError("userName", "The user name is at most 254 characters."));
        }

        string from = request.FromAddress ?? string.Empty;
        if (!IsAddress(from))
        {
            errors.Add(new FieldError("fromAddress", "Give a valid e-mail address to send from."));
        }

        if (request.Password is { Length: > MaxPasswordLength })
        {
            errors.Add(new FieldError("password", "The password is too long."));
        }
        else if (userName.Length == 0 && !string.IsNullOrEmpty(request.Password))
        {
            errors.Add(new FieldError("password", "A password needs a user name."));
        }
        else if (request.Password is null && userName.Length > 0 && request.Port is { } newPort
            && store.Read() is { PasswordSet: true } current
            && (!string.Equals(current.Host, host, StringComparison.OrdinalIgnoreCase) || current.Port != newPort || !string.Equals(current.UserName, userName, StringComparison.Ordinal)))
        {
            // The stored password stays with the server it was given for; a session that points the box elsewhere must know it.
            errors.Add(new FieldError("password", "Enter the password again for the new server."));
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        // Absent or null keeps the stored password, "" clears it. Without a user name there is no login, so no password is kept.
        PasswordChange change = request.Password is null
            ? (userName.Length == 0 ? new PasswordChange.Clear() : new PasswordChange.Keep())
            : request.Password.Length == 0 ? new PasswordChange.Clear() : new PasswordChange.Set(request.Password);
        MailServerSettings saved = store.Save(host, request.Port!.Value, security, userName, from, change);
        alerts.Succeeded();
        string admin = context.SignedInUser()!.Name;
        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        ControlLog.MailSettingsChanged(logger, admin, "changed");
        context.Record(context.Audit(AuditActions.MailSettingsChanged, $"{admin} changed the mail server settings."));
        return Results.Ok(Describe(saved));
    }

    private static IResult Delete(HttpContext context, MailServerStore store, MailFailureAlerts alerts, ILoggerFactory loggers)
    {
        if (store.Delete())
        {
            alerts.Succeeded();
            string admin = context.SignedInUser()!.Name;
            ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
            ControlLog.MailSettingsChanged(logger, admin, "removed");
            context.Record(context.Audit(AuditActions.MailSettingsChanged, $"{admin} removed the mail server settings."));
        }

        return Results.NoContent();
    }

    /// <summary>True for a plain address (<c>name@host</c>), without a display name.</summary>
    private static bool IsAddress(string text) =>
        text.Length is > 0 and <= 254 && MailAddress.TryCreate(text, out MailAddress? parsed) && parsed.Address == text && parsed.DisplayName.Length == 0;
}
