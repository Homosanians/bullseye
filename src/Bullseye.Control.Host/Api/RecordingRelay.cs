using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Security;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// The relay of one segment file from the media core to the browser, for every route that serves one: a signed-in user's
/// (<c>devices/{id}/recordings/…</c>) and a share link's (<c>shared/clips/{clipId}/recordings/…</c>). The route has made its own
/// checks (who asks, which camera, which segment); this holds the rest: the per-requester limit of files at once, the ticket to the
/// media core, the copy and what is measured, logged and audited.
/// </summary>
public static class RecordingRelay
{
    /// <summary>Relays the segment of <paramref name="cameraId"/>'s <paramref name="stream"/> that starts at <paramref name="start"/>.</summary>
    /// <param name="limitKey">Whose files are counted against <see cref="RecordingRelayLimit.PerSession"/>; null is turned away with 429, as a request with no place to count against.</param>
    /// <param name="who">Who asked, for the log line: a user's name, or <c>share</c>.</param>
    /// <param name="opened">Called once the media core has the file, before the first byte: the route's audit.</param>
    /// <param name="view">One of D19's views (Phase 1e), or null for the default one: the video only.</param>
    public static async Task<IResult> RelayAsync(HttpContext context, string cameraId, string stream, long start, string? limitKey, string who, Action opened, RecordingView? view = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(cameraId);
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(who);
        ArgumentNullException.ThrowIfNull(opened);
        IServiceProvider services = context.RequestServices;
        IMediaCore media = services.GetRequiredService<IMediaCore>();
        MediaTickets tickets = services.GetRequiredService<MediaTickets>();
        RecordingRelayLimit limit = services.GetRequiredService<RecordingRelayLimit>();
        VideoMeasurements measurements = services.GetRequiredService<VideoMeasurements>();
        ILogger logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.ApiCategory);

        using IDisposable? place = limitKey is not null ? limit.TryEnter(limitKey) : null;
        if (place is null)
        {
            measurements.Refused("recording", "too_many_recordings");
            ControlLog.RecordingsBusy(logger, RecordingRelayLimit.PerSession);
            context.Response.Headers.RetryAfter = "1";
            return Problems.Of(StatusCodes.Status429TooManyRequests, Problems.TooManyRecordings, "Too many recordings are being read at once", "Wait for one to finish, then ask again.");
        }

        // The one header of the browser's that is passed on.
        string? range = context.Request.Headers.Range.Count > 0 ? context.Request.Headers.Range.ToString() : null;
        HttpResponseMessage? upstream = null;
        try
        {
            upstream = await GetSegmentAsync(media, tickets, measurements, cameraId, stream, start, range, view, context.RequestAborted).ConfigureAwait(false);
            int status = (int)upstream.StatusCode;
            switch (status)
            {
                case StatusCodes.Status200OK or StatusCodes.Status206PartialContent or StatusCodes.Status416RangeNotSatisfiable:
                    measurements.RecordingOpened();
                    opened();
                    try
                    {
                        CopyEnd end = await VideoRelay.CopyAsync(upstream, context.Response, context.RequestAborted, measurements.RecordingRelayed).ConfigureAwait(false);
                        if (end == CopyEnd.CoreBroke)
                        {
                            ControlLog.RecordingBroken(logger, cameraId, stream, start);
                        }
                    }
                    finally
                    {
                        measurements.RecordingEnded();
                    }

                    measurements.RecordingAnswered(status);
                    ControlLog.RecordingServed(logger, cameraId, stream, start, status, who);
                    return Results.Empty;
                case StatusCodes.Status404NotFound:
                    // Retention removed the file, or the index never had it: the web says so.
                    measurements.RecordingAnswered(status);
                    ControlLog.RecordingServed(logger, cameraId, stream, start, status, who);
                    return Problems.Missing("The recording");
                case StatusCodes.Status415UnsupportedMediaType:
                    // The view asked for audio in a format the media core cannot make of this segment (D19).
                    measurements.RecordingAnswered(status);
                    ControlLog.RecordingServed(logger, cameraId, stream, start, status, who);
                    return Problems.Of(status, Problems.AudioFormatUnavailable, "The recording's audio cannot be played in that format", "Play it without sound, or in a format Bullseye can make of it.");
                case StatusCodes.Status401Unauthorized:
                    // The relay's ticket, not the browser's session: the browser is told the recorder does not answer.
                    measurements.Refused("recording", "ticket_refused");
                    ControlLog.TicketRefused(logger, "playback", cameraId, stream);
                    measurements.RecordingAnswered(StatusCodes.Status503ServiceUnavailable);
                    return AdoptionApi.MediaDown();
                default:
                    if (status != StatusCodes.Status503ServiceUnavailable)
                    {
                        measurements.Refused("recording", "core_status");
                        ControlLog.VideoRefused(logger, "playback", cameraId, stream, status);
                    }

                    measurements.RecordingAnswered(StatusCodes.Status503ServiceUnavailable);
                    return AdoptionApi.MediaDown();
            }
        }
        catch (MediaUnavailableException)
        {
            measurements.Refused("recording", "core_unavailable");
            measurements.RecordingAnswered(StatusCodes.Status503ServiceUnavailable);
            return AdoptionApi.MediaDown();
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The browser went away before the media core answered; nobody reads an answer.
            return Results.Empty;
        }
        finally
        {
            // Lets go of the media core's answer: a body not read to its end drops that connection.
            upstream?.Dispose();
        }
    }

    /// <summary>The segment with a fresh ticket, asked once more with a ticket of a key read again when the media core refused the first.</summary>
    private static async Task<HttpResponseMessage> GetSegmentAsync(IMediaCore media, MediaTickets tickets, VideoMeasurements measurements, string id, string stream, long start, string? range, RecordingView? view, CancellationToken cancellation)
    {
        HttpResponseMessage first = await media.GetSegmentAsync(id, stream, start, tickets.Issue(id, stream, MediaTicket.UseRecordings), range, view, cancellation).ConfigureAwait(false);
        if (first.StatusCode != System.Net.HttpStatusCode.Unauthorized || !VideoApi.Reload(tickets, measurements))
        {
            return first;
        }

        first.Dispose();
        return await media.GetSegmentAsync(id, stream, start, tickets.Issue(id, stream, MediaTicket.UseRecordings), range, view, cancellation).ConfigureAwait(false);
    }
}
