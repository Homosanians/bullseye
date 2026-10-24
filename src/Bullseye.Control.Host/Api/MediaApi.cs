using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;

namespace Bullseye.Control.Host.Api;

/// <summary>What an admin decides about the media core itself.</summary>
public static class MediaApi
{
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        // The way out of a held replacement (alert configuration-replacement-held): this database's
        // configuration replaces what the media core runs, and the cameras it does not list stop.
        api.MapPost("media/replace", (HttpContext context, MediaLink link, TimeProvider time, ILoggerFactory loggers) =>
        {
            if (link.ConfirmReplacement() is not { } hold)
            {
                return Problems.Missing("A replacement waiting to be confirmed");
            }

            ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
            string user = context.SignedInUser()?.Name ?? "-";
            DateTimeOffset at = time.GetUtcNow();
            ControlLog.ReplacementConfirmed(logger, user, at, hold.Runs, hold.WouldStop.Count);
            context.Record(AuditActions.MediaReplaced, $"{user} let this database's configuration replace the recorder's.");
            return Results.NoContent();
        })
        .WithName("ConfirmMediaReplacement").WithTags("Media")

        // Not DeleteCamera, as ruled: a camera action needs a camera id, and Decide denies one without (every camera
        // here). ChangeSystemSettings is the action without a camera that only an admin has.
        .RequireAccess(AccessAction.ChangeSystemSettings)
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
