using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// How a camera's events reach the box (<c>GET devices/{id}/events</c>): the path, whether it is receiving, when the last event came
/// in and why there is none. For anyone who may watch the camera live. The answer holds no address, login or topic.
/// </summary>
public static class CameraEventsApi
{
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        // The route value is {id}, not {cameraId}: the access filter reads that name as the camera.
        api.MapGet("devices/{id}/events", GetPath)
            .WithName("GetCameraEventPath").WithTags("Events")
            .RequireAccess(AccessAction.ViewLive)
            .Produces<CameraEventPathModel>()
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static IResult GetPath(string id, CameraStore cameras, CameraEventPaths paths)
    {
        if (!CameraIds.IsCanonical(id) || cameras.Find(id) is null)
        {
            return Problems.Missing("The device");
        }

        // A camera the watch has not looked at yet (added a moment ago) is about to be subscribed to.
        return Results.Ok(paths.Find(id) ?? new CameraEventPathModel("none", "subscribing", null, null));
    }
}
