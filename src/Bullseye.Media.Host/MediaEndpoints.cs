using System.Diagnostics.Metrics;
using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Storage;
using Bullseye.Security;
using Microsoft.Data.Sqlite;
using Microsoft.Net.Http.Headers;

namespace Bullseye.Media.Host;

/// <summary>
/// Video out of the media core (decisions D6, D7, D8): live over WebSocket and segment files over HTTP, on the
/// listener the control plane's gRPC calls use, which takes no caller without the shared identity's certificate. The
/// media core does not know users: each request carries a ticket the control plane signed (<c>Authorization: Bearer</c>),
/// naming one camera (or preview), one stream and one use, for a minute. A request whose route says anything else is
/// 401, before any upgrade. The control host relays these to the browser (Task 28) and passes their statuses and close
/// codes through.
/// <list type="bullet">
/// <item><c>GET /live/{camera}/{stream}</c>: a configured camera's stream, ticket use <c>live</c>. With
/// <c>?keyframe=asked</c> the control plane says it has just asked the camera for a keyframe: a viewer whose cached
/// group is long waits a moment for it (<see cref="LiveStart"/>).</item>
/// <item><c>GET /preview/{id}/{stream}</c>: a stream of a preview of the wizard, ticket use <c>preview</c>. Kept apart
/// from the cameras' route: a preview id may be spelled like a camera id, and neither ever falls through to the other.</item>
/// <item><c>GET /recordings/{camera}/{stream}/{startMs}</c>: the segment that starts at that Unix millisecond, ticket
/// use <c>recordings</c>; <c>video/mp4</c> with single-range support.</item>
/// </list>
/// </summary>
public static class MediaEndpoints
{
    /// <summary>How long one message to a live viewer may take to send before the viewer is given up on.</summary>
    public static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// A stream whose newest frame is older than this (or than three frame intervals, for a slow camera) is not offered
    /// to a new viewer: it would show "live" over a picture that no longer moves. The viewer is told 4004 and asks again.
    /// </summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(5);

    /// <summary>How long a viewer that is turned away is given to answer the close.</summary>
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(2);

    private const int CopyBufferBytes = 64 * 1024;

    /// <summary>What a closed segment may be kept as in a cache: it never changes again (the open one is <c>no-store</c>).</summary>
    public const string ClosedCacheControl = "private, max-age=3600";

    public static void Map(IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapGet("/live/{camera}/{stream}", context => LiveAsync(context, preview: false));
        app.MapGet("/preview/{camera}/{stream}", context => LiveAsync(context, preview: true));
        app.MapGet("/recordings/{camera}/{stream}/{startMs}", RecordingAsync);
        StillEndpoint.Map(app);
        AudioEndpoints.Map(app);
    }

    private static async Task LiveAsync(HttpContext context, bool preview)
    {
        string camera = (string)context.Request.RouteValues["camera"]!;
        string stream = (string)context.Request.RouteValues["stream"]!;
        if (!SegmentPath.IsValidCameraId(camera) || !TryRole(stream, out StreamRole role))
        {
            await ProblemAsync(context, StatusCodes.Status404NotFound, "There is no such stream.").ConfigureAwait(false);
            return;
        }

        IServiceProvider services = context.RequestServices;
        if (!Allowed(context, services.GetRequiredService<MediaTicketSigner>(), camera, stream, preview ? MediaTicket.UsePreview : MediaTicket.UseLive))
        {
            await ProblemAsync(context, StatusCodes.Status401Unauthorized, "The media ticket is missing, expired or for something else.").ConfigureAwait(false);
            return;
        }

        if (!context.WebSockets.IsWebSocketRequest)
        {
            await ProblemAsync(context, StatusCodes.Status400BadRequest, "Live video is served over a WebSocket.").ConfigureAwait(false);
            return;
        }

        StreamPipeline? pipeline = preview
            ? services.GetRequiredService<PreviewStreams>().Find(camera, role)
            : services.GetRequiredService<MediaCore>().Streams.FirstOrDefault(candidate => candidate.CameraId == camera && candidate.Role == role);
        ILogger logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host");
        VideoMetrics? metrics = services.GetService<VideoMetrics>();
        string kind = preview ? "preview" : "camera";

        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        (LiveSubscription? subscription, string? refusal) = Subscribe(pipeline);
        if (subscription is null)
        {
            // No such stream, nothing to start from yet, a picture that stopped moving, or no room: the viewer asks again shortly.
            HostLog.LiveNotStarted(logger, kind, camera, stream, refusal!);
            metrics?.Ended(kind, LiveSession.CloseNoStream);
            await TurnAwayAsync(socket).ConfigureAwait(false);
            return;
        }

        // The host stops: viewers are closed with 1001 before the streams close under them.
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(
            context.RequestAborted,
            services.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? CancellationToken.None);
        // The control plane asked the camera for a keyframe for this viewer (ONVIF SetSynchronizationPoint): worth a short wait.
        LiveStart? start = !preview && context.Request.Query["keyframe"] == "asked"
            ? new LiveStart(services.GetService<TimeProvider>() ?? TimeProvider.System) { KeyframeAsked = true }
            : null;
        using (subscription)
        {
            LiveSessionOutcome outcome = await LiveSession.RunAsync(socket, subscription, stopping.Token, SendTimeout, start).ConfigureAwait(false);
            metrics?.Ended(kind, outcome.CloseCode);
            if (outcome.Fault is { } fault)
            {
                HostLog.LiveFailed(logger, fault, kind, camera, stream, outcome.CloseCode);
            }
            else
            {
                HostLog.LiveEnded(logger, kind, camera, stream, outcome.CloseCode, outcome.ViewerGone);
            }
        }
    }

    /// <summary>A place in the stream to start a viewer from, or why there is none.</summary>
    private static (LiveSubscription? Subscription, string? Refusal) Subscribe(StreamPipeline? pipeline)
    {
        if (pipeline is null)
        {
            return (null, "no such stream runs");
        }

        if (pipeline.SinceLastFrame is not { } since)
        {
            return (null, "no frame has come yet");
        }

        // A camera of one frame in 16 s is not stale between its frames; nothing is fresh past the silence timeout.
        double? fps = pipeline.Meter.Read().FramesPerSecond;
        TimeSpan limit = fps is > 0 ? TimeSpan.FromSeconds(Math.Max(StaleAfter.TotalSeconds, 3 / fps.Value)) : StaleAfter;
        if (limit > pipeline.SilenceTimeout)
        {
            limit = pipeline.SilenceTimeout;
        }

        if (since > limit)
        {
            return (null, "the newest frame is too old");
        }

        LiveSubscription? subscription = pipeline.Hub.Subscribe();
        return subscription is null ? (null, "no keyframe to start from yet, or every place is taken") : (subscription, null);
    }

    /// <summary>Closes with <paramref name="code"/> (4004 unless told otherwise) and waits a little for the answer. A viewer that has gone already is let be.</summary>
    internal static async Task TurnAwayAsync(WebSocket socket, int code = LiveSession.CloseNoStream)
    {
        using var timeout = new CancellationTokenSource(CloseTimeout);
        try
        {
            await socket.CloseAsync((WebSocketCloseStatus)code, statusDescription: null, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException)
        {
        }
    }

    private static async Task RecordingAsync(HttpContext context)
    {
        string camera = (string)context.Request.RouteValues["camera"]!;
        string stream = (string)context.Request.RouteValues["stream"]!;
        string start = (string)context.Request.RouteValues["startMs"]!;
        if (!SegmentPath.IsValidCameraId(camera)
            || !TryRole(stream, out StreamRole role)
            || !long.TryParse(start, NumberStyles.None, CultureInfo.InvariantCulture, out long startMs)
            || startMs > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
        {
            await ProblemAsync(context, StatusCodes.Status404NotFound, "There is no such segment.").ConfigureAwait(false);
            return;
        }

        IServiceProvider services = context.RequestServices;
        if (!Allowed(context, services.GetRequiredService<MediaTicketSigner>(), camera, stream, MediaTicket.UseRecordings))
        {
            await ProblemAsync(context, StatusCodes.Status401Unauthorized, "The media ticket is missing, expired or for something else.").ConfigureAwait(false);
            return;
        }

        VideoMetrics? metrics = services.GetService<VideoMetrics>();
        if (services.GetRequiredService<MediaCore>().Index is not { } index)
        {
            metrics?.Served(StatusCodes.Status503ServiceUnavailable);
            await ProblemAsync(context, StatusCodes.Status503ServiceUnavailable, "The recorder keeps no index of its recordings.").ConfigureAwait(false);
            return;
        }

        IndexedSegment? segment;
        Stream? file;
        try
        {
            segment = index.Find(new SegmentId(camera, role, DateTimeOffset.FromUnixTimeMilliseconds(startMs)));

            // The row's own id: the index names it to the millisecond, as the file is named.
            file = segment is null ? null : services.GetRequiredService<ISegmentStore>().OpenRead(segment.Id);
        }
        catch (Exception error) when (error is SegmentStoreException or SqliteException or IOException or UnauthorizedAccessException)
        {
            HostLog.SegmentUnavailable(services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host"), error, camera, stream, startMs);
            metrics?.Served(StatusCodes.Status503ServiceUnavailable);
            await ProblemAsync(context, StatusCodes.Status503ServiceUnavailable, "The recordings could not be read just now; try again.").ConfigureAwait(false);
            return;
        }

        if (segment is null || file is null)
        {
            // A row whose file is not there is answered and kept: the store says null for a path it may not follow or
            // a share that briefly lists nothing, not only for a file that is gone. Retention clears rows of removed files.
            metrics?.Served(StatusCodes.Status404NotFound);
            await ProblemAsync(context, StatusCodes.Status404NotFound, "The recording is not there any more: retention may have removed it.").ConfigureAwait(false);
            return;
        }

        // The index knows how many bytes are whole fragments; a segment being written may already hold more.
        await using var body = new BoundedReadStream(file, segment.SizeBytes);
        await ServeAsync(context, body, segment.Open, metrics, error => HostLog.SegmentUnavailable(services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host"), error, camera, stream, startMs)).ConfigureAwait(false);
    }

    /// <summary>
    /// The file, whole (200) or from a byte on (206 for one range, <c>bytes=N-</c> or <c>bytes=N-M</c>); 416 for a range
    /// that starts at or past its end, which for the open segment means nothing new yet. Anything else in the Range
    /// header is ignored and the whole file served. Copied in pieces as the client takes them, never held whole.
    /// </summary>
    internal static async Task ServeAsync(HttpContext context, Stream body, bool open, VideoMetrics? metrics, Action<Exception> unreadable)
    {
        HttpResponse response = context.Response;

        // A player that holds enough stops reading, for as long as it is paused (it relies on that backpressure through the
        // relay). Kestrel's least response rate would cut such a response after a few seconds: not for these.
        if (context.Features.Get<Microsoft.AspNetCore.Server.Kestrel.Core.Features.IHttpMinResponseDataRateFeature>() is { } rate)
        {
            rate.MinDataRate = null;
        }

        long length = body.Length;
        response.Headers.AcceptRanges = "bytes";
        response.Headers.CacheControl = open ? "no-store" : ClosedCacheControl;
        (long From, long To)? range = RangeOf(context.Request.Headers.Range.ToString(), length, out bool unsatisfiable);
        if (unsatisfiable)
        {
            metrics?.Served(StatusCodes.Status416RangeNotSatisfiable);
            response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
            response.Headers.ContentRange = $"bytes */{length.ToString(CultureInfo.InvariantCulture)}";
            response.ContentLength = 0;
            return;
        }

        long from = range?.From ?? 0;
        long to = range?.To ?? length - 1;
        response.StatusCode = range is null ? StatusCodes.Status200OK : StatusCodes.Status206PartialContent;
        if (range is not null)
        {
            response.Headers.ContentRange = string.Create(CultureInfo.InvariantCulture, $"bytes {from}-{to}/{length}");
        }

        response.ContentType = "video/mp4";
        response.ContentLength = to - from + 1;
        metrics?.Served(response.StatusCode);
        body.Position = from;
        byte[] buffer = new byte[CopyBufferBytes];
        long left = to - from + 1;
        CancellationToken aborted = context.RequestAborted;
        while (left > 0)
        {
            // Asked each pass: once the client has gone, Kestrel lets a write finish without a word, and a read
            // need not look at the token, so without this the rest of the file would be read for nobody.
            if (aborted.IsCancellationRequested)
            {
                return;
            }

            int read;
            try
            {
                read = await body.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), aborted).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (aborted.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SegmentStoreException)
            {
                // The status is sent already: the client sees a short body, and asks again.
                unreadable(error);
                context.Abort();
                return;
            }

            if (read == 0)
            {
                // The file is shorter than the index said (a power cut after a report): the client sees a short body.
                context.Abort();
                return;
            }

            try
            {
                // The pipe says at once that its reader has gone (the client left), where RequestAborted is raised a
                // moment later from the thread pool, and a loop that is not slowed by the disk can read a good deal of the file in that moment.
                System.IO.Pipelines.FlushResult written = await response.BodyWriter.WriteAsync(buffer.AsMemory(0, read), aborted).ConfigureAwait(false);
                if (written.IsCompleted || written.IsCanceled)
                {
                    return;
                }
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException)
            {
                // The client went away (the abort can surface here before RequestAborted says so): nothing more is read.
                return;
            }

            left -= read;
        }
    }

    /// <summary>One range of <paramref name="header"/> within <paramref name="length"/>; null for none or one this does not serve.</summary>
    internal static (long From, long To)? RangeOf(string header, long length, out bool unsatisfiable)
    {
        unsatisfiable = false;
        const string Prefix = "bytes=";
        if (!header.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) || header.Contains(',', StringComparison.Ordinal))
        {
            return null;
        }

        string spec = header[Prefix.Length..].Trim();
        int dash = spec.IndexOf('-', StringComparison.Ordinal);
        if (dash <= 0 || !long.TryParse(spec.AsSpan(0, dash), NumberStyles.None, CultureInfo.InvariantCulture, out long from))
        {
            return null;
        }

        long to = length - 1;
        ReadOnlySpan<char> end = spec.AsSpan(dash + 1);
        if (!end.IsEmpty)
        {
            if (!long.TryParse(end, NumberStyles.None, CultureInfo.InvariantCulture, out long last) || last < from)
            {
                return null;
            }

            to = Math.Min(last, length - 1);
        }

        if (from >= length)
        {
            unsatisfiable = true;
            return null;
        }

        return (from, to);
    }

    internal static bool TryRole(string name, out StreamRole role)
    {
        role = name == "sub" ? StreamRole.Sub : StreamRole.Main;
        return name is "main" or "sub";
    }

    /// <summary>Bound to exactly this camera (or preview), stream and use, unexpired, by the signer's clock.</summary>
    internal static bool Allowed(HttpContext context, MediaTicketSigner tickets, string camera, string stream, string use)
    {
        const string Bearer = "Bearer ";
        string header = context.Request.Headers.Authorization.ToString();
        return header.StartsWith(Bearer, StringComparison.Ordinal) && tickets.TryRead(header[Bearer.Length..], camera, stream, use, out _);
    }

    /// <summary>A problem detail (RFC 9457) in plain words that name nothing of the request.</summary>
    internal static async Task ProblemAsync(HttpContext context, int status, string title)
    {
        HttpResponse response = context.Response;
        response.StatusCode = status;
        response.ContentType = "application/problem+json";
        response.Headers.CacheControl = "no-store";
        using var buffer = new MemoryStream();
        await using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("type", "about:blank");
            json.WriteString("title", title);
            json.WriteNumber("status", status);
            json.WriteEndObject();
        }

        response.ContentLength = buffer.Length;
        await response.Body.WriteAsync(buffer.GetBuffer().AsMemory(0, (int)buffer.Length), context.RequestAborted).ConfigureAwait(false);
    }
}

/// <summary>What the video endpoints served, on the core's meter: live sessions by how they ended and segment answers by status.</summary>
public sealed class VideoMetrics
{
    private readonly Counter<long> _live;
    private readonly Counter<long> _files;
    private readonly Counter<long> _stills;

    public VideoMetrics(Meter meter)
    {
        ArgumentNullException.ThrowIfNull(meter);
        _stills = meter.CreateCounter<long>("bullseye.search.stills.core_responses", unit: "{response}", description: "Answers to requests for the bytes of a still that carried a good ticket, by status.");
        _live = meter.CreateCounter<long>("bullseye.video.live.sessions", unit: "{session}", description: "Live viewers that ended or were turned away, by kind (camera, preview or audio) and close code (4004: turned away; 4005: an audio codec not served).");
        _files = meter.CreateCounter<long>("bullseye.video.recordings.responses", unit: "{response}", description: "Answers to requests for segment files that carried a good ticket, by status.");
    }

    internal void Ended(string kind, int code) =>
        _live.Add(1, new KeyValuePair<string, object?>("kind", kind), new KeyValuePair<string, object?>("code", code));

    internal void Served(int status) => _files.Add(1, new KeyValuePair<string, object?>("status", status));

    internal void StillAnswered(int status) => _stills.Add(1, new KeyValuePair<string, object?>("status", status));
}
