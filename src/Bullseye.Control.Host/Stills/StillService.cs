using System.Collections.Concurrent;
using System.Globalization;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Security;

namespace Bullseye.Control.Host.Stills;

/// <summary>What asking for the still of a moment came to.</summary>
public abstract record StillResult
{
    /// <summary>The picture, and the Unix millisecond of the keyframe it was made from.</summary>
    public sealed record Picture(byte[] Jpeg, long KeyframeMs) : StillResult;

    /// <summary>No recording holds the moment, or its file is gone.</summary>
    public sealed record NotFound : StillResult;

    /// <summary>The segment holding the moment is still being written.</summary>
    public sealed record NotYet : StillResult;

    /// <summary>The fragment is larger than a still may be made from.</summary>
    public sealed record TooLarge : StillResult;

    /// <summary>The media core or the encoder is full; the page asks again in a moment.</summary>
    public sealed record Busy : StillResult;

    /// <summary>The picture could not be made (the encoder failed, or the media core answered something unexpected).</summary>
    public sealed record Unavailable : StillResult;

    /// <summary>The media core does not answer.</summary>
    public sealed record MediaDown : StillResult;
}

/// <summary>
/// The still of a moment, in this order: ask the media core where the keyframe is (a <c>HEAD</c>, for every still,
/// cached or not, so that a picture never outlives its segment in what is served); serve the cached picture of that keyframe;
/// otherwise fetch the slice, make the picture with the encoder, cache it and serve it. A picture is made only from a closed
/// segment: the media core answers 409 for the one being written, and then nothing is encoded or cached.
/// </summary>
public sealed class StillService : IStillReadiness
{
    /// <summary>The most time the body of a slice may take to arrive from the media core.</summary>
    public static readonly TimeSpan SliceTimeout = TimeSpan.FromSeconds(10);

    /// <summary>The most bytes of a slice (the media core refuses more).</summary>
    public const long MaxSliceBytes = 4 * 1024 * 1024;

    /// <summary>The header that names the keyframe's time.</summary>
    public const string AtHeader = "X-Bullseye-Still-At";

    private readonly IMediaCore _media;
    private readonly MediaTickets _tickets;
    private readonly IStillEncoder _encoder;
    private readonly StillCache _cache;
    private readonly StillMeasurements _measurements;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<Flight, Lazy<Task<StillResult>>> _flights = new();
    private readonly PrivacyMasks? _masks;

    /// <param name="masks">The cameras' privacy masks, laid over every picture made; none when null (a test's).</param>
    public StillService(IMediaCore media, MediaTickets tickets, IStillEncoder encoder, StillCache cache, StillMeasurements measurements, TimeProvider time, ILogger logger, PrivacyMasks? masks = null)
    {
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(tickets);
        ArgumentNullException.ThrowIfNull(encoder);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(measurements);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _media = media;
        _tickets = tickets;
        _encoder = encoder;
        _cache = cache;
        _measurements = measurements;
        _time = time;
        _logger = logger;
        _masks = masks;
        if (masks is not null)
        {
            // A picture made with the old masks may show what a new one hides: every picture of the camera goes.
            masks.Changed += camera => cache.DeleteCamera(camera);

            // A mask saved before this service was made (after a restart, before the first still) has not emptied the cache: the
            // pictures on disk of every camera with masks may be from before them, so they go now.
            foreach (string camera in cache.Streams().Select(stream => stream.Camera).Distinct(StringComparer.Ordinal))
            {
                if (masks.Revision(camera).Length > 0)
                {
                    cache.DeleteCamera(camera);
                }
            }
        }
    }

    /// <param name="viewer">The user's name, for the log line only.</param>
    /// <param name="camera">A canonical camera id.</param>
    /// <param name="stream"><c>main</c> or <c>sub</c>.</param>
    /// <param name="atMs">The moment, in Unix milliseconds.</param>
    /// <param name="widthPx">The picture's width, one of <see cref="StillWidths"/>; each width is a picture of its own.</param>
    public Task<StillResult> GetAsync(string viewer, string camera, string stream, long atMs, int widthPx, CancellationToken cancellation) =>
        GetAsync(viewer, camera, stream, atMs, widthPx, null, cancellation);

    /// <summary>
    /// The still for a caller that has only <paramref name="places"/> to make pictures in: one that is not kept yet is read and made once
    /// it has a place, and is <see cref="StillResult.Busy"/> when none comes free. Nobody who asks without them waits for its run: the
    /// pictures that are kept are all they share.
    /// </summary>
    internal async Task<StillResult> GetAsync(string viewer, string camera, string stream, long atMs, int widthPx, StillPlaces? places, CancellationToken cancellation)
    {
        if (!StillWidths.IsAllowed(widthPx))
        {
            throw new ArgumentOutOfRangeException(nameof(widthPx), widthPx, "A still is 320 or 640 pixels wide.");
        }

        try
        {
            // 1. Where the keyframe is, from the media core, whether the picture is cached or not.
            using HttpResponseMessage place = await AskAsync(camera, stream, atMs, head: true, cancellation).ConfigureAwait(false);
            if (Refusal(place, camera, stream, atMs) is { } refusal)
            {
                return refusal;
            }

            if (KeyframeOf(place) is not { } keyframeMs)
            {
                _measurements.Failed("media_core");
                ControlLog.StillMediaAnswerOdd(_logger, camera, stream);
                return new StillResult.Unavailable();
            }

            // 2. A picture made before.
            if (_cache.TryGet(camera, stream, keyframeMs, widthPx) is { } cached)
            {
                _measurements.CacheHit();
                _measurements.Served();
                ControlLog.StillServed(_logger, camera, stream, "cache", cached.Length, viewer);
                return new StillResult.Picture(cached, keyframeMs);
            }
            // 3. The slice and the encoder, made once for all who ask for the same keyframe at the same time (single-flight): the
            // work has its own bounds (the slice and encoder timeouts), so one asker giving up does not stop the others.
            var key = new Flight(camera, stream, keyframeMs, widthPx, places);
            Lazy<Task<StillResult>> flight = _flights.GetOrAdd(key, _ => new Lazy<Task<StillResult>>(() => MakeAsync(key, viewer, atMs)));
            return await flight.Value.WaitAsync(cancellation).ConfigureAwait(false);
        }
        catch (MediaUnavailableException)
        {
            // No answer from the media core: no picture, cached or not.
            _measurements.Failed("media_core");
            return new StillResult.MediaDown();
        }
    }

    private readonly record struct Flight(string Camera, string Stream, long KeyframeMs, int WidthPx, StillPlaces? Places);

    /// <summary>The slice and the encoder for one keyframe; the one run that every waiting asker shares.</summary>
    private async Task<StillResult> MakeAsync(Flight key, string viewer, long atMs)
    {
        string camera = key.Camera;
        string stream = key.Stream;
        CancellationToken cancellation = CancellationToken.None;
        IDisposable? held = null;
        try
        {
            if (key.Places is { } places && (held = await places.EnterAsync(cancellation).ConfigureAwait(false)) is null)
            {
                _measurements.Refused("busy");
                return new StillResult.Busy();
            }

            using HttpResponseMessage slice = await AskAsync(camera, stream, atMs, head: false, cancellation).ConfigureAwait(false);
            if (Refusal(slice, camera, stream, atMs) is { } late)
            {
                return late;
            }

            if (KeyframeOf(slice) is not { } sliceKeyframeMs || slice.Content.Headers.ContentLength is not { } length)
            {
                _measurements.Failed("media_core");
                ControlLog.StillMediaAnswerOdd(_logger, camera, stream);
                return new StillResult.Unavailable();
            }

            if (length > MaxSliceBytes)
            {
                _measurements.Refused("too_large");
                return new StillResult.TooLarge();
            }

            using var bytes = new MemoryStream((int)length);
            using (var timeout = new CancellationTokenSource(SliceTimeout, _time))
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeout.Token))
            {
                try
                {
                    await using Stream body = await slice.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
                    await body.CopyToAsync(bytes, linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                {
                    throw new MediaUnavailableException("The media core did not send the picture in time.");
                }
                catch (HttpRequestException error)
                {
                    throw new MediaUnavailableException("The media core broke off.", error);
                }
                catch (IOException error)
                {
                    throw new MediaUnavailableException("The media core broke off.", error);
                }
            }

            if (bytes.Length != length)
            {
                _measurements.Failed("media_core");
                return new StillResult.Unavailable();
            }

            bytes.Position = 0;
            long started = _time.GetTimestamp();
            long generation = _cache.Generation(camera);
            string revision = _masks?.Revision(camera) ?? string.Empty;
            StillEncoding encoding = await _encoder.EncodeAsync(bytes, key.WidthPx, _masks?.StillAddress(camera), cancellation).ConfigureAwait(false);
            switch (encoding)
            {
                case StillEncoding.Jpeg jpeg:
                    _measurements.Encoded(_time.GetElapsedTime(started));
                    // The masks changed while it was made: it may show what a new mask hides, so it is neither kept nor served, and the
                    // page asks again as it does when the box is busy.
                    if ((_masks?.Revision(camera) ?? string.Empty) != revision)
                    {
                        _measurements.Refused("busy");
                        return new StillResult.Busy();
                    }

                    // Kept only if the camera's pictures were not thrown away meanwhile (a mask saved between the check above and here).
                    _cache.Put(camera, stream, sliceKeyframeMs, jpeg.Bytes, key.WidthPx, generation);

                    _measurements.Served();
                    ControlLog.StillServed(_logger, camera, stream, "encoder", jpeg.Bytes.Length, viewer);
                    return new StillResult.Picture(jpeg.Bytes, sliceKeyframeMs);
                case StillEncoding.Busy:
                    _measurements.Refused("busy");
                    return new StillResult.Busy();
                default:
                    _measurements.Failed("encoder");
                    return new StillResult.Unavailable();
            }
        }
        catch (MediaUnavailableException)
        {
            _measurements.Failed("media_core");
            return new StillResult.MediaDown();
        }
        finally
        {
            // The flight first: at shutdown the places may be gone, and giving one back then throws.
            _flights.TryRemove(key, out _);
            held?.Dispose();
        }
    }

    /// <summary>The status of the media core's answer as a result; null for a 200, which carries on.</summary>
    private StillResult? Refusal(HttpResponseMessage answer, string camera, string stream, long atMs)
    {
        switch ((int)answer.StatusCode)
        {
            case StatusCodes.Status200OK:
                return null;
            case StatusCodes.Status404NotFound:
                // Retention may have removed the footage: the picture the moment would have had goes too.
                _cache.DeleteAtOrBefore(camera, stream, atMs);
                _measurements.Refused("not_found");
                return new StillResult.NotFound();
            case StatusCodes.Status409Conflict:
                _measurements.Refused("not_yet");
                return new StillResult.NotYet();
            case StatusCodes.Status422UnprocessableEntity:
                _measurements.Refused("too_large");
                return new StillResult.TooLarge();
            case StatusCodes.Status503ServiceUnavailable:
                _measurements.Refused("busy");
                return new StillResult.Busy();
            case StatusCodes.Status401Unauthorized:
                _measurements.Failed("media_core");
                ControlLog.TicketRefused(_logger, "still", camera, stream);
                return new StillResult.MediaDown();
            default:
                _measurements.Failed("media_core");
                ControlLog.VideoRefused(_logger, "still", camera, stream, (int)answer.StatusCode);
                return new StillResult.MediaDown();
        }
    }

    /// <summary>
    /// The media core's place of the keyframe only (no slice, no encoder): ready when it answers 200 with a keyframe, which it
    /// does only for a closed segment (an open one is 409). Counts in no still measurement: it is not a still being served.
    /// </summary>
    public async Task<bool> IsReadyAsync(string cameraId, long atMs, CancellationToken cancellation)
    {
        try
        {
            using HttpResponseMessage place = await AskAsync(cameraId, "sub", atMs, head: true, cancellation).ConfigureAwait(false);
            return place.StatusCode == System.Net.HttpStatusCode.OK && KeyframeOf(place) is not null;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return false;
        }
#pragma warning disable CA1031 // A notice goes without a picture whatever went wrong; nothing of it is kept.
        catch (Exception)
#pragma warning restore CA1031
        {
            return false;
        }
    }

    private static long? KeyframeOf(HttpResponseMessage answer) =>
        answer.Headers.TryGetValues(AtHeader, out IEnumerable<string>? values)
        && long.TryParse(values.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out long ms)
            ? ms
            : null;

    /// <summary>The media core's answer with a fresh ticket, asked once more with a ticket of a key read again when it refused the first.</summary>
    private async Task<HttpResponseMessage> AskAsync(string camera, string stream, long atMs, bool head, CancellationToken cancellation)
    {
        HttpResponseMessage first = await _media.GetStillAsync(camera, stream, atMs, _tickets.Issue(camera, stream, MediaTicket.UseRecordings), head, cancellation).ConfigureAwait(false);
        if (first.StatusCode != System.Net.HttpStatusCode.Unauthorized || !_tickets.ReloadAfterRefusal().Changed)
        {
            return first;
        }

        first.Dispose();
        return await _media.GetStillAsync(camera, stream, atMs, _tickets.Issue(camera, stream, MediaTicket.UseRecordings), head, cancellation).ConfigureAwait(false);
    }
}
