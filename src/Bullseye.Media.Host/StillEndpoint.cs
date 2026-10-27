using System.Globalization;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using Bullseye.Media.Storage;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Media.Host;

/// <summary>
/// How many still reads run at once in the media core, and how many wait for a place (decision D8): four read, up to eight wait
/// for two seconds, and anything past that is turned away at once. A still read opens a segment file on a request thread, so
/// the limit keeps a search page from taking the disk from recording.
/// </summary>
public sealed class StillReads(TimeProvider time) : IDisposable
{
    /// <summary>The most still reads at once.</summary>
    public const int AtOnce = 4;

    /// <summary>The most requests that wait for a place.</summary>
    public const int Waiting = 8;

    /// <summary>How long a request waits for a place.</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(2);

    private readonly SemaphoreSlim _places = new(AtOnce, AtOnce);
    private readonly Lock _gate = new();
    private int _waiting;

    /// <summary>How many requests wait for a place now.</summary>
    public int Queued
    {
        get
        {
            lock (_gate)
            {
                return _waiting;
            }
        }
    }

    /// <summary>A place to read in, to be disposed when the read is done; null when eight wait already or two seconds passed.</summary>
    public async Task<IDisposable?> EnterAsync(CancellationToken cancellation)
    {
        if (!_places.Wait(0, CancellationToken.None))
        {
            lock (_gate)
            {
                if (_waiting >= Waiting)
                {
                    return null;
                }

                _waiting++;
            }

            try
            {
                using var timeout = new CancellationTokenSource(Wait, time);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeout.Token);
                await _places.WaitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                return null;
            }
            finally
            {
                lock (_gate)
                {
                    _waiting--;
                }
            }
        }

        return new Place(_places);
    }

    public void Dispose() => _places.Dispose();

    private sealed class Place(SemaphoreSlim places) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                places.Release();
            }
        }
    }
}

/// <summary>
/// <c>GET</c> and <c>HEAD /stills/{camera}/{stream}?at=&lt;unix ms&gt;</c>: the bytes a picture of a moment is made from, which
/// only the control plane asks for (a ticket of use <c>recordings</c>, as playback's). The answer is the init segment of the
/// segment holding the moment and the one fragment that starts with the keyframe at or before it, copied from the file as they
/// are; the media core decodes nothing. <c>HEAD</c> answers the place and, for a segment the index knows the keyframes of,
/// reads no file.
/// <list type="bullet">
/// <item>404: no segment holds the moment, or its file is gone.</item>
/// <item>409: the segment holding the moment is still being written. Nothing is read.</item>
/// <item>422: the slice is over <see cref="StillSlicer.MaxBytes"/>.</item>
/// <item>503: the index or the files did not answer, or four reads run and eight wait. A busy answer carries <c>Retry-After: 1</c>.</item>
/// <item>200: <c>video/mp4</c> with <c>Content-Length</c> and <c>X-Bullseye-Still-At</c>, the keyframe's Unix millisecond.</item>
/// </list>
/// </summary>
public static class StillEndpoint
{
    /// <summary>The header that names the time of the keyframe, in Unix milliseconds.</summary>
    public const string AtHeader = "X-Bullseye-Still-At";

    /// <summary>The timescale the recorder writes its files with.</summary>
    private const uint Timescale = (uint)MediaTime.ClockRate;

    public static void Map(IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapMethods("/stills/{camera}/{stream}", ["GET", "HEAD"], StillAsync);
    }

    private static async Task StillAsync(HttpContext context)
    {
        string camera = (string)context.Request.RouteValues["camera"]!;
        string stream = (string)context.Request.RouteValues["stream"]!;
        if (!SegmentPath.IsValidCameraId(camera) || stream is not ("main" or "sub"))
        {
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status404NotFound, "There is no such stream.").ConfigureAwait(false);
            return;
        }

        StreamRole role = stream == "sub" ? StreamRole.Sub : StreamRole.Main;
        IServiceProvider services = context.RequestServices;
        if (!MediaEndpoints.Allowed(context, services.GetRequiredService<MediaTicketSigner>(), camera, stream, MediaTicket.UseRecordings))
        {
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status401Unauthorized, "The media ticket is missing, expired or for something else.").ConfigureAwait(false);
            return;
        }

        if (!long.TryParse(context.Request.Query["at"], NumberStyles.None, CultureInfo.InvariantCulture, out long atMs)
            || atMs > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
        {
            await MediaEndpoints.ProblemAsync(context, StatusCodes.Status400BadRequest, "The moment is a whole number of Unix milliseconds.").ConfigureAwait(false);
            return;
        }

        VideoMetrics? metrics = services.GetService<VideoMetrics>();
        ILogger logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host");
        bool head = HttpMethods.IsHead(context.Request.Method);
        if (services.GetRequiredService<MediaCore>().Index is not { } index)
        {
            await AnswerAsync(context, metrics, StatusCodes.Status503ServiceUnavailable, "The recorder keeps no index of its recordings.").ConfigureAwait(false);
            return;
        }

        DateTimeOffset at = DateTimeOffset.FromUnixTimeMilliseconds(atMs);
        StillPlace? place;
        try
        {
            place = index.KeyframeAt(camera, role, at);
        }
        catch (Exception error) when (error is SqliteException or IOException)
        {
            HostLog.StillUnavailable(logger, error, camera, stream);
            await AnswerAsync(context, metrics, StatusCodes.Status503ServiceUnavailable, "The recordings could not be read just now; try again.").ConfigureAwait(false);
            return;
        }

        if (place is null)
        {
            await AnswerAsync(context, metrics, StatusCodes.Status404NotFound, "No recording holds that moment.").ConfigureAwait(false);
            return;
        }

        if (place.SegmentOpen)
        {
            // The segment is being written: no file is opened and no picture is made from it.
            await AnswerAsync(context, metrics, StatusCodes.Status409Conflict, "The recording of that moment is still being written.").ConfigureAwait(false);
            return;
        }

        if (head && !place.FromFile)
        {
            // The index knows the place: no file is opened to answer it.
            if (StillSlicer.Empty(place))
            {
                await AnswerAsync(context, metrics, StatusCodes.Status503ServiceUnavailable, "The recording could not be read just now; try again.").ConfigureAwait(false);
            }
            else if (StillSlicer.TooLarge(place))
            {
                await AnswerAsync(context, metrics, StatusCodes.Status422UnprocessableEntity, "The picture of that moment is too large to show.").ConfigureAwait(false);
            }
            else
            {
                await AnswerPlaceAsync(context, metrics, place, body: null).ConfigureAwait(false);
            }

            return;
        }

        using IDisposable? turn = await services.GetRequiredService<StillReads>().EnterAsync(context.RequestAborted).ConfigureAwait(false);
        if (turn is null)
        {
            context.Response.Headers.RetryAfter = "1";
            await AnswerAsync(context, metrics, StatusCodes.Status503ServiceUnavailable, "Too many pictures are being read; try again.").ConfigureAwait(false);
            return;
        }

        try
        {
            using Stream? file = services.GetRequiredService<ISegmentStore>().OpenRead(place.Segment.Id);
            if (file is null)
            {
                // Answered and kept, as playback does: the store says null for a path it may not follow as well as for a file
                // that is gone, and retention clears the rows of files it removed.
                await AnswerAsync(context, metrics, StatusCodes.Status404NotFound, "The recording is not there any more: retention may have removed it.").ConfigureAwait(false);
                return;
            }

            if (place.FromFile)
            {
                StillPlace? walked = StillSlicer.FromFile(file, place.Segment, at, Timescale);
                if (walked is null)
                {
                    await AnswerAsync(context, metrics, StatusCodes.Status404NotFound, "No recording holds that moment.").ConfigureAwait(false);
                    return;
                }

                place = walked;
            }

            if (StillSlicer.Empty(place) || place.FragmentEnd > file.Length)
            {
                await AnswerAsync(context, metrics, StatusCodes.Status503ServiceUnavailable, "The recording could not be read just now; try again.").ConfigureAwait(false);
                return;
            }

            if (StillSlicer.TooLarge(place))
            {
                await AnswerAsync(context, metrics, StatusCodes.Status422UnprocessableEntity, "The picture of that moment is too large to show.").ConfigureAwait(false);
                return;
            }

            if (head)
            {
                await AnswerPlaceAsync(context, metrics, place, body: null).ConfigureAwait(false);
                return;
            }

            // The slice (at most four mebibytes) is read whole before any status is sent, so a file that fails is a clean 503.
            using var slice = new MemoryStream((int)StillSlicer.LengthOf(place));
            await StillSlicer.CopyAsync(file, place, slice, context.RequestAborted).ConfigureAwait(false);
            await AnswerPlaceAsync(context, metrics, place, slice).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is SegmentStoreException or IOException or UnauthorizedAccessException or InvalidDataException or ArgumentOutOfRangeException or OverflowException)
        {
            HostLog.StillUnavailable(logger, error, camera, stream);
            if (!context.Response.HasStarted)
            {
                await AnswerAsync(context, metrics, StatusCodes.Status503ServiceUnavailable, "The recording could not be read just now; try again.").ConfigureAwait(false);
            }
        }
    }

    private static async Task AnswerPlaceAsync(HttpContext context, VideoMetrics? metrics, StillPlace place, MemoryStream? body)
    {
        HttpResponse response = context.Response;
        metrics?.StillAnswered(StatusCodes.Status200OK);
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = "video/mp4";
        response.ContentLength = StillSlicer.LengthOf(place);
        response.Headers.CacheControl = "no-store";
        response.Headers[AtHeader] = place.KeyframeUtc.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        if (body is not null)
        {
            await response.Body.WriteAsync(body.GetBuffer().AsMemory(0, (int)body.Length), context.RequestAborted).ConfigureAwait(false);
        }
    }

    private static Task AnswerAsync(HttpContext context, VideoMetrics? metrics, int status, string title)
    {
        metrics?.StillAnswered(status);
        return MediaEndpoints.ProblemAsync(context, status, title);
    }
}
