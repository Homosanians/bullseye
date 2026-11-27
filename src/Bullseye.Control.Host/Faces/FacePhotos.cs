using System.Globalization;
using System.Security.Cryptography;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Host.Api;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace Bullseye.Control.Host.Faces;

/// <summary>An uploaded photo's pixels as the form brought them: packed BGR rows, <see cref="Width"/> × <see cref="Height"/> × 3 bytes.</summary>
public sealed record FacePhotoPixels(int Width, int Height, byte[] Bgr);

/// <summary>
/// Enrolling a person from an uploaded photo (1h Q6). The browser decodes the photo and scales it down (never up) to the model test's
/// picture limits, then sends only its pixels in a <c>multipart/form-data</c> request (<c>width</c>, <c>height</c>, <c>pixels</c>): the
/// photo's file, and the metadata in it (EXIF, GPS, the camera), never reach Bullseye. The request is read in memory under
/// <see cref="MaxRequestBytes"/> (never buffered to a file on the disk); the face crop the AI host cuts from the pixels is the one thing
/// kept, and its JPEG is stripped of any metadata segment before it is held or written (<see cref="StripMetadata"/>).
/// </summary>
public static class FacePhotos
{
    /// <summary>The largest request taken: the largest picture's BGR rows (<see cref="ModelLimits.MaxTestPixels"/>) and the form around them.</summary>
    public const long MaxRequestBytes = ((long)ModelLimits.MaxTestPixels * 3) + (64 * 1024);

    /// <summary>The most bytes of a form's text field (a width or a height).</summary>
    private const int MaxFieldBytes = 16;

    /// <summary>The most parts of a form: the three it takes and a few it ignores.</summary>
    private const int MaxParts = 8;

    /// <summary>
    /// Reads the form: its pixels, or the problem to answer with instead. Not <c>multipart/form-data</c>: 415. More than
    /// <see cref="MaxRequestBytes"/>, announced or sent, or rows longer than the largest picture's: 413, read no further. A size over the
    /// model test's limits, a missing field, or rows that are not width × height × 3 bytes: 422. Nothing of the body is logged.
    /// </summary>
    public static Task<(FacePhotoPixels? Pixels, IResult? Problem)> ReadAsync(HttpContext context) =>
        ReadAsync(context, context?.RequestAborted ?? default);

    /// <summary>The same, read under <paramref name="cancellation"/>: the request's own, or a deadline linked to it.</summary>
    public static async Task<(FacePhotoPixels? Pixels, IResult? Problem)> ReadAsync(HttpContext context, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);
        HttpRequest request = context.Request;
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out MediaTypeHeaderValue? type)
            || !type.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase)
            || HeaderUtilities.RemoveQuotes(type.Boundary).Value is not { Length: > 0 and <= 200 } boundary)
        {
            return (null, Problems.Of(StatusCodes.Status415UnsupportedMediaType, Problems.Validation, "The photo must come as multipart/form-data"));
        }

        if (request.ContentLength > MaxRequestBytes)
        {
            return (null, TooLarge());
        }

        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
        {
            size.MaxRequestBodySize = MaxRequestBytes;
        }

        var reader = new MultipartReader(boundary, request.Body) { HeadersLengthLimit = 4 * 1024, HeadersCountLimit = 8 };
        string? width = null, height = null;
        byte[]? pixels = null;
        int w = 0, h = 0;
        long total = 0;
        try
        {
            for (int part = 0; part < MaxParts && await reader.ReadNextSectionAsync(cancellation).ConfigureAwait(false) is { } section; part++)
            {
                string name = ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out ContentDispositionHeaderValue? disposition)
                    ? HeaderUtilities.RemoveQuotes(disposition.Name).Value ?? string.Empty
                    : string.Empty;
                if (name == "pixels")
                {
                    // The rows go straight into one array of the picture's size, which the width and height before them set: never a
                    // second copy of them.
                    if (SizeProblem(width, height, out w, out h) is { } sizeProblem)
                    {
                        return (null, sizeProblem);
                    }

                    pixels = new byte[w * h * 3];
                    (int filled, long beyond) = await FillAsync(section.Body, pixels, ModelLimits.MaxTestPixels * 3L, cancellation).ConfigureAwait(false);
                    total += filled + beyond;
                    if (filled + beyond > ModelLimits.MaxTestPixels * 3L || total > MaxRequestBytes)
                    {
                        return (null, TooLarge());
                    }

                    if (filled != pixels.Length || beyond > 0)
                    {
                        return (null, RowsProblem());
                    }

                    continue;
                }

                byte[]? read = await ReadPartAsync(section.Body, MaxFieldBytes, cancellation).ConfigureAwait(false);
                total += read?.Length ?? MaxFieldBytes + 1;
                if (read is null || total > MaxRequestBytes)
                {
                    return (null, TooLarge());
                }

                switch (name)
                {
                    case "width":
                        width = System.Text.Encoding.ASCII.GetString(read);
                        break;
                    case "height":
                        height = System.Text.Encoding.ASCII.GetString(read);
                        break;
                }
            }
        }
        catch (Exception error) when (error is InvalidDataException or IOException or BadHttpRequestException)
        {
            // A form cut off or not well formed, or one over the server's own limit.
            return (null, error is BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } ? TooLarge()
                : Problems.Of(StatusCodes.Status400BadRequest, Problems.Validation, "The photo's form could not be read"));
        }

        if (SizeProblem(width, height, out w, out h) is { } problem)
        {
            return (null, problem);
        }

        // A width or a height sent again after the pixels changes the size they were read at: refused, never sent on mismatched.
        if (pixels is null || pixels.Length != (long)w * h * 3)
        {
            return (null, RowsProblem());
        }

        return (new FacePhotoPixels(w, h, pixels), null);
    }

    /// <summary>
    /// A JPEG without its metadata: every APP1 to APP15 segment (EXIF, XMP, ICC, a maker's notes) and every comment taken out, the rest
    /// as it was; null when it is not a JPEG that can be read. The crop is a fresh JPEG of the pixels already; this makes sure of it.
    /// </summary>
    public static byte[]? StripMetadata(ReadOnlySpan<byte> jpeg)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
        {
            return null;
        }

        using var kept = new MemoryStream(jpeg.Length);
        kept.Write(jpeg[..2]);
        int at = 2;
        while (at + 1 < jpeg.Length)
        {
            if (jpeg[at] != 0xFF)
            {
                return null;
            }

            byte marker = jpeg[at + 1];
            if (marker == 0xFF)
            {
                // A fill byte before a marker.
                at++;
                continue;
            }

            if (marker is 0xDA or 0xD9)
            {
                // The scan: the picture's data to its end, as it is.
                kept.Write(jpeg[at..]);
                return kept.ToArray();
            }

            if (marker is 0x01 or (>= 0xD0 and <= 0xD7))
            {
                kept.Write(jpeg.Slice(at, 2));
                at += 2;
                continue;
            }

            if (at + 4 > jpeg.Length)
            {
                return null;
            }

            int length = (jpeg[at + 2] << 8) | jpeg[at + 3];
            if (length < 2 || at + 2 + length > jpeg.Length)
            {
                return null;
            }

            if (marker is not ((>= 0xE1 and <= 0xEF) or 0xFE))
            {
                kept.Write(jpeg.Slice(at, 2 + length));
            }

            at += 2 + length;
        }

        return null;
    }

    /// <summary>The picture's size from the form's fields, or the problem: none, or over the model test's limits.</summary>
    private static IResult? SizeProblem(string? width, string? height, out int w, out int h)
    {
        w = 0;
        h = 0;
        return int.TryParse(width, NumberStyles.None, CultureInfo.InvariantCulture, out w) && int.TryParse(height, NumberStyles.None, CultureInfo.InvariantCulture, out h)
            && w > 0 && h > 0 && Math.Max(w, h) <= ModelLimits.MaxTestSide && (long)w * h <= ModelLimits.MaxTestPixels
            ? null
            : Problems.Invalid(new FieldError("width", string.Create(CultureInfo.InvariantCulture,
                $"Give the picture's width and height before its pixels, at most {ModelLimits.MaxTestSide} pixels on its long side and {ModelLimits.MaxTestPixels} pixels in all.")));
    }

    private static IResult RowsProblem() => Problems.Invalid(new FieldError("pixels", "The picture's rows must be width × height × 3 bytes of BGR."));

    /// <summary>
    /// Fills <paramref name="into"/> from the part, then counts what is left of it without keeping it, no further than past
    /// <paramref name="limit"/> in all: how many bytes went in, and how many came beyond.
    /// </summary>
    private static async Task<(int Filled, long Beyond)> FillAsync(Stream body, byte[] into, long limit, CancellationToken cancellation)
    {
        int filled = 0;
        while (filled < into.Length)
        {
            int read = await body.ReadAsync(into.AsMemory(filled), cancellation).ConfigureAwait(false);
            if (read == 0)
            {
                return (filled, 0);
            }

            filled += read;
        }

        long beyond = 0;
        byte[] scrap = new byte[8192];
        while (filled + beyond <= limit)
        {
            int read = await body.ReadAsync(scrap, cancellation).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            beyond += read;
        }

        return (filled, beyond);
    }

    private static IResult TooLarge() => Problems.Of(StatusCodes.Status413PayloadTooLarge, Problems.Validation, "The photo is too large");

    /// <summary>A part's bytes, or null when it is longer than <paramref name="limit"/>; read no further than one byte past it.</summary>
    private static async Task<byte[]?> ReadPartAsync(Stream body, int limit, CancellationToken cancellation)
    {
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[81920];
        while (true)
        {
            int read = await body.ReadAsync(chunk.AsMemory(0, (int)Math.Min(chunk.Length, limit + 1L - buffer.Length)), cancellation).ConfigureAwait(false);
            if (read == 0)
            {
                return buffer.ToArray();
            }

            buffer.Write(chunk, 0, read);
            if (buffer.Length > limit)
            {
                return null;
            }
        }
    }
}

/// <summary>
/// The faces found in uploaded photos, held a short while between the preview and the save (1h Q6): the crop (its metadata stripped) and
/// the face's vector, in memory only, each under a random token, for the manager who uploaded it and the module it was for. At most
/// <see cref="MostHeld"/> in all and <see cref="MostPerUser"/> per manager, the oldest going first, each for <see cref="HeldFor"/>; a
/// timer sweeps the expired ones every <see cref="SweepEvery"/>, so they leave memory on an idle server too. Nothing is written to the
/// disk until a save, and a save keeps only its outcome (<see cref="FacePhotoHold.Save"/>): the crop and the vector leave memory, so a
/// token replayed later can never bring the face back. One photo is read at a time (<see cref="ReadAlone"/>): its pixels are the
/// largest thing a request holds.
/// </summary>
public sealed class FacePhotoHolds : IDisposable
{
    /// <summary>How long a preview may be saved.</summary>
    public static readonly TimeSpan HeldFor = TimeSpan.FromMinutes(10);

    /// <summary>The most photos held at once; the oldest goes first.</summary>
    public const int MostHeld = 32;

    /// <summary>The most photos one manager holds at once; their oldest goes first.</summary>
    public const int MostPerUser = 4;

    /// <summary>How often expired photos are swept out of memory, a request or not.</summary>
    public static readonly TimeSpan SweepEvery = TimeSpan.FromMinutes(1);

    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, FacePhotoHold> _held = new(StringComparer.Ordinal);
    private readonly ITimer _sweeper;

    public FacePhotoHolds(TimeProvider time)
    {
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _sweeper = time.CreateTimer(_ => SweepNow(), null, SweepEvery, SweepEvery);
    }

    /// <summary>How long a check waits for the one before it; then Bullseye answers busy. Tests shorten it.</summary>
    public TimeSpan WaitFor { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How long a photo's form may take to arrive. Tests shorten it.</summary>
    public TimeSpan ReadFor { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>One photo's check at a time: the next waits its turn.</summary>
    public SemaphoreSlim ReadAlone { get; } = new(1, 1);

    /// <summary>How many photos are held now.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _held.Count;
            }
        }
    }

    /// <summary>Holds a face found in a photo; returns its token.</summary>
    public string Hold(string userId, string module, byte[] crop, IReadOnlyList<float> vector, string model, string modelVersion, double quality, int sizePx)
    {
        string token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        DateTimeOffset now = _time.GetUtcNow();
        lock (_gate)
        {
            Sweep(now);
            while (_held.Count(each => each.Value.UserId == userId) >= MostPerUser)
            {
                _held.Remove(_held.Where(each => each.Value.UserId == userId).MinBy(each => each.Value.At).Key);
            }

            while (_held.Count >= MostHeld)
            {
                _held.Remove(_held.MinBy(each => each.Value.At).Key);
            }

            _held[token] = new FacePhotoHold(userId, module, crop, [.. vector], model, modelVersion, quality, sizePx, now);
        }

        return token;
    }

    /// <summary>The photo held under the token for this manager and module; null when there is none (gone, expired, or another's).</summary>
    public FacePhotoHold? Get(string? token, string userId, string module)
    {
        if (string.IsNullOrEmpty(token))
        {
            return null;
        }

        lock (_gate)
        {
            Sweep(_time.GetUtcNow());
            return _held.TryGetValue(token, out FacePhotoHold? held) && held.UserId == userId && held.Module == module ? held : null;
        }
    }

    public void Dispose()
    {
        _sweeper.Dispose();
        ReadAlone.Dispose();
    }

    private void SweepNow()
    {
        lock (_gate)
        {
            Sweep(_time.GetUtcNow());
        }
    }

    private void Sweep(DateTimeOffset now)
    {
        foreach (string old in _held.Where(each => now - each.Value.At >= HeldFor).Select(each => each.Key).ToList())
        {
            _held.Remove(old);
        }
    }
}

/// <summary>What a held photo's save came to: the person, whether the save made them, and the name it made them by (null when added to one).</summary>
public sealed record FacePhotoSaved(string IdentityId, bool Created, string? Name);

/// <summary>
/// A face held from an uploaded photo. Before its save it holds the crop and the vector; once saved (<see cref="Save"/>) only
/// <see cref="Saved"/>, the outcome: the crop and the vector are let go.
/// </summary>
public sealed class FacePhotoHold(string userId, string module, byte[] crop, float[] vector, string model, string modelVersion, double quality, int sizePx, DateTimeOffset at)
{
    public string UserId { get; } = userId;

    public string Module { get; } = module;

    /// <summary>The face's crop; null once saved.</summary>
    public byte[]? Crop { get; private set; } = crop;

    /// <summary>The face's vector; null once saved.</summary>
    public float[]? Vector { get; private set; } = vector;

    public string Model { get; } = model;

    public string ModelVersion { get; } = modelVersion;

    public double Quality { get; } = quality;

    public int SizePx { get; } = sizePx;

    public DateTimeOffset At { get; } = at;

    /// <summary>What the save came to; null before it.</summary>
    public FacePhotoSaved? Saved { get; private set; }

    /// <summary>Keeps the save's outcome and lets the crop and the vector go.</summary>
    public void Save(FacePhotoSaved saved)
    {
        Saved = saved ?? throw new ArgumentNullException(nameof(saved));
        Crop = null;
        Vector = null;
    }
}
