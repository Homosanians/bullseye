using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Audio;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// Where a camera's video leaves the box (decision D6): coverage and the segment list from the
/// media core's index, and three relays, the live socket, the preview socket and the segment
/// file. The browser is let in by its session and the access decision for the camera in the
/// path, like every route; the media core is let in by a ticket for exactly that camera (or
/// preview), stream and use, valid for a minute (<see cref="MediaTickets"/>). The ticket goes
/// to the media core only, never to the browser, and nothing of the browser's request (its
/// cookies, <c>Origin</c>, <c>X-Forwarded-*</c>, any other header but <c>Range</c>) goes to the media core.
/// <para>
/// Every check that can refuse is made before a socket is accepted: the session and the decision
/// (401, 403), the camera and the stream (404), and the media core opening its side (503 when it
/// does not answer or refuses the ticket). A browser cannot read a refused upgrade's status, but
/// a socket that was accepted is a stream that exists: what the media core says after its own
/// upgrade (4004 when there is nothing to show yet) comes through as its close code.
/// </para>
/// <para>
/// WebSockets come as a GET over HTTP/1.1 and as a CONNECT over HTTP/2 (RFC 8441, which Chrome
/// uses whenever the server offers it); each socket route is mapped for both. The relay to the
/// media core is always HTTP/1.1.
/// </para>
/// </summary>
public static class VideoApi
{
    /// <summary>
    /// The longest range coverage answers, as <c>web/src/api/types.ts</c> says: a month, what a timeline shows and more.
    /// Finding footage further away is the footage routes' work, one search of the index however far back.
    /// </summary>
    public static readonly TimeSpan MaxRange = TimeSpan.FromDays(31);

    /// <summary>The most ranges one footage lookup answers; without a count it answers one.</summary>
    public const int MaxFootageCount = 10;

    /// <summary>
    /// The longest range the segment list answers. A player asks for ten minutes at a time and the timeline shows at
    /// most seven days; a whole year of one-minute segments would be some ten MB of answer, past what gRPC carries.
    /// </summary>
    public static readonly TimeSpan MaxSegmentsRange = TimeSpan.FromDays(8);

    private static readonly DateTimeOffset Earliest = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("devices/{id}/coverage", CoverageAsync)
            .WithName("GetCoverage").WithTags("Video")
            .RequireAccess(AccessAction.ViewRecordings).ServesFootage()
            .Produces<CoverageModel>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapGet("devices/{id}/footage/next", NextFootageAsync)
            .WithName("GetNextFootage").WithTags("Video")
            .RequireAccess(AccessAction.ViewRecordings).ServesFootage()
            .Produces<ListModel<TimeRangeModel>>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapGet("devices/{id}/footage/previous", PreviousFootageAsync)
            .WithName("GetPreviousFootage").WithTags("Video")
            .RequireAccess(AccessAction.ViewRecordings).ServesFootage()
            .Produces<ListModel<TimeRangeModel>>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapGet("devices/{id}/footage/extent", ExtentAsync)
            .WithName("GetFootageExtent").WithTags("Video")
            .RequireAccess(AccessAction.ViewRecordings).ServesFootage()
            .Produces<FootageExtentModel>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapGet("devices/{id}/segments", SegmentsAsync)
            .WithName("ListSegments").WithTags("Video")
            .RequireAccess(AccessAction.ViewRecordings).ServesFootage()
            .Produces<SegmentListModel>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        MapSocket(api, "devices/{id}/live/{stream}", LiveAsync, "WatchLive", AccessAction.ViewLive);
        MapSocket(api, "devices/{id}/live/{stream}/audio", AudioRelay.LiveAsync, "ListenLive", AccessAction.ViewLive);

        // The preview of a camera that is being adopted: its id is an adoption's, not a camera's, so
        // the decision is the one for adding a camera, never ViewLive (which would read it as a camera id).
        MapSocket(api, "adoptions/{id}/preview/{stream}", PreviewAsync, "WatchPreview", AccessAction.AddCamera);

        api.MapGet("devices/{id}/recordings/{stream}/{start:long}.mp4", RecordingAsync)
            .WithName("GetRecording").WithTags("Video")
            .RequireAccess(AccessAction.ViewRecordings).ServesFootage()
            .Produces(StatusCodes.Status200OK, contentType: "video/mp4")
            .Produces(StatusCodes.Status206PartialContent, contentType: "video/mp4")
            .Produces(StatusCodes.Status416RangeNotSatisfiable)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    private static void MapSocket(RouteGroupBuilder api, string pattern, Delegate handler, string name, AccessAction action)
    {
        api.MapGet(pattern, handler)
            .WithName(name).WithTags("Video")
            .RequireAccess(action)
            .Produces(StatusCodes.Status101SwitchingProtocols)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // The same socket over HTTP/2, where a WebSocket is an extended CONNECT. Not in the document: OpenAPI has no CONNECT.
        api.MapMethods(pattern, ["CONNECT"], handler)
            .RequireAccess(action)
            .ExcludeFromDescription();
    }

    private static async Task<IResult> CoverageAsync(string id, string? from, string? to, CameraStore cameras, IMediaCore media, CancellationToken cancellation)
    {
        if (!IsPlayable(id, cameras))
        {
            return Problems.Missing("The device");
        }

        if (!TryRange(from, to, MaxRange, out DateTimeOffset start, out DateTimeOffset end, out IResult? problem))
        {
            return problem;
        }

        try
        {
            Wire.CoverageReply reply = await media.GetCoverageAsync(new Wire.CoverageRequest { CameraId = id, FromUnixMs = start.ToUnixTimeMilliseconds(), ToUnixMs = end.ToUnixTimeMilliseconds() }, cancellation).ConfigureAwait(false);
            List<CoverageStreamModel> streams = [];
            foreach (Wire.StreamCoverage coverage in reply.Streams)
            {
                if (Role(coverage.Role) is { } role)
                {
                    streams.Add(new CoverageStreamModel(role, [.. coverage.Ranges.Select(range => new TimeRangeModel(Time(range.StartUnixMs), Time(range.EndUnixMs)))]));
                }
            }

            List<DropModel> drops = [];
            foreach (Wire.DroppedRange drop in reply.Drops)
            {
                // A drop without a range is an empty range, and one of no role is no stream's: both are skipped, as the contract says.
                if (Role(drop.Role) is { } role && drop.Range is { } range)
                {
                    drops.Add(new DropModel(role, Time(range.StartUnixMs), Time(range.EndUnixMs), Cause(drop.Cause)));
                }
            }

            return Results.Ok(new CoverageModel(streams, drops));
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

    private static async Task<IResult> SegmentsAsync(string id, string? stream, string? from, string? to, CameraStore cameras, IMediaCore media, CancellationToken cancellation)
    {
        if (!IsPlayable(id, cameras))
        {
            return Problems.Missing("The device");
        }

        if (stream is not ("main" or "sub"))
        {
            return Problems.Invalid(new FieldError("stream", "Must be main or sub."));
        }

        if (!TryRange(from, to, MaxSegmentsRange, out DateTimeOffset start, out DateTimeOffset end, out IResult? problem))
        {
            return problem;
        }

        try
        {
            Wire.SegmentsReply reply = await media.ListSegmentsAsync(
                // Playback plays what is indexed while the index is rebuilt after a restart, and is told the list may be incomplete.
                new Wire.SegmentsRequest { CameraId = id, Role = stream == "sub" ? Wire.StreamRole.Sub : Wire.StreamRole.Main, FromUnixMs = start.ToUnixTimeMilliseconds(), ToUnixMs = end.ToUnixTimeMilliseconds(), AcceptIncomplete = true },
                cancellation).ConfigureAwait(false);
            return Results.Ok(new SegmentListModel([.. reply.Segments.Select(segment => new RecordedSegmentModel(Time(segment.StartUnixMs), segment.DurationMs, segment.SizeBytes, segment.Open, AudioOf(segment)))], reply.IndexIncomplete));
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

    private static Task<IResult> NextFootageAsync(string id, string? stream, string? after, string? count, CameraStore cameras, IMediaCore media, CancellationToken cancellation) =>
        FootageAsync(id, stream, after, "after", count, cameras, (role, at, ranges) => media.GetNextFootageAsync(new Wire.NextFootageRequest { CameraId = id, Role = role, AfterUnixMs = at, Count = ranges }, cancellation));

    private static Task<IResult> PreviousFootageAsync(string id, string? stream, string? before, string? count, CameraStore cameras, IMediaCore media, CancellationToken cancellation) =>
        FootageAsync(id, stream, before, "before", count, cameras, (role, at, ranges) => media.GetPreviousFootageAsync(new Wire.PreviousFootageRequest { CameraId = id, Role = role, BeforeUnixMs = at, Count = ranges }, cancellation));

    /// <summary>
    /// The footage nearest a moment one way, as ranges oldest first: next from <c>after</c> on, or previous before
    /// <c>before</c>. One search of the media core's index however far the moment is from now, so it has no range cap.
    /// </summary>
    private static async Task<IResult> FootageAsync(string id, string? stream, string? moment, string field, string? count, CameraStore cameras, Func<Wire.StreamRole, long, int, Task<Wire.FootageReply>> ask)
    {
        if (!IsPlayable(id, cameras))
        {
            return Problems.Missing("The device");
        }

        if (stream is not ("main" or "sub"))
        {
            return Problems.Invalid(new FieldError("stream", "Must be main or sub."));
        }

        if (!TryMoment(moment, field, out DateTimeOffset at, out IResult? problem))
        {
            return problem;
        }

        int ranges = 1;
        if (count is not null && (!int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out ranges) || ranges is < 1 or > MaxFootageCount))
        {
            return Problems.Invalid(new FieldError("count", $"Must be a whole number from 1 to {MaxFootageCount.ToString(CultureInfo.InvariantCulture)}."));
        }

        try
        {
            Wire.FootageReply reply = await ask(stream == "sub" ? Wire.StreamRole.Sub : Wire.StreamRole.Main, at.ToUnixTimeMilliseconds(), ranges).ConfigureAwait(false);
            return Results.Ok(new ListModel<TimeRangeModel>([.. reply.Ranges.Select(range => new TimeRangeModel(Time(range.StartUnixMs), Time(range.EndUnixMs)))]));
        }
        catch (MediaUnavailableException)
        {
            return AdoptionApi.MediaDown();
        }
        catch (MediaRefusedException)
        {
            return Problems.Invalid(new FieldError(field, "The recorder cannot answer for this moment."));
        }
    }

    /// <summary>The oldest start and the newest end of each stream's footage of a camera; a stream without footage is not listed.</summary>
    private static async Task<IResult> ExtentAsync(string id, CameraStore cameras, IMediaCore media, CancellationToken cancellation)
    {
        if (!IsPlayable(id, cameras))
        {
            return Problems.Missing("The device");
        }

        try
        {
            Wire.ExtentReply reply = await media.GetExtentAsync(new Wire.ExtentRequest { CameraId = id }, cancellation).ConfigureAwait(false);
            List<StreamExtentModel> streams = [];
            foreach (Wire.StreamExtent extent in reply.Streams)
            {
                // One of no role is no stream's, and one without a range has no footage: both are skipped.
                if (Role(extent.Role) is { } role && extent.Range is { } range)
                {
                    streams.Add(new StreamExtentModel(role, Time(range.StartUnixMs), Time(range.EndUnixMs)));
                }
            }

            return Results.Ok(new FootageExtentModel(streams));
        }
        catch (MediaUnavailableException)
        {
            return AdoptionApi.MediaDown();
        }
        catch (MediaRefusedException)
        {
            return Problems.Invalid(new FieldError("id", "The recorder cannot answer for this camera."));
        }
    }

    private static async Task<IResult> LiveAsync(string id, string stream, HttpContext context, CameraStore cameras, IMediaCore media, MediaTickets tickets, KeyframeRequests keyframes, VideoMeasurements measurements, ViewAuditThrottle viewed, TimeProvider time, IHostApplicationLifetime lifetime, ILoggerFactory loggers)
    {
        if (!IsDevice(id, cameras) || stream is not ("main" or "sub"))
        {
            return Problems.Missing("The stream");
        }

        if (!context.WebSockets.IsWebSocketRequest)
        {
            return NotASocket();
        }

        // ?keyframe=1: the browser hands a picture over to this stream, and a keyframe now spares
        // it decoding a whole cached group (KeyframeRequests). Asked once per socket: a second
        // opening after a ticket reload waits for the same keyframe.
        long request = 0;
        bool asked = context.Request.Query["keyframe"] == "1" && keyframes.Ask(id, stream, out request);
        // A page that reopens its socket (a ticket reload, a camera that came back) is one view: one row per user, camera and stream in ten minutes.
        string watched = stream;
        if (context.SignedInUser() is { } viewer && viewed.ShouldWrite(viewer.Id, id, string.Concat("live:", watched), time.GetUtcNow()))
        {
            context.Record(AuditActions.LiveViewed, $"{viewer.Name} watched {cameras.Find(id)?.Name ?? id}, {watched} stream, live.", id);
        }

        var relay = new SocketRelay("live", id, id, stream, MediaTicket.UseLive, (ticket, cancellation) => media.OpenLiveAsync(id, stream, ticket, asked, cancellation))
        {
            // The media core's description says whether the keyframe came: how the camera is judged.
            Described = asked ? description => Heard(keyframes, id, stream, request, description) : null,
        };
        return await RelayAsync(context, relay, tickets, measurements, time, loggers, lifetime.ApplicationStopping).ConfigureAwait(false);
    }

    private static void Heard(KeyframeRequests keyframes, string id, string stream, long request, ReadOnlySpan<byte> description)
    {
        if (KeyframeRequests.ReadDescription(description) is { } heard)
        {
            keyframes.Heard(id, stream, heard, request);
        }
    }

    private static async Task<IResult> PreviewAsync(string id, string stream, HttpContext context, AdoptionService adoptions, IMediaCore media, MediaTickets tickets, VideoMeasurements measurements, TimeProvider time, IHostApplicationLifetime lifetime, ILoggerFactory loggers)
    {
        if (stream is not ("main" or "sub") || adoptions.Preview(id) is not { } preview)
        {
            return Problems.Missing("The preview");
        }

        // A camera with one stream has a main preview only; the wizard asks for main then.
        if (stream == "sub" && adoptions.Find(id)?.Roles.OneStream == true)
        {
            return Problems.Missing("The preview");
        }

        if (!context.WebSockets.IsWebSocketRequest)
        {
            return NotASocket();
        }

        // Closed with 1001 when the adoption ends (cancelled, confirmed, expired, pushed out) or the host stops.
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(preview.Ended, lifetime.ApplicationStopping);
        string previewId = preview.PreviewId;
        var relay = new SocketRelay("preview", null, "adoption " + id, stream, MediaTicket.UsePreview, (ticket, cancellation) => media.OpenPreviewAsync(previewId, stream, ticket, cancellation)) { Target = previewId };
        return await RelayAsync(context, relay, tickets, measurements, time, loggers, ending.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// A segment file in one of D19's views: <c>tracks</c>, <c>audio</c> and <c>after</c> are checked here and the media
    /// core asked with a query built from them; its <c>Bullseye-Fragments</c> (and <c>Bullseye-Audio: silent</c> on a silent track) comes back with the bytes. Recorded audio is
    /// footage like the picture (D12): the route's <c>ViewRecordings</c> covers both.
    /// </summary>
    private static Task<IResult> RecordingAsync(string id, string stream, long start, string? tracks, string? audio, string? after, HttpContext context, CameraStore cameras, ViewAuditThrottle viewed, TimeProvider time)
    {
        if (!IsPlayable(id, cameras) || stream is not ("main" or "sub") || start < 0)
        {
            return Task.FromResult(Problems.Missing("The recording"));
        }

        if (!RecordingView.TryParse(tracks, audio, after, out RecordingView? view))
        {
            return Task.FromResult(Problems.Invalid(new FieldError("audio", "The view must be tracks=video, or tracks=all with audio=pass or audio=<codec>@<rate>/<channels> and, with a format, after=<n>.")));
        }

        // As many files at once as the session may have; a request with no session has no place to count against, and is turned away.
        return RecordingRelay.RelayAsync(context, id, stream, start, SessionMiddleware.SessionToken(context), context.SignedInUser()?.Name ?? "-", () =>
        {
            // One row per user, camera and stream in ten minutes, not one per segment (D18).
            if (context.SignedInUser() is { } viewer && viewed.ShouldWrite(viewer.Id, id, stream, time.GetUtcNow()))
            {
                context.Record(AuditActions.PlaybackViewed, $"{viewer.Name} played back {cameras.PlayableName(id) ?? id}, {stream} stream.", id);
            }
        }, view);
    }

    /// <summary>A listed segment's audio, or null when the media core says it has none.</summary>
    private static SegmentAudioModel? AudioOf(Wire.Segment segment) =>
        string.IsNullOrEmpty(segment.AudioCodec) ? null : new SegmentAudioModel(segment.AudioCodec, segment.AudioSampleRate, segment.AudioChannels, segment.HasAudioExpiredUnixMs);

    internal static async Task<IResult> RelayAsync(HttpContext context, SocketRelay relay, MediaTickets tickets, VideoMeasurements measurements, TimeProvider time, ILoggerFactory loggers, CancellationToken ending)
    {
        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        WebSocket upstream;
        try
        {
            upstream = await OpenAsync(relay, tickets, measurements, context.RequestAborted).ConfigureAwait(false);
        }
        catch (MediaUnavailableException)
        {
            measurements.Refused(relay.Kind, "core_unavailable");
            return AdoptionApi.MediaDown();
        }
        catch (MediaStreamRefusedException refused) when (refused.Status == StatusCodes.Status401Unauthorized)
        {
            measurements.Refused(relay.Kind, "ticket_refused");
            ControlLog.TicketRefused(logger, relay.Kind, relay.Logged, relay.Stream);
            return AdoptionApi.MediaDown();
        }
        catch (MediaStreamRefusedException refused)
        {
            measurements.Refused(relay.Kind, "core_status");
            ControlLog.VideoRefused(logger, relay.Kind, relay.Logged, relay.Stream, refused.Status);
            return refused.Status == StatusCodes.Status404NotFound ? Problems.Missing("The stream") : AdoptionApi.MediaDown();
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            return Results.Empty;
        }

        using (upstream)
        {
            WebSocket browser;
            try
            {
                browser = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
            }
            catch
            {
                upstream.Abort();
                throw;
            }

            using (browser)
            {
                ControlLog.VideoStarted(logger, context.SignedInUser()?.Name ?? "-", relay.Kind, relay.Logged, relay.Stream);
                measurements.SocketOpened(relay.Kind, relay.Stream, relay.Camera);
                RelayOutcome outcome = default;
                try
                {
                    // A socket lives no longer than the session that opened it: sign-out, a password change and expiry end it.
                    using var session = new SessionWatch(context.RequestServices.GetRequiredService<AccountStore>(), SessionMiddleware.SessionToken(context), time);

                    // Live sockets are counted for the stats overlay; a preview socket belongs to no camera.
                    RelaySocketStats? stats = null;
                    using IDisposable? registration = relay.Camera is { } camera && relay.Kind == "live" ? context.RequestServices.GetRequiredService<RelayRegistry>().Open(camera, relay.Stream, out stats) : null;
                    outcome = await VideoRelay.PumpAsync(browser, upstream, time, relay.Described, context.RequestAborted, ending, session.Ended, stats).ConfigureAwait(false);
                }
                finally
                {
                    measurements.SocketEnded(relay.Kind, relay.Stream, relay.Camera, outcome);
                    ControlLog.VideoEnded(logger, relay.Kind, relay.Logged, relay.Stream, outcome.End, outcome.Code);
                }
            }
        }

        return Results.Empty;
    }

    private static async Task<WebSocket> OpenAsync(SocketRelay relay, MediaTickets tickets, VideoMeasurements measurements, CancellationToken cancellation)
    {
        try
        {
            return await relay.Open(tickets.Issue(relay.Target, relay.TicketStream, relay.Use), cancellation).ConfigureAwait(false);
        }
        catch (MediaStreamRefusedException refused) when (refused.Status == StatusCodes.Status401Unauthorized && Reload(tickets, measurements))
        {
            return await relay.Open(tickets.Issue(relay.Target, relay.TicketStream, relay.Use), cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>After the media core refused a ticket: true when the key was read again and differs, so one more try may succeed.</summary>
    internal static bool Reload(MediaTickets tickets, VideoMeasurements measurements)
    {
        ReloadOutcome outcome = tickets.ReloadAfterRefusal();
        if (outcome.Reloaded)
        {
            measurements.KeyReloaded();
        }

        return outcome.Changed;
    }

    internal static IResult NotASocket() =>
        Problems.Of(StatusCodes.Status400BadRequest, Problems.Validation, "This address is a WebSocket");

    internal static bool IsDevice(string id, CameraStore cameras) => CameraIds.IsCanonical(id) && cameras.Find(id) is not null;

    /// <summary>
    /// Whether recordings may be read by this id: an existing camera, or a deleted one whose footage is kept (its retired id).
    /// For the playback and export routes only; live, PTZ, talk and settings ask <see cref="IsDevice"/>.
    /// </summary>
    internal static bool IsPlayable(string id, CameraStore cameras) => CameraIds.IsCanonical(id) && cameras.PlayableName(id) is not null;

    private static bool TryMoment(string? value, string field, out DateTimeOffset at, out IResult problem)
    {
        const DateTimeStyles Utc = DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal;
        if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, Utc, out at))
        {
            problem = Problems.Invalid(new FieldError(field, $"{field} must be a time such as 2026-10-13T08:00:00Z."));
            return false;
        }

        if (at < Earliest)
        {
            problem = Problems.Invalid(new FieldError(field, $"{field} must be in the year 2000 or later."));
            return false;
        }

        problem = Results.Empty;
        return true;
    }

    private static bool TryRange(string? from, string? to, TimeSpan longest, out DateTimeOffset start, out DateTimeOffset end, out IResult problem)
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

        if (end - start > longest)
        {
            string days = longest.TotalDays.ToString(CultureInfo.InvariantCulture);
            problem = Problems.Invalid(new FieldError("to", $"The range is too long: this list answers at most {days} days at a time; ask for a shorter range."));
            return false;
        }

        problem = Results.Empty;
        return true;
    }

    /// <summary>main or sub; null for a role the contract does not name (the reader skips the entry, never reads it as main).</summary>
    private static string? Role(Wire.StreamRole role) => role switch
    {
        Wire.StreamRole.Main => "main",
        Wire.StreamRole.Sub => "sub",
        _ => null,
    };

    /// <summary>The web's names (<c>DROP_CAUSES</c>). Unspecified is a media core older than the field, whose drops were all of a disk too slow.</summary>
    private static string Cause(Wire.DropCause cause) => cause switch
    {
        Wire.DropCause.Unspecified => "writerBehind",
        Wire.DropCause.StorageFailure => "storageFailure",
        Wire.DropCause.WriterBehind => "writerBehind",
        Wire.DropCause.GroupRefused => "groupRefused",
        Wire.DropCause.GroupOversize => "groupOversize",
        Wire.DropCause.LoneKeyframe => "loneKeyframe",
        _ => Enum.IsDefined(cause) ? JsonNamingPolicy.CamelCase.ConvertName(cause.ToString()) : "unknown",
    };

    private static DateTimeOffset Time(long unixMs) => DateTimeOffset.FromUnixTimeMilliseconds(unixMs);

    /// <summary>
    /// One socket to relay: its kind, the camera it is tagged with (none for a preview), the
    /// media core's id and stream for the ticket, and how its side is opened with a ticket.
    /// </summary>
    internal sealed record SocketRelay(string Kind, string? Camera, string Logged, string Stream, string Use, Func<string, CancellationToken, Task<WebSocket>> Open)
    {
        /// <summary>The id the ticket names: the camera's, or the preview's.</summary>
        public string Target { get; init; } = Camera ?? string.Empty;

        /// <summary>The stream the ticket names: the stream, or for its audio the stream with the route's <c>/audio</c> part (D12).</summary>
        public string TicketStream { get; init; } = Stream;

        /// <summary>Shown the media core's first text message, the stream's description, as it passes; null to look at nothing.</summary>
        public VideoRelay.Described? Described { get; init; }
    }
}
