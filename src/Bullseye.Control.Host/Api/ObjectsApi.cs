using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Stills;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// The objects routes. <c>GET objects/{id}/best-frame</c> answers an object's best frame as the JPEG it was stored as. The
/// route states <see cref="AccessAction.UseApp"/>, since its <c>{id}</c> is an object's, and the handler decides on the object's camera
/// as <see cref="Access.RequireCameraAccess"/> does: an unknown object, and one on a camera the user may not see, answer the same 404;
/// a camera the user sees without <see cref="AccessAction.ViewRecordings"/> (a live-only user) answers 403. An object with no best frame,
/// or whose file is gone (swept or over the cap), answers 404. The <c>width</c> the web contract names is not read yet: the stored size
/// is served.
/// </summary>
public static class ObjectsApi
{
    private const string Missing = "The object";

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("objects/{id}/best-frame", BestFrame)
            .WithName("GetObjectBestFrame").WithTags("Objects")
            .RequireAccess(AccessAction.UseApp)
            .Produces<byte[]>(StatusCodes.Status200OK, "image/jpeg")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
    }

    private static async Task<IResult> BestFrame(string id, HttpContext context, ObjectStore objects, BestFrameStore frames)
    {
        if (context.Principal() is not { } principal)
        {
            return Problems.NoSession();
        }

        if (objects.Find(id) is not { } row)
        {
            return Problems.Missing(Missing);
        }

        if (Access.CameraRefusal(context, principal, AccessAction.ViewRecordings, null, row.CameraId, Missing) is { } refused)
        {
            return refused;
        }

        // The camera's privacy masks are laid over it on the box: no answer has what is under one.
        if (await BestFrameOfAsync(row, frames, context.RequestServices.GetService<MaskedPictures>(), null, context.RequestAborted).ConfigureAwait(false) is not { } picture)
        {
            return Problems.Missing("The best frame");
        }

        // A better frame can replace it while the object is open.
        context.Response.Headers.CacheControl = "private, no-cache";
        return picture switch
        {
            MaskedPicture.AsKept kept => Results.File(kept.Path, "image/jpeg"),
            MaskedPicture.Masked made => Results.File(made.Jpeg, "image/jpeg"),
            MaskedPicture.Busy => FootageSearchApi.Busy(context),
            _ => Problems.Missing("The best frame"),
        };
    }

    /// <summary>
    /// The object's kept best frame, the whole of what the camera saw, with the camera's privacy masks laid over it; null when none is kept.
    /// The API for programs shows it with this too, and brings an encoder of its own.
    /// </summary>
    internal static async Task<MaskedPicture?> BestFrameOfAsync(ObjectRow row, BestFrameStore frames, MaskedPictures? masked, IStillEncoder? encoder, CancellationToken cancellation) =>
        row.BestFrameRef is not { } reference || frames.PathOf(reference) is not { } path ? null
        : masked is null ? new MaskedPicture.AsKept(path)
        : encoder is null ? await masked.GetAsync(row.CameraId, path, cancellation).ConfigureAwait(false)
        : await masked.GetAsync(row.CameraId, path, null, encoder, cancellation).ConfigureAwait(false);
}
