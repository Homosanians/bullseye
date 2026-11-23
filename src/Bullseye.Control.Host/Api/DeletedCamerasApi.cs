using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Cases;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// What a deletion of a deleted camera's footage deletes (or, asked first, would), and what stays: the footage clips of open
/// cases hold. <paramref name="Cases"/> is how many open cases hold some of it; <paramref name="LeftBytes"/> is what the
/// camera keeps afterwards (asked first: what it keeps now).
/// </summary>
public sealed record DeletedCameraFootageModel(
    string CameraId,
    string Name,
    long DeletedBytes,
    int DeletedSegments,
    long KeptBytes,
    int KeptSegments,
    int Cases,
    long LeftBytes);

/// <summary>
/// The footage of deleted cameras (Settings, Storage, "Storage per camera"): what deleting it would take, and the deletion.
/// Admins only. A camera that still exists is 409; an id that is not a deleted camera's is 404, and nothing is asked of
/// the media core. Deletion is scoped by the id the camera store keeps, never by a path or a name the client sends.
/// </summary>
public static class DeletedCamerasApi
{
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("deleted-cameras", ListAsync)
            .WithName("ListDeletedCameras").WithTags("Storage")
            .WithDescription("The deleted cameras whose footage is still kept, under either strategy, for Playback's Deleted cameras group: each one the caller may play back (ViewRecordings on its id, as before it was deleted), by id. Playback and export only: live, PTZ, talk and settings stay 404 for them. 503 while the recorder does not answer.")
            .RequireAccess(AccessAction.UseApp)
            .Produces<ListModel<DeletedCameraModel>>()
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapGet("deleted-cameras/{id}/footage", (string id, HttpContext context, CameraStore cameras, CaseStore cases, MediaLink link, IMediaCore media, ILoggerFactory loggers, CancellationToken cancellation) =>
                FootageAsync(id, dryRun: true, context, cameras, cases, link, media, loggers, cancellation))
            .WithName("GetDeletedCameraFootage").WithTags("Storage")
            .WithDescription("What deleting a deleted camera's footage would delete, and what stays because open cases hold it. Nothing is deleted. 404 for an id that is not a deleted camera's; 409 for a camera that still exists; 503 while the recorder does not answer.")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<DeletedCameraFootageModel>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapDelete("deleted-cameras/{id}/footage", (string id, HttpContext context, CameraStore cameras, CaseStore cases, MediaLink link, IMediaCore media, ILoggerFactory loggers, CancellationToken cancellation) =>
                FootageAsync(id, dryRun: false, context, cameras, cases, link, media, loggers, cancellation))
            .WithName("DeleteDeletedCameraFootage").WithTags("Storage")
            .WithDescription("Deletes a deleted camera's recordings and event footage, files and index rows, except what open cases hold. Cannot be undone. Asking again deletes nothing more. 404 for an id that is not a deleted camera's; 409 for a camera that still exists; 503 while the recorder does not answer or when some footage could not be deleted (asking again finishes it).")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<DeletedCameraFootageModel>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    /// <summary>The retired ids the caller may play back whose footage the media core still holds, each asked of its extent.</summary>
    private static async Task<IResult> ListAsync(HttpContext context, CameraStore cameras, IMediaCore media, CancellationToken cancellation)
    {
        Principal? who = context.Principal();
        var listed = new List<DeletedCameraModel>();
        try
        {
            foreach (RetiredCameraId retired in cameras.RetiredIds())
            {
                if (!CameraIds.IsCanonical(retired.Id) || !AccessControl.Decide(who, AccessAction.ViewRecordings, retired.Id).Allowed)
                {
                    continue;
                }

                Wire.ExtentReply extent = await media.GetExtentAsync(new Wire.ExtentRequest { CameraId = retired.Id }, cancellation).ConfigureAwait(false);
                if (extent.Streams.Count > 0)
                {
                    listed.Add(new DeletedCameraModel(retired.Id, retired.Name, retired.RetiredUtc));
                }
            }
        }
        catch (MediaUnavailableException error)
        {
            return AdoptionApi.MediaDown(context, error);
        }

        return Results.Ok(new ListModel<DeletedCameraModel>(listed));
    }

    /// <summary>409: the camera exists, so its footage is not a deleted camera's.</summary>
    internal static IResult StillExists() =>
        Problems.Of(StatusCodes.Status409Conflict, Problems.CameraNotDeleted, "This camera is not deleted", "Only a deleted camera's footage can be deleted here. Its recordings follow its retention.");

    /// <summary>
    /// Asks the media core, with the stored id and the clips of open cases of that camera, what deleting its footage would
    /// take, or deletes it. Nothing is asked for an id that is not a deleted camera's.
    /// </summary>
    internal static async Task<IResult> FootageAsync(string id, bool dryRun, HttpContext context, CameraStore cameras, CaseStore cases, MediaLink link, IMediaCore media, ILoggerFactory loggers, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(cameras);
        ArgumentNullException.ThrowIfNull(cases);
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(media);
        if (!CameraIds.IsCanonical(id))
        {
            return Problems.Missing("The deleted camera");
        }

        if (cameras.Find(id) is not null)
        {
            return StillExists();
        }

        // The stored id, matched exactly: never a prefix, never a spelling the client chose.
        if (cameras.RetiredIds().FirstOrDefault(retired => string.Equals(retired.Id, id, StringComparison.Ordinal)) is not { } camera)
        {
            return Problems.Missing("The deleted camera");
        }

        IReadOnlyList<(string CameraId, DateTimeOffset Start, DateTimeOffset End)> spans = [.. cases.AllClipSpans().Where(span => string.Equals(span.CameraId, camera.Id, StringComparison.Ordinal))];
        var request = new Wire.DeleteCameraFootageRequest { CameraId = camera.Id, DryRun = dryRun };
        foreach ((string cameraId, DateTimeOffset start, DateTimeOffset end) in CaseRules.LockedRanges(spans))
        {
            request.Keep.Add(new Wire.LockedRange { CameraId = cameraId, StartUnixMs = start.ToUnixTimeMilliseconds(), EndUnixMs = end.ToUnixTimeMilliseconds() });
        }

        Wire.DeleteCameraFootageReply reply;
        try
        {
            if (!dryRun)
            {
                // A camera deleted a moment ago may still run in the media core until the push that leaves it out lands.
                await link.SyncOnceAsync(cancellation).ConfigureAwait(false);
            }

            reply = await media.DeleteCameraFootageAsync(request, cancellation).ConfigureAwait(false);
        }
        catch (MediaUnavailableException error)
        {
            return AdoptionApi.MediaDown(context, error);
        }
        catch (MediaRefusedException)
        {
            return StillExists();
        }

        string name = camera.Name ?? camera.Id;
        var model = new DeletedCameraFootageModel(camera.Id, name, reply.DeletedBytes, reply.Segments, reply.KeptBytes, reply.KeptSegments, cases.OpenCasesHolding(camera.Id), reply.LeftBytes);
        if (dryRun)
        {
            return Results.Ok(model);
        }

        string user = context.SignedInUser()?.Name ?? "-";
        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        ControlLog.DeletedCameraFootageDeleted(logger, reply.Segments, reply.DeletedBytes, reply.KeptSegments, reply.DeleteFailures);
        if (reply.Segments > 0)
        {
            string kept = reply.KeptSegments > 0 ? "; what cases hold stays" : string.Empty;
            context.Record(AuditActions.FootageDeleted, $"{user} deleted the footage of {name}, a deleted camera{kept}.", camera.Id);
        }

        return reply.DeleteFailures > 0
            ? Problems.Of(StatusCodes.Status503ServiceUnavailable, Problems.MediaUnavailable, "Some of the footage could not be deleted", "Bullseye deleted what it could. Try again to delete the rest.")
            : Results.Ok(model);
    }
}
