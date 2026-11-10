using System.Globalization;
using System.Net;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Search;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Stills;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Api;

/// <summary>One stream on one day: what the footage search tells without a timeline. <paramref name="Role"/> is <c>main</c> or <c>sub</c>; <paramref name="First"/> and <paramref name="Last"/> are null when the stream has no footage that day.</summary>
public sealed record FootageDayStreamModel(string Role, long RecordedMs, int Holes, long DroppedMs, DateTimeOffset? First, DateTimeOffset? Last);

/// <summary>One day of the box's zone: <paramref name="Date"/> is <c>YYYY-MM-DD</c>, <paramref name="Start"/> and <paramref name="End"/> are its midnights (23, 24 or 25 hours apart), and both stream roles are always listed.</summary>
public sealed record FootageDayModel(string Date, DateTimeOffset Start, DateTimeOffset End, IReadOnlyList<FootageDayStreamModel> Streams);

/// <summary>The days a camera has footage on, by day buckets in the box's zone (<paramref name="Zone"/>, an IANA name).</summary>
public sealed record FootageDaysModel(string Zone, IReadOnlyList<FootageDayModel> Days);

/// <summary>
/// The footage search's routes (Phase 1c): which days a camera has footage on, and where it has holes. The answer comes
/// from the media core's index, one pass over the rows; the buckets are the days of the box's time zone, made here, because
/// the media core knows no zone. Like every footage route it needs <c>ViewRecordings</c> on the camera in the path.
/// </summary>
public static class FootageSearchApi
{
    private static readonly string[] Roles = ["main", "sub"];

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("devices/{id}/footage/days", DaysAsync)
            .WithName("GetFootageDays").WithTags("Video")
            .RequireAccess(AccessAction.ViewRecordings).ServesFootage()
            .Produces<FootageDaysModel>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        api.MapGet("devices/{id}/footage/still", StillAsync)
            .WithName("GetFootageStill").WithTags("Video")
            .RequireAccess(AccessAction.ViewRecordings).ServesFootage()
            .Produces(StatusCodes.Status200OK, contentType: "image/jpeg")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        api.MapGet("devices/{id}/footage/keyframes", KeyframesAsync)
            .WithName("GetFootageKeyframes").WithTags("Video")
            .RequireAccess(AccessAction.ViewRecordings).ServesFootage()
            .Produces(StatusCodes.Status200OK, contentType: Wire.KeyframeWire.ContentType)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    private static async Task<IResult> DaysAsync(string id, string? from, string? to, CameraStore cameras, SettingsStore settings, IMediaCore media, TimeProvider time, ILoggerFactory loggers, CancellationToken cancellation)
    {
        if (!CameraIds.IsCanonical(id) || cameras.Find(id) is null)
        {
            return Problems.Missing("The device");
        }

        if (!TryDate(from, "from", out DateOnly first, out IResult? problem) || !TryDate(to, "to", out DateOnly last, out problem))
        {
            return problem;
        }

        if (last < first)
        {
            return Problems.Invalid(new FieldError("to", "Must not be before from."));
        }

        if (last.DayNumber - first.DayNumber + 1 > FootageDayBuckets.MaxDays)
        {
            return Problems.Invalid(new FieldError("to", $"At most {FootageDayBuckets.MaxDays} days."));
        }

        TimeZoneInfo zone = settings.ResolveGlobal().Settings.TimeZone;
        IReadOnlyList<FootageDayBucket> buckets = FootageDayBuckets.Days(first, last, zone);
        if (buckets.Count == 0)
        {
            // Every date asked for was skipped by the zone: there is no day to ask the media core about.
            return Results.Ok(new FootageDaysModel(SettingTimeZones.NameOf(zone), []));
        }

        var request = new Wire.FootageDaysRequest { CameraId = id };
        request.BoundariesUnixMs.AddRange(buckets.Select(bucket => bucket.Start.ToUnixTimeMilliseconds()));
        request.BoundariesUnixMs.Add(buckets[^1].End.ToUnixTimeMilliseconds());
        long begun = time.GetTimestamp();
        try
        {
            Wire.FootageDaysReply reply = await media.GetFootageDaysAsync(request, cancellation).ConfigureAwait(false);
            var days = new List<FootageDayModel>(buckets.Count);
            for (int day = 0; day < buckets.Count; day++)
            {
                Wire.FootageDay answered = day < reply.Days.Count ? reply.Days[day] : new Wire.FootageDay();
                days.Add(new FootageDayModel(
                    buckets[day].Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    buckets[day].Start,
                    buckets[day].End,
                    [.. Roles.Select(role => Stream(role, answered))]));
            }

            long milliseconds = (long)time.GetElapsedTime(begun).TotalMilliseconds;
            ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
            ControlLog.FootageDaysServed(logger, id, days.Count, milliseconds);
            return Results.Ok(new FootageDaysModel(SettingTimeZones.NameOf(zone), days));
        }
        catch (MediaUnavailableException)
        {
            return AdoptionApi.MediaDown();
        }
        catch (MediaRefusedException)
        {
            return Problems.Invalid(new FieldError("from", "The recorder cannot answer for this range."));
        }
    }

    /// <summary>The stream of a role in an answered day; zeros and no moments for a role the media core left out.</summary>
    private static FootageDayStreamModel Stream(string role, Wire.FootageDay day)
    {
        Wire.StreamRole wire = role == "main" ? Wire.StreamRole.Main : Wire.StreamRole.Sub;
        Wire.FootageDayStream? found = day.Streams.FirstOrDefault(stream => stream.Role == wire);
        if (found is null)
        {
            return new FootageDayStreamModel(role, 0, 0, 0, null, null);
        }

        return new FootageDayStreamModel(
            role,
            found.RecordedMs,
            found.Holes,
            found.DroppedMs,
            found.RecordedMs > 0 && found.FirstUnixMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(found.FirstUnixMs) : null,
            found.RecordedMs > 0 && found.LastUnixMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(found.LastUnixMs) : null);
    }

    private static bool TryDate(string? value, string field, out DateOnly date, out IResult problem)
    {
        problem = Results.Empty;
        if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
        {
            problem = Problems.Invalid(new FieldError(field, "Must be a date such as 2026-10-23."));
            return false;
        }

        if (date.Year < 2000)
        {
            problem = Problems.Invalid(new FieldError(field, "Must be in the year 2000 or later."));
            return false;
        }

        if (date.Year >= 3000)
        {
            problem = Problems.Invalid(new FieldError(field, "Must be before the year 3000."));
            return false;
        }

        return true;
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

        using IDisposable? place = EnterStill(context, limit, measurements, loggers);
        if (place is null)
        {
            return Busy(context);
        }

        StillResult result = await stills.GetAsync(context.SignedInUser()?.Name ?? "-", id, stream, atMs, StillWidths.Default, context.RequestAborted).ConfigureAwait(false);
        return await AnswerStillAsync(context, result, "private, max-age=3600").ConfigureAwait(false);
    }

    /// <summary>
    /// The recording's own keyframes at up to <see cref="Wire.KeyframeWire.MaxMoments"/> moments (<c>at</c>, comma-separated Unix
    /// milliseconds), for the browser to decode (trick play: the scrub preview and 32× to 128×), relayed from the media core as it
    /// sends them (<see cref="Wire.KeyframeWire"/>). Nothing is decoded or encoded on the box. A session has at most
    /// <see cref="KeyframeRelayLimit.PerSession"/> answers under way at once; the media core reads them within its still reads.
    /// </summary>
    private static async Task<IResult> KeyframesAsync(string id, string? at, string? stream, HttpContext context, CameraStore cameras, IMediaCore media, MediaTickets tickets, KeyframeRelayLimit limit, VideoMeasurements measurements, ILoggerFactory loggers, TimeProvider time)
    {
        stream ??= "sub";
        if (!CameraIds.IsCanonical(id) || cameras.Find(id) is null || stream is not ("main" or "sub"))
        {
            return Problems.Missing("The recording");
        }

        if (Wire.KeyframeWire.Moments(at) is not { } moments)
        {
            return Problems.Invalid(new FieldError("at", $"at must be 1 to {Wire.KeyframeWire.MaxMoments} whole numbers of Unix milliseconds, comma-separated."));
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        using IDisposable? place = SessionMiddleware.SessionToken(context) is { } token ? limit.TryEnter(token) : null;
        if (place is null)
        {
            ControlLog.KeyframesBusy(logger, KeyframeRelayLimit.PerSession);
            return Busy(context);
        }

        long started = time.GetTimestamp();
        HttpResponseMessage? upstream = null;
        // The whole relay is bounded, as the media core's answer is: a reader that stops frees its place soon.
        using var deadline = new CancellationTokenSource(KeyframeRelayDeadline, time);
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, deadline.Token);
        CancellationToken cancellation = bounded.Token;
        try
        {
            upstream = await media.GetKeyframesAsync(id, stream, moments, tickets.Issue(id, stream, MediaTicket.UseRecordings), cancellation).ConfigureAwait(false);
            if (upstream.StatusCode == HttpStatusCode.Unauthorized && VideoApi.Reload(tickets, measurements))
            {
                upstream.Dispose();
                upstream = await media.GetKeyframesAsync(id, stream, moments, tickets.Issue(id, stream, MediaTicket.UseRecordings), cancellation).ConfigureAwait(false);
            }

            switch ((int)upstream.StatusCode)
            {
                case StatusCodes.Status200OK:
                    long sent = 0;
                    CopyEnd end = await VideoRelay.CopyAsync(upstream, context.Response, cancellation, bytes => sent = bytes, readerMayPause: false).ConfigureAwait(false);
                    if (end != CopyEnd.Done && deadline.IsCancellationRequested)
                    {
                        // Not taken within the deadline: the connection goes, and with it the session's place.
                        context.Abort();
                    }

                    long took = (long)time.GetElapsedTime(started).TotalMilliseconds;
                    string who = context.SignedInUser()?.Name ?? "-";
                    ControlLog.KeyframesServed(logger, id, stream, moments.Length, sent, took, who);
                    return Results.Empty;
                case StatusCodes.Status503ServiceUnavailable when upstream.Headers.RetryAfter is not null:
                    // The media core's reads are all taken: the page asks again in a moment.
                    return Busy(context);
                case StatusCodes.Status401Unauthorized:
                    ControlLog.TicketRefused(logger, "keyframes", id, stream);
                    return AdoptionApi.MediaDown();
                default:
                    ControlLog.VideoRefused(logger, "keyframes", id, stream, (int)upstream.StatusCode);
                    return AdoptionApi.MediaDown();
            }
        }
        catch (MediaUnavailableException)
        {
            return AdoptionApi.MediaDown();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (deadline.IsCancellationRequested)
            {
                context.Abort();
            }

            return Results.Empty;
        }
        finally
        {
            upstream?.Dispose();
        }
    }

    /// <summary>The longest a keyframe answer is relayed for (the media core's own deadline, and a little more).</summary>
    internal static readonly TimeSpan KeyframeRelayDeadline = TimeSpan.FromSeconds(20);

    /// <summary>A place among the stills a session may have in the making at once (<see cref="StillRelayLimit.PerSession"/>); null when it has them all, counted and logged.</summary>
    internal static IDisposable? EnterStill(HttpContext context, StillRelayLimit limit, StillMeasurements measurements, ILoggerFactory loggers)
    {
        IDisposable? place = SessionMiddleware.SessionToken(context) is { } token ? limit.TryEnter(token) : null;
        if (place is null)
        {
            measurements.Refused("too_many");
            ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
            ControlLog.StillsBusy(logger, StillRelayLimit.PerSession);
        }

        return place;
    }

    /// <summary>A still's result as the answer: the JPEG with its keyframe's time and <paramref name="cacheControl"/>, or the problem it came to.</summary>
    internal static async Task<IResult> AnswerStillAsync(HttpContext context, StillResult result, string cacheControl)
    {
        switch (result)
        {
            case StillResult.Picture picture:
                HttpResponse response = context.Response;
                response.StatusCode = StatusCodes.Status200OK;
                response.ContentType = "image/jpeg";
                response.ContentLength = picture.Jpeg.Length;
                response.Headers.CacheControl = cacheControl;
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

    internal static IResult Busy(HttpContext context)
    {
        context.Response.Headers.RetryAfter = "1";
        return Problems.Of(StatusCodes.Status429TooManyRequests, Problems.TooManyRecordings, "Too many pictures are being made at once", "Wait for one to finish, then ask again.");
    }
}
