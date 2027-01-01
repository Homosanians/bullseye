using System.ComponentModel;
using System.Globalization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Stills;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
using Microsoft.Net.Http.Headers;
using Microsoft.OpenApi;

namespace Bullseye.Control.Host.Integration;

/// <summary>
/// The pictures a program may see: of an event, and of a camera (<see cref="ProgramPictures"/>). The right is asked for first, then whether
/// the event or the camera is there for the token, and only then is a picture looked for.
/// </summary>
public static class IntegrationPictures
{
    /// <summary>The header that says when the picture was taken, as every time in this API is written.</summary>
    public const string TakenAtHeader = "X-Bullseye-Picture-At";

    /// <summary>The seconds after which it is worth asking again when there was no place, as the app is told.</summary>
    private const string RetryPictureAfter = "1";

    /// <summary>The longest a program is told to wait for a moment that is yet to come: a number of seconds any program can read.</summary>
    private static readonly TimeSpan LongestWait = TimeSpan.FromDays(1);

    internal static void Map(RouteGroupBuilder api)
    {
        Pictures(api.MapGet("events/{id}/image", OfEventAsync))
            .WithDescription($"A picture of the event. The header {TakenAtHeader} says when it was taken.");
        Pictures(api.MapGet("cameras/{id}/image", OfCameraAsync))
            .WithDescription($"The camera's last recorded picture, or the one of the moment at. The header {TakenAtHeader} says when it was taken.")
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static RouteHandlerBuilder Pictures(RouteHandlerBuilder route) => route
        .RequireToken(AccessAction.ViewRecordings)
        .ServesFootage()
        .Produces<Stream>(StatusCodes.Status200OK, "image/jpeg")
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
        .WithMetadata(
            new AnswerHeader(StatusCodes.Status200OK, TakenAtHeader, JsonSchemaType.String, "When the picture was taken.") { Format = "date-time" },
            new AnswerHeader(StatusCodes.Status409Conflict, HeaderNames.RetryAfter, JsonSchemaType.Integer, "The seconds after which the picture can be there."),
            new AnswerHeader(StatusCodes.Status503ServiceUnavailable, HeaderNames.RetryAfter, JsonSchemaType.Integer, "The seconds to wait. Only while the recordings are being indexed."));

    private static async Task<IResult> OfEventAsync(string id, HttpContext context, EventStore store, EventSubjects subjects, CameraStore cameras, ProgramPictures pictures)
    {
        if (!IntegrationApi.TryFindEvent(id, context, store, subjects, out BoxEvent? e, out IntegrationEvent? told, out IResult? refusal))
        {
            return refusal;
        }

        // The privacy masks of a deleted camera went with it, so nothing says any more what its pictures may show.
        string camera = told.CameraId;
        return TokenGate.Refusal(context, AccessAction.ViewRecordings, camera)
            ?? (cameras.Find(camera) is not { } known ? NoPicture()
                : await AnswerAsync(context, known, e.StartUtc, viewer => pictures.OfEventAsync(viewer, e, camera)).ConfigureAwait(false));
    }

    private static async Task<IResult> OfCameraAsync(string id, [Description("The moment to show. Left out, the last recorded picture.")] string? at, HttpContext context, CameraStore cameras, ProgramPictures pictures, TimeProvider time)
    {
        if (IntegrationApi.CameraRefusal(context, context.TokenPrincipal()!, cameras, id) is { } refusal)
        {
            return refusal;
        }

        if (TokenGate.Refusal(context, AccessAction.ViewRecordings, id) is { } refused)
        {
            return refused;
        }

        List<FieldError> errors = [];
        DateTimeOffset? moment = EventsApi.Time(at, "at", errors);
        if (moment < DateTimeOffset.UnixEpoch)
        {
            errors.Add(new FieldError("at", "Must be 1970 or later."));
        }

        return errors.Count > 0 ? Problems.Invalid([.. errors])
            : cameras.Find(id) is not { } known ? NoPicture()
            : await AnswerAsync(context, known, moment ?? time.GetUtcNow(), viewer => pictures.OfCameraAsync(viewer, id, moment)).ConfigureAwait(false);
    }

    /// <summary>The picture as an answer, or the problem it came to.</summary>
    /// <param name="at">The moment that was asked for: when it is still being written, it says how long that can take.</param>
    private static async Task<IResult> AnswerAsync(HttpContext context, CameraRecord camera, DateTimeOffset at, Func<string, Task<StillResult?>> picture)
    {
        IServiceProvider services = context.RequestServices;
        ProgramCaller program = context.Program()!;
        StillResult? result;
        try
        {
            result = await picture(program.Id).ConfigureAwait(false);
        }
        catch (MediaUnavailableException error)
        {
            return AdoptionApi.MediaDown(context, error);
        }

        switch (result)
        {
            case null:
                int limit = services.GetRequiredService<Func<ProgramLimits>>()().ImagesAtOnce;
                services.GetRequiredService<StillMeasurements>().Refused("too_many");
                return TooMany(context, $"Programs get at most {limit.ToString(CultureInfo.InvariantCulture)} at once, all of them together. Ask again when Retry-After says.");
            case StillResult.Busy:
                return TooMany(context, "No place to make one came free in time. Ask again when Retry-After says.");
            case StillResult.Picture made:
                Record(context, program, camera);
                context.Response.Headers.CacheControl = "private, no-cache";
                context.Response.Headers[TakenAtHeader] =
                    DateTimeOffset.FromUnixTimeMilliseconds(made.KeyframeMs).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
                return Results.Bytes(made.Jpeg, "image/jpeg");
            case StillResult.NotYet:
                // The segment that holds the moment began at it at the latest, so it is written one segment's length after it at the latest.
                TimeSpan wait = at - services.GetRequiredService<TimeProvider>().GetUtcNow() + services.GetRequiredService<SettingsStore>().Resolve(camera.Id).Settings.SegmentLength;
                context.Response.Headers.RetryAfter = Math.Clamp(Math.Ceiling(wait.TotalSeconds), 1, LongestWait.TotalSeconds).ToString("0", CultureInfo.InvariantCulture);
                return Problems.Of(
                    StatusCodes.Status409Conflict,
                    Problems.StillNotYet,
                    "The picture is not ready yet",
                    "The recording of this moment is still being written. Ask again when Retry-After says.");
            case StillResult.MediaDown:
                return AdoptionApi.MediaDown();
            case StillResult.NotFound or StillResult.TooLarge:
                return NoPicture();
            default:
                return Problems.Of(StatusCodes.Status503ServiceUnavailable, Problems.StillUnavailable, "The picture could not be made", "Recording is not affected. Ask again in a moment.");
        }
    }

    private static IResult NoPicture() => Problems.Missing("The picture");

    private static IResult TooMany(HttpContext context, string detail)
    {
        context.Response.Headers.RetryAfter = RetryPictureAfter;
        return Problems.Of(StatusCodes.Status429TooManyRequests, Problems.TooManyPictures, "Too many pictures are asked for at once", detail);
    }

    /// <summary>One line in the audit for a program's looking at a camera's pictures, as for a person who plays its recordings: not one for each picture.</summary>
    private static void Record(HttpContext context, ProgramCaller program, CameraRecord camera) =>
        context.Record(context.AuditAs(program, AuditActions.PlaybackViewed, $"{program.Name} looked at pictures of {camera.Name}.", camera.Id) with
        {
            FoldKey = string.Join('|', "pictures", program.Id, SignInThrottle.BucketOf(ClientAddress.Of(context)), camera.Id),
            FoldWithin = ViewAuditThrottle.Window,
        });
}
