using System.Globalization;
using System.Runtime.ExceptionServices;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Cases;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Stills;
using Bullseye.Control.Host.Store;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// The download of one span of a camera's footage as one MP4 file: the event player's Download. The recorded segments of the
/// span are joined by copy (<see cref="ClipMp4Writer"/>), never encoded again. It needs Export on the camera (the Playback
/// download permission, which needs Playback), as a case's archive does, and is audited as <c>clip_downloaded</c> once the
/// first byte has gone out.
/// </summary>
public static class ClipApi
{
    /// <summary>The longest span one download takes: half an hour. A longer one belongs in a case.</summary>
    public static readonly TimeSpan MaxSpan = TimeSpan.FromMinutes(30);

    /// <summary>The response header that names the stream the file holds: main or sub.</summary>
    public const string StreamHeader = "X-Bullseye-Stream";

    private static readonly DateTimeOffset Earliest = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        // The file streams: a footage route, so a user who may only watch live reaches it by no route.
        api.MapGet("devices/{id}/clip", DownloadAsync)
            .WithName("DownloadClip").WithTags("Video")
            .RequireAccess(AccessAction.Export).ServesFootage()
            .Produces(StatusCodes.Status200OK, contentType: "video/mp4")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    /// <summary>
    /// <c>from</c> and <c>to</c> are times such as 2026-10-13T08:00:00Z, at most <see cref="MaxSpan"/> apart. <c>stream</c> is
    /// main or sub; without it the main stream is taken. Where the other stream covers more of the span than the one asked for
    /// (retention by space keeps main fewer days than sub; <see cref="SegmentReader.ChooseAsync"/>), or the one asked for has nothing
    /// readable, the other is taken; the file's name (<see cref="FileName"/>) and <see cref="StreamHeader"/> say which.
    /// A span that crosses a change of the camera's picture (resolution or codec) is answered with the part before the change only:
    /// the file ends there, still 200, and the log says where (one file holds one init). A recording with other tracks than video
    /// is answered with its video track only.
    /// </summary>
    private static async Task<IResult> DownloadAsync(string id, string? from, string? to, string? stream, HttpContext context, CameraStore cameras, SegmentReader segments, RecordingRelayLimit limit, TimeProvider time, ILoggerFactory loggers)
    {
        // A deleted camera's footage is exported too, under the name it had (its retired id's).
        if (!CameraIds.IsCanonical(id) || cameras.PlayableName(id) is not { } name)
        {
            return Problems.Missing("The device");
        }

        if (stream is not (null or "main" or "sub"))
        {
            return Problems.Invalid(new FieldError("stream", "Must be main or sub."));
        }

        if (!TrySpan(from, to, out DateTimeOffset start, out DateTimeOffset end, out IResult? problem))
        {
            return problem;
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);

        // As the recordings route does: a request with no session has no place to count against, and is turned away too.
        using IDisposable? place = SessionMiddleware.SessionToken(context) is { } token ? limit.TryEnter(token) : null;
        if (place is null)
        {
            ControlLog.RecordingsBusy(logger, RecordingRelayLimit.PerSession);
            context.Response.Headers.RetryAfter = "1";
            return Problems.Of(StatusCodes.Status429TooManyRequests, Problems.TooManyRecordings, "Too many recordings are being read at once", "Wait for one to finish, then ask again.");
        }

        HttpResponse response = context.Response;
        // Named again once the stream is chosen; the headers are set when the first byte goes out, after that.
        string file = FileName(name, start, time.LocalTimeZone, "main");
        string chosen = stream ?? "main";
        response.OnStarting(() =>
        {
            if (response.StatusCode == StatusCodes.Status200OK)
            {
                response.ContentType = "video/mp4";
                response.Headers.ContentDisposition = $"attachment; filename=\"{file}\"";
                response.Headers.CacheControl = "no-store";

                // The stream the file holds, so that a player can say it got LQ where it asked for HQ.
                response.Headers[StreamHeader] = chosen;
            }

            return Task.CompletedTask;
        });

        int written = 0;
        // A camera with privacy masks: the clip is copied to a file of the box's own, then encoded again with the masks burned in
        //; nothing of it goes out unmasked.
        // The encoder slot is taken before the copy: another such download being prepared answers 429, a box short of room 503.
        // The masks as the download begins: every write to the browser checks they are still these, and stops it if a mask was drawn,
        // moved or removed meanwhile.
        PrivacyMasks? privacy = context.RequestServices.GetService<PrivacyMasks>();
        string maskRevision = privacy?.Revision(id) ?? string.Empty;
        Stream guarded = new MaskGuardStream(response.Body, () => (privacy?.Revision(id) ?? string.Empty) == maskRevision);
        MaskedClip? taken;
        try
        {
            taken = context.RequestServices.GetService<ClipMasking>() is { } masking ? await masking.ForAsync(id, wait: false, context.RequestAborted).ConfigureAwait(false) : null;
        }
        catch (ClipMaskUnavailableException refused)
        {
            if (refused.Busy)
            {
                context.Response.Headers.RetryAfter = "30";
                return Problems.Of(StatusCodes.Status429TooManyRequests, Problems.TooManyRecordings, "A download is being prepared", refused.Message);
            }

            return Problems.Of(StatusCodes.Status503ServiceUnavailable, Problems.MediaUnavailable, "The download cannot be prepared", refused.Message);
        }

        await using MaskedClip? masked = taken;
        bool outputTaken = false;
        Stream Output()
        {
            outputTaken = true;
            return masked is null ? guarded : masked.Stream;
        }

        try
        {
            string asked = stream ?? "main";
            string other = SegmentReader.OtherStream(asked);
            StreamChoice choice = await segments.ChooseAsync(id, asked, start, end, context.RequestAborted).ConfigureAwait(false);
            chosen = choice.Stream;
            IReadOnlyList<Wire.Segment> listed = choice.Segments;

            string userId = context.SignedInUser()!.Id;
            ControlLog.ClipDownloadStarted(logger, userId, id, chosen, listed.Count);
            file = FileName(name, start, time.LocalTimeZone, chosen);
            ClipMp4Writer.Result result;
            MediaUnavailableException? unread = null;
            try
            {
                result = await ClipMp4Writer.WriteAsync(id, chosen, listed, start, end, segments, (_, _) => ValueTask.FromResult(Output()), context.RequestAborted).ConfigureAwait(false);
            }
            catch (MediaUnavailableException missing) when (missing.SegmentFileMissing && !outputTaken && !response.HasStarted && chosen != other)
            {
                // Nothing went out yet: the whole span may still come from the other stream, never a part of it from this one.
                // HasStarted is false exactly while no byte was written: the writer asks for the body only for its first kept
                // fragment, and the headers go out with that first write, so a clip that wrote nothing can still be answered whole.
                unread = missing;
                result = new ClipMp4Writer.Result(0, 0, []);
            }

            if (result.Fragments == 0 && chosen != other)
            {
                // The stream asked for lists segments but none could be read: the other is tried, if it kept any.
                IReadOnlyList<Wire.Segment> theirs = await segments.ListAsync(id, other, start, end, context.RequestAborted).ConfigureAwait(false);
                long span = (long)(end - start).TotalMilliseconds;
                if (unread is not null && SegmentReader.Covered(theirs, start, end) < span - (long)SegmentReader.WholeSlack.TotalMilliseconds)
                {
                    // A footage file of the stream asked for is gone, and the other does not keep the span whole either.
                    ExceptionDispatchInfo.Throw(unread);
                }

                if (theirs.Count > 0)
                {
                    // A new copy for the other stream: never one file of two streams.
                    if (masked is not null)
                    {
                        await masked.RenewAsync().ConfigureAwait(false);
                    }

                    chosen = other;
                    ControlLog.ClipDownloadStarted(logger, userId, id, chosen, theirs.Count);
                    file = FileName(name, start, time.LocalTimeZone, chosen);
                    result = await ClipMp4Writer.WriteAsync(id, chosen, theirs, start, end, segments, (_, _) => ValueTask.FromResult(Output()), context.RequestAborted).ConfigureAwait(false);
                }
            }

            written = result.Fragments;
            if (masked is not null && written > 0)
            {
                await masked.EncodeIntoAsync(context.RequestServices.GetRequiredService<ClipMasking>().Masker, guarded, context.RequestAborted).ConfigureAwait(false);
            }
            if (result.Rest.Count > 0)
            {
                // The file is the span up to the change; it is 200, not a refusal, so the log is where this is told.
                ControlLog.ClipEndedEarly(logger, id, chosen, Math.Max(0, (end.ToUnixTimeMilliseconds() - result.Rest[0].StartUnixMs) / 1000), result.Rest.Count);
            }

            if (result.OtherTracks > 0)
            {
                ControlLog.ClipTracksLeftOut(logger, id, result.OtherTracks);
            }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The browser went away; nobody reads an answer. Whether the audit row is written depends on whether anything was sent.
        }
        catch (PrivacyMasksChangedException) when (!response.HasStarted)
        {
            return Problems.Of(StatusCodes.Status503ServiceUnavailable, Problems.MediaUnavailable, "The camera's privacy masks changed", "A mask was drawn, moved or removed while the download was prepared. Ask for it again.");
        }
        catch (MediaRefusedException) when (!response.HasStarted)
        {
            return Problems.Invalid(new FieldError("from", "The recorder cannot answer for this range."));
        }
        catch (Exception error) when (error is MediaUnavailableException or MediaRefusedException or IOException or HttpRequestException or OperationCanceledException)
        {
            if (!response.HasStarted)
            {
                return AdoptionApi.MediaDown(context, error, "The footage could not be read. Try the download again in a moment.");
            }

            // Cut off after the first byte: the browser sees a download that did not finish.
            ControlLog.ClipDownloadBroken(logger, id, error.GetType().Name);
            context.Abort();
        }

        if (written == 0 && !response.HasStarted)
        {
            return context.RequestAborted.IsCancellationRequested ? Results.Empty : Problems.Missing("Footage of this time");
        }

        // Audited once the first byte has gone out, however the download ended; a browser that left before that took nothing.
        if (response.HasStarted)
        {
            UserRecord user = context.SignedInUser()!;
            context.Record(context.Audit(AuditActions.ClipDownloaded, $"{user.Name} downloaded a clip of {name}.", cameraId: id, target: name));
        }

        return Results.Empty;
    }

    /// <summary>
    /// The camera's name, the day and the time of the start in the box's zone: <c>front-gate-2026-10-13-080000.mp4</c>; a clip of
    /// the sub stream says so: <c>front-gate-2026-10-13-080000-sub.mp4</c>.
    /// </summary>
    internal static string FileName(string cameraName, DateTimeOffset start, TimeZoneInfo zone, string stream)
    {
        DateTimeOffset local = TimeZoneInfo.ConvertTime(start, zone);
        string suffix = stream == "sub" ? "-sub" : string.Empty;
        return $"{CasesApi.Slug(cameraName)}-{local.ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture)}{suffix}.mp4";
    }

    private static bool TrySpan(string? from, string? to, out DateTimeOffset start, out DateTimeOffset end, out IResult problem)
    {
        const DateTimeStyles Utc = DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal;
        end = default;
        if (!DateTimeOffset.TryParse(from, CultureInfo.InvariantCulture, Utc, out start) || !DateTimeOffset.TryParse(to, CultureInfo.InvariantCulture, Utc, out end))
        {
            problem = Problems.Invalid(new FieldError("from", "from and to must be times such as 2026-10-13T08:00:00Z."));
            return false;
        }

        if (start < Earliest)
        {
            problem = Problems.Invalid(new FieldError("from", "from must be in the year 2000 or later."));
            return false;
        }

        if (end <= start)
        {
            problem = Problems.Invalid(new FieldError("to", "to must be after from."));
            return false;
        }

        if (end - start > MaxSpan)
        {
            problem = Problems.Invalid(new FieldError("to", "A clip is at most 30 minutes long; add a longer span to a case instead."));
            return false;
        }

        problem = Results.Empty;
        return true;
    }
}
