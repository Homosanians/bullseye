using System.Globalization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Stills;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// The footage routes of the search screen (Phase 1c). Each needs <see cref="AccessAction.ViewRecordings"/> on its camera, and
/// carries the footage mark that <c>LiveOnlyReachTests</c> checks, so that a user who may only watch live reaches none of them.
/// </summary>
public static class FootageSearchApi
{
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("devices/{id}/footage/still", StillAsync)
            .WithName("GetFootageStill").WithTags("Video")
            .RequireAccess(AccessAction.ViewRecordings).ServesFootage()
            .Produces(StatusCodes.Status200OK, contentType: "image/jpeg")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    /// <summary>
    /// A picture (JPEG, 320 px wide) of the recorded keyframe at or before a moment: <c>at</c> in Unix milliseconds, <c>stream</c>
    /// <c>main</c> or <c>sub</c> (the default). The answer says which keyframe it is in <c>X-Bullseye-Still-At</c> and may be kept
    /// by the browser for an hour, because the recording does not change. One session has at most
    /// <see cref="StillRelayLimit.PerSession"/> in the making at once.
    /// </summary>
    private static async Task<IResult> StillAsync(string id, string? at, string? stream, HttpContext context, CameraStore cameras, StillService stills, StillRelayLimit limit, StillMeasurements measurements, ILoggerFactory loggers)
    {
        stream ??= "sub";
        if (!CameraIds.IsCanonical(id) || cameras.Find(id) is null || stream is not ("main" or "sub"))
        {
            return Problems.Missing("The recording");
        }

        if (!long.TryParse(at, NumberStyles.None, CultureInfo.InvariantCulture, out long atMs) || atMs > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
        {
            return Problems.Invalid(new FieldError("at", "at must be a whole number of Unix milliseconds."));
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        using IDisposable? place = SessionMiddleware.SessionToken(context) is { } token ? limit.TryEnter(token) : null;
        if (place is null)
        {
            measurements.Refused("too_many");
            ControlLog.StillsBusy(logger, StillRelayLimit.PerSession);
            return Busy(context);
        }

        StillResult result = await stills.GetAsync(context.SignedInUser()?.Name ?? "-", id, stream, atMs, context.RequestAborted).ConfigureAwait(false);
        switch (result)
        {
            case StillResult.Picture picture:
                HttpResponse response = context.Response;
                response.StatusCode = StatusCodes.Status200OK;
                response.ContentType = "image/jpeg";
                response.ContentLength = picture.Jpeg.Length;
                response.Headers.CacheControl = "private, max-age=3600";
                response.Headers[StillService.AtHeader] = picture.KeyframeMs.ToString(CultureInfo.InvariantCulture);
                await response.Body.WriteAsync(picture.Jpeg, context.RequestAborted).ConfigureAwait(false);
                return Results.Empty;
            case StillResult.NotFound:
                return Problems.Missing("The recording");
            case StillResult.NotYet:
                return Problems.Of(StatusCodes.Status409Conflict, Problems.StillNotYet, "The picture is not ready yet", "The recording of this moment is still being written. Ask again in a minute.");
            case StillResult.TooLarge:
                return Problems.Of(StatusCodes.Status422UnprocessableEntity, Problems.StillTooLarge, "The picture is too large to show", "The recorded picture of this moment is larger than a still may be made from.");
            case StillResult.Busy:
                return Busy(context);
            case StillResult.MediaDown:
                return AdoptionApi.MediaDown();
            default:
                return Problems.Of(StatusCodes.Status503ServiceUnavailable, Problems.StillUnavailable, "The picture could not be made", "Recording is not affected. Ask again in a moment.");
        }
    }

    private static IResult Busy(HttpContext context)
    {
        context.Response.Headers.RetryAfter = "1";
        return Problems.Of(StatusCodes.Status429TooManyRequests, Problems.TooManyRecordings, "Too many pictures are being made at once", "Wait for one to finish, then ask again.");
    }
}
