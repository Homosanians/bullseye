using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Api;

namespace Bullseye.Control.Host.Integration;

/// <summary>The pictures a program may see: of an event, and of a camera.</summary>
public static class IntegrationPictures
{
    /// <summary>The header that says when the picture was taken, as every time in this API is written.</summary>
    public const string TakenAtHeader = "X-Bullseye-Picture-At";

    internal static void Map(RouteGroupBuilder api)
    {
        Pictures(api.MapGet("events/{id}/image", () => Results.StatusCode(StatusCodes.Status501NotImplemented)));
        Pictures(api.MapGet("cameras/{id}/image", () => Results.StatusCode(StatusCodes.Status501NotImplemented)))
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static RouteHandlerBuilder Pictures(RouteHandlerBuilder route) => route
        .RequireToken(AccessAction.ViewRecordings)
        .ServesFootage()
        .Produces(StatusCodes.Status200OK, contentType: "image/jpeg")
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
}
