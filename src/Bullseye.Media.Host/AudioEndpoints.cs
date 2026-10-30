using System.Globalization;
using System.Net.WebSockets;
using Bullseye.Media.Audio;
using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using Bullseye.Media.Storage;
using Bullseye.Security;
using Microsoft.Data.Sqlite;
using LiveAudioCodecs = Bullseye.Contracts.Media.LiveAudioCodecs;

namespace Bullseye.Media.Host;

/// <summary>
/// Live audio beside the picture (Phase 1e, Task 5): <c>GET /live/{camera}/{stream}/audio?codec=&amp;from=</c> over a
/// WebSocket, ticket use <c>live</c> with the route's <c>/audio</c> part in its stream (D12,
/// <see cref="MediaTicket.AudioOf"/>). What is sent is <see cref="AudioSession"/>'s.
/// <list type="bullet">
/// <item>Before the upgrade: 404 for a route that names no stream, 401 for a ticket that is not for exactly this, 400 for
/// a plain request, a codec that is not served (<see cref="LiveAudioCodecs"/>: <c>pass</c> or <c>opus</c>), or a <c>from</c> that
/// is not a time in Unix milliseconds.</item>
/// <item>After it: 4004 when the stream does not run, has no audio now, or has no room; 4005
/// (<see cref="AudioSession.CloseCannotPass"/>) for a transcode that is not made (only G.711 and G.726 to <c>opus</c> are,
/// through the stream's one shared transcode, <see cref="AudioTranscodes"/>), and for <c>pass</c> of a codec
/// no browser plays (G.726).</item>
/// </list>
/// </summary>
public static class AudioEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapGet("/live/{camera}/{stream}" + MediaTicket.AudioRoute, LiveAsync);
    }

    private static async Task LiveAsync(HttpContext context)
    {
        string camera = (string)context.Request.RouteValues["camera"]!;
        string stream = (string)context.Request.RouteValues["stream"]!;
        if (!SegmentPath.IsValidCameraId(camera) || !MediaEndpoints.TryRole(stream, out StreamRole role))
        {
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status404NotFound, "There is no such stream.").ConfigureAwait(false);
            return;
        }

        IServiceProvider services = context.RequestServices;
        if (!MediaEndpoints.Allowed(context, services.GetRequiredService<MediaTicketSigner>(), camera, MediaTicket.AudioOf(stream), MediaTicket.UseLive))
        {
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status401Unauthorized, "The media ticket is missing, expired or for something else.").ConfigureAwait(false);
            return;
        }

        if (!context.WebSockets.IsWebSocketRequest)
        {
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status400BadRequest, "Live audio is served over a WebSocket.").ConfigureAwait(false);
            return;
        }

        string codec = context.Request.Query["codec"].ToString();
        if (!LiveAudioCodecs.IsServed(codec) || !TryFrom(context.Request.Query["from"].ToString(), out DateTimeOffset from))
        {
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status400BadRequest, $"Live audio needs a codec ({LiveAudioCodecs.Named}) and a from time in Unix milliseconds.").ConfigureAwait(false);
            return;
        }

        StreamPipeline? pipeline = services.GetRequiredService<MediaCore>().Streams.FirstOrDefault(candidate => candidate.CameraId == camera && candidate.Role == role);
        ILogger logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host");
        VideoMetrics? metrics = services.GetService<VideoMetrics>();
        TimeProvider time = services.GetService<TimeProvider>() ?? TimeProvider.System;

        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        AudioFormat? format = pipeline?.AudioHub.Format;
        string? refusal = pipeline is null ? "no such stream runs" : format is null ? "the stream has no audio now" : null;
        int code = LiveSession.CloseNoStream;
        AudioTranscodes? transcodes = services.GetService<AudioTranscodes>();
        bool passed = codec == "pass" || (codec == AudioTranscodes.Opus && format?.Codec == AudioCodecs.Opus);
        if (format is not null && passed && !PassThroughAudioPipe.CanPass(format))
        {
            // A codec no browser plays (G.726) is not sent as it is.
            refusal = "no browser plays the stream's codec as it is";
            code = AudioSession.CloseCannotPass;
        }
        else if (format is not null && !passed && (transcodes is null || !AudioTranscodes.CanTranscode(format, codec)))
        {
            refusal = $"{format.Codec} audio is not transcoded to {codec}";
            code = AudioSession.CloseCannotPass;
        }

        // The camera's audio as it is, or the one transcode of this stream to the codec asked for, shared by its listeners.
        IAudioPipeLease? lease = refusal is null && !passed ? transcodes!.Acquire(camera, role, pipeline!.AudioHub, format!, codec) : null;
        AudioSubscription? subscription = null;
        bool leaseKept = false;
        try
        {
            if (refusal is null)
            {
                subscription = passed ? pipeline!.AudioHub.Subscribe(from) : lease is null ? null : await lease.SubscribeAsync(from, context.RequestAborted).ConfigureAwait(false);
            }

            leaseKept = subscription is not null;
        }
        catch (OperationCanceledException)
        {
            // The listener left while the transcode made the stream's backlog.
            return;
        }
        finally
        {
            // Whatever the subscription threw, the lease is let go unless the session below takes it.
            if (!leaseKept)
            {
                lease?.Dispose();
            }
        }

        if (subscription is null)
        {
            refusal ??= "no audio to start from, or every place is taken";
            HostLog.AudioNotStarted(logger, camera, stream, refusal);
            metrics?.Ended("audio", code);
            await MediaEndpoints.TurnAwayAsync(socket, code).ConfigureAwait(false);
            return;
        }

        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(
            context.RequestAborted,
            services.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? CancellationToken.None);
        using (lease)
        using (subscription)
        {
            IAudioPipe pipe = lease?.Pipe ?? new PassThroughAudioPipe(subscription.Format);
            LiveSessionOutcome outcome = await AudioSession.RunAsync(socket, subscription, pipe, time, stopping.Token, MediaEndpoints.SendTimeout).ConfigureAwait(false);
            metrics?.Ended("audio", outcome.CloseCode);
            if (outcome.Fault is { } fault)
            {
                HostLog.AudioFailed(logger, fault, camera, stream, outcome.CloseCode);
            }
            else
            {
                HostLog.AudioEnded(logger, camera, stream, outcome.CloseCode, outcome.ViewerGone);
            }
        }
    }

    /// <summary>
    /// <c>GET /recordings/{camera}/{stream}/{startMs}?tracks=&amp;audio=&amp;after=</c>, ticket use <c>recordings</c>: D19's
    /// views of a segment (<see cref="SegmentViews"/>).
    /// <list type="bullet">
    /// <item>No parameters, or <c>tracks=video</c>: a segment without audio is the file exactly as before audio existed; one
    /// with audio is its video-only view. Both with single-range support, in the view's own bytes.</item>
    /// <item><c>tracks=all&amp;audio=pass</c>: the file as it is, with Range, for audio no browser is refused outright (AAC,
    /// G.711, Opus; whether this browser plays it is the browser's to say). Expired audio: the video-only view. G.726: 415.
    /// A segment without audio is served without an audio track, so a run with sound asks for its format instead: one
    /// SourceBuffer for both tracks refuses an init without the audio track.</item>
    /// <item><c>tracks=all&amp;audio=&lt;codec&gt;@&lt;rate&gt;/&lt;channels&gt;</c>: the video with the audio in that one
    /// format, passed through or silent; no Range, <c>after=n</c> for the fragments after the n-th, and
    /// <c>Bullseye-Fragments</c> the running count. G.711 and G.726 asked for as <c>opus@&lt;rate&gt;/&lt;channels&gt;</c> are transcoded (Task 8), the rate being the
    /// camera's. A segment whose audio cannot be brought to the format (an older G.711 segment in an AAC run) gets a silent track in it,
    /// as one without audio or with expired audio does, and <c>Bullseye-Audio: silent</c>; 415 only when no silence can be made in the format.</item>
    /// <item>400 for any other combination of the three.</item>
    /// </list>
    /// </summary>
    internal static async Task RecordingAsync(HttpContext context)
    {
        string camera = (string)context.Request.RouteValues["camera"]!;
        string stream = (string)context.Request.RouteValues["stream"]!;
        string start = (string)context.Request.RouteValues["startMs"]!;
        if (!SegmentPath.IsValidCameraId(camera)
            || !MediaEndpoints.TryRole(stream, out StreamRole role)
            || !long.TryParse(start, NumberStyles.None, CultureInfo.InvariantCulture, out long startMs)
            || startMs > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
        {
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status404NotFound, "There is no such segment.").ConfigureAwait(false);
            return;
        }

        IServiceProvider services = context.RequestServices;
        if (!MediaEndpoints.Allowed(context, services.GetRequiredService<MediaTicketSigner>(), camera, stream, MediaTicket.UseRecordings))
        {
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status401Unauthorized, "The media ticket is missing, expired or for something else.").ConfigureAwait(false);
            return;
        }

        VideoMetrics? metrics = services.GetService<VideoMetrics>();
        IQueryCollection query = context.Request.Query;
        if (!RecordingView.TryParse(query["tracks"], query["audio"], query["after"], out RecordingView view))
        {
            metrics?.Served(StatusCodes.Status400BadRequest);
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status400BadRequest, "The view must be tracks=video, or tracks=all with audio=pass or audio=<codec>@<rate>/<channels> and, with a format, after=<n>.").ConfigureAwait(false);
            return;
        }

        if (services.GetRequiredService<MediaCore>().Index is not { } index)
        {
            metrics?.Served(StatusCodes.Status503ServiceUnavailable);
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status503ServiceUnavailable, "The recorder keeps no index of its recordings.").ConfigureAwait(false);
            return;
        }

        ILogger logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host");
        IndexedSegment? segment;
        Stream? file;
        SegmentAudioInfo? audio;
        try
        {
            segment = index.Find(new SegmentId(camera, role, DateTimeOffset.FromUnixTimeMilliseconds(startMs)));

            // The row's own id: the index names it to the millisecond, as the file is named.
            file = segment is null ? null : services.GetRequiredService<ISegmentStore>().OpenRead(segment.Id);
            audio = segment is null || view.Kind == RecordingViewKind.Video ? null : index.AudioOf(segment.Id);
        }
        catch (Exception error) when (error is SegmentStoreException or SqliteException or IOException or UnauthorizedAccessException)
        {
            HostLog.SegmentUnavailable(logger, error, camera, stream, startMs);
            metrics?.Served(StatusCodes.Status503ServiceUnavailable);
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status503ServiceUnavailable, "The recordings could not be read just now; try again.").ConfigureAwait(false);
            return;
        }

        if (segment is null || file is null)
        {
            // A row whose file is not there is answered and kept: the store says null for a path it may not follow or
            // a share that briefly lists nothing, not only for a file that is gone. Retention clears rows of removed files.
            metrics?.Served(StatusCodes.Status404NotFound);
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status404NotFound, "The recording is not there any more: retention may have removed it.").ConfigureAwait(false);
            return;
        }

        // The index knows how many bytes are whole fragments; a segment being written may already hold more.
        await using var bounded = new BoundedReadStream(file, segment.SizeBytes);
        Action<Exception> unreadable = error => HostLog.SegmentUnavailable(logger, error, camera, stream, startMs);
        bool expired = audio?.ExpiredAt is not null;
        Stream body;
        BothTracksView? both = null;
        string? refusal = null;
        try
        {
            // Whether the segment has audio is the file's to say: an open segment's init has track 2 before the index has
            // heard of its first audio fragment.
            byte[]? init = SegmentViews.ReadInit(bounded);
            bool muxed = init is not null && MuxedInitSegment.HasAudio(init);
            body = bounded;
            switch (view.Kind)
            {
                case RecordingViewKind.Video:
                    body = SegmentViews.VideoOnly(bounded);
                    break;
                case RecordingViewKind.Pass when muxed && expired:
                    body = SegmentViews.VideoOnly(bounded);
                    break;
                case RecordingViewKind.Pass when muxed:
                    bounded.Position = 0;
                    AudioFormat format = audio?.Format ?? AudioFragmentReader.Read(bounded, default).Format;
                    refusal = PassThroughAudioPipe.CanPass(format) ? null : $"no browser plays {format.Codec} as it is";
                    bounded.Position = 0;
                    break;
                case RecordingViewKind.Pass:
                    break;
                default:
                    AudioFormat wanted = view.Wanted!;
                    both = SegmentViews.BothTracks(bounded, wanted, source => PipeFor(source, wanted), view.After, expired);
                    break;
            }
        }
        catch (NotSupportedException error)
        {
            refusal = error.Message;
            body = bounded;
        }
        catch (Exception error) when (error is InvalidDataException or EndOfStreamException or IOException or UnauthorizedAccessException or SegmentStoreException)
        {
            unreadable(error);
            metrics?.Served(StatusCodes.Status503ServiceUnavailable);
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status503ServiceUnavailable, "The recordings could not be read just now; try again.").ConfigureAwait(false);
            return;
        }

        if (refusal is not null)
        {
            HostLog.RecordedAudioRefused(logger, camera, stream, startMs, refusal);
            metrics?.Served(StatusCodes.Status415UnsupportedMediaType);
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status415UnsupportedMediaType, "The recording's audio cannot be served in that format.").ConfigureAwait(false);
            return;
        }

        if (both is null)
        {
            await MediaEndpoints.ServeAsync(context, body, segment.Open, metrics, unreadable).ConfigureAwait(false);
            return;
        }

        await ServeBothAsync(context, both, segment.Open, metrics, unreadable).ConfigureAwait(false);
    }

    /// <summary>
    /// The pipe from a segment's audio to the run's format: passed through when it is already in it, transcoded when the
    /// run is Opus and the segment's audio G.711 or G.726 of the same channel count (Task 8), else none (415).
    /// </summary>
    internal static IAudioPipe? PipeFor(AudioFormat source, AudioFormat wanted)
    {
        if (SegmentViews.SameFormat(source, wanted) && PassThroughAudioPipe.CanPass(source))
        {
            return new PassThroughAudioPipe(source);
        }

        return wanted.Codec == AudioCodecs.Opus && source.Channels == wanted.Channels && AudioTranscodes.CanTranscode(source, AudioTranscodes.Opus)
            ? new TranscodingPipe(source, AudioTranscodes.NewOpusEncoder)
            : null;
    }

    /// <summary>A both-tracks view: 200, no Range, the running count of fragments in <c>Bullseye-Fragments</c>, copied as the client takes it.</summary>
    private static async Task ServeBothAsync(HttpContext context, BothTracksView view, bool open, VideoMetrics? metrics, Action<Exception> unreadable)
    {
        HttpResponse response = context.Response;
        if (context.Features.Get<Microsoft.AspNetCore.Server.Kestrel.Core.Features.IHttpMinResponseDataRateFeature>() is { } rate)
        {
            rate.MinDataRate = null;
        }

        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = "video/mp4";
        response.Headers.CacheControl = open ? "no-store" : MediaEndpoints.ClosedCacheControl;
        response.Headers[FragmentsHeader] = view.Fragments.ToString(CultureInfo.InvariantCulture);
        if (view.Silent)
        {
            response.Headers[AudioHeader] = "silent";
        }

        metrics?.Served(StatusCodes.Status200OK);
        CancellationToken aborted = context.RequestAborted;
        IAsyncEnumerator<ReadOnlyMemory<byte>> pieces = view.ReadAsync(aborted).GetAsyncEnumerator(aborted);
        await using (pieces.ConfigureAwait(false))
        {
            while (!aborted.IsCancellationRequested)
            {
                try
                {
                    if (!await pieces.MoveNextAsync().ConfigureAwait(false))
                    {
                        return;
                    }
                }
                catch (OperationCanceledException) when (aborted.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or SegmentStoreException or InvalidDataException or ArgumentException)
                {
                    // The status is sent already: the client sees a short body, and asks again.
                    unreadable(error);
                    context.Abort();
                    return;
                }

                try
                {
                    System.IO.Pipelines.FlushResult written = await response.BodyWriter.WriteAsync(pieces.Current, aborted).ConfigureAwait(false);
                    if (written.IsCompleted || written.IsCanceled)
                    {
                        return;
                    }
                }
                catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException)
                {
                    // The client went away: nothing more is read.
                    return;
                }
            }
        }
    }

    /// <summary>The header of a both-tracks view that says how many of the file's fragments the client has with it: its next <c>after</c>.</summary>
    public const string FragmentsHeader = "Bullseye-Fragments";

    /// <summary>
    /// <c>silent</c> on a both-tracks view whose audio track is silence: the segment has no audio, it expired, or it cannot
    /// be brought to the asked format (an older G.711 segment in an AAC run). For the debug window.
    /// </summary>
    public const string AudioHeader = "Bullseye-Audio";

    /// <summary>Unix milliseconds, to a thousandth at most as the video's <c>startMs</c> says them; none before 1970.</summary>
    internal static bool TryFrom(string text, out DateTimeOffset from)
    {
        from = default;
        if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal ms)
            || ms > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
        {
            return false;
        }

        from = DateTimeOffset.UnixEpoch.AddTicks((long)Math.Round(ms * TimeSpan.TicksPerMillisecond));
        return true;
    }
}
