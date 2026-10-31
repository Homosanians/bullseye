using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// The objects routes (1d Task 13). <c>GET objects/{id}/best-frame</c> answers an object's best frame as the JPEG it was stored as. The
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
            .Produces(StatusCodes.Status200OK, contentType: "image/jpeg")
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static IResult BestFrame(string id, HttpContext context, ObjectStore objects, BestFrameStore frames)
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

        if (row.BestFrameRef is not { } reference || frames.PathOf(reference) is not { } path)
        {
            return Problems.Missing("The best frame");
        }

        // A better frame can replace it while the object is open.
        context.Response.Headers.CacheControl = "private, no-cache";
        return Results.File(path, "image/jpeg");
    }
}
