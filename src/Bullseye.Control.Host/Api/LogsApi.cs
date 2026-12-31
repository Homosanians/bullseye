using System.Globalization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// One row of the audit log as the API gives it. <paramref name="Id"/> is the row's id as text, and what <c>before</c> pages by.
/// <paramref name="ActorName"/> is the name the actor had then. <paramref name="Count"/> is above 1 for refusals folded within a minute.
/// <paramref name="Description"/> names a person as they are when it is read, "a deleted person" once deleted (<see cref="AuditRenderer"/>).
/// </summary>
public sealed record AuditEntryModel(string Id, DateTimeOffset At, string ActorKind, string? ActorName, string Action, string Outcome, string? CameraId, string Description, int Count);

/// <summary>
/// The audit log: who did what and when, the viewing of video included. Admins only (<see cref="AccessAction.ViewAudit"/>).
/// The <c>actor</c> filter matches a user's name exactly, case-insensitively for ASCII letters only (SQLite's NOCASE), or their id exactly;
/// an access token's id finds its lines and those of what was done to it, and no other token's, as another may have had its name.
/// </summary>
public static class LogsApi
{
    public const int DefaultLimit = 100;
    public const int MaxLimit = 500;

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("logs/audit", ListAudit)
            .WithName("ListAuditLog").WithTags("Logs")
            .RequireAccess(AccessAction.ViewAudit)
            .Produces<ListModel<AuditEntryModel>>()
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    internal static AuditEntryModel Model(StoredAudit row) =>
        new(row.Id.ToString(CultureInfo.InvariantCulture), row.At, row.ActorKind, row.ActorName, row.Action, row.Outcome, row.CameraId, row.Description, row.Count);

    private static IResult ListAudit(HttpContext context, AuditStore store, AuditRenderer renderer, AccessTokens tokens, string? from, string? to, string? actor, string? action, string? outcome, string? camera, string? before, string? limit)
    {
        List<FieldError> errors = [];
        DateTimeOffset? start = Time(from, "from", errors);
        DateTimeOffset? end = Time(to, "to", errors);
        int count = DefaultLimit;
        if (limit is not null && (!int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out count) || count is < 1 or > MaxLimit))
        {
            errors.Add(new FieldError("limit", $"Must be a whole number from 1 to {MaxLimit.ToString(CultureInfo.InvariantCulture)}."));
        }

        if (start is { } lower && end is { } upper && lower > upper)
        {
            errors.Add(new FieldError("from", "from must not be after to."));
        }

        if (camera is not null && !CameraIds.IsCanonical(camera))
        {
            errors.Add(new FieldError("camera", "Must be a camera id."));
        }

        if (action is not null && !AuditActions.All.Contains(action))
        {
            errors.Add(new FieldError("action", "Must be one of the audit actions."));
        }

        if (outcome is not null and not ("done" or "refused"))
        {
            errors.Add(new FieldError("outcome", "Must be done or refused."));
        }

        long? beforeId = null;
        if (before is not null)
        {
            if (long.TryParse(before, NumberStyles.None, CultureInfo.InvariantCulture, out long id))
            {
                beforeId = id;
            }
            else
            {
                errors.Add(new FieldError("before", "Must be the id of an entry."));
            }
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        string? who = string.IsNullOrWhiteSpace(actor) ? null : actor;

        // A token does little itself: who made it, gave it more time or revoked it is what a person looks for.
        bool isToken = who is not null && tokens.Existed(who);
        IReadOnlyList<StoredAudit> rows = store.List(new AuditQuery(start, end, who, action, outcome, camera, beforeId, count, AboutActorToo: isToken));
        // A row about a person names them as they are now, as this reader may see them (AuditRenderer): one identities query per page at most.
        return Results.Ok(new ListModel<AuditEntryModel>([.. renderer.Page(rows, context.Principal())]));
    }

    private static DateTimeOffset? Time(string? value, string field, List<FieldError> errors)
    {
        if (value is null)
        {
            return null;
        }

        if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset at))
        {
            return at;
        }

        errors.Add(new FieldError(field, $"{field} must be a time such as 2026-10-13T08:00:00Z."));
        return null;
    }
}
