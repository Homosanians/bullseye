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
    public static async Task<(FacePhotoPixels? Pixels, IResult? Problem)> ReadAsync(HttpContext context)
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
        long total = 0;
        try
        {
            for (int part = 0; part < MaxParts && await reader.ReadNextSectionAsync(context.RequestAborted).ConfigureAwait(false) is { } section; part++)
            {
                string name = ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out ContentDispositionHeaderValue? disposition)
                    ? HeaderUtilities.RemoveQuotes(disposition.Name).Value ?? string.Empty
                    : string.Empty;
                int limit = name == "pixels" ? ModelLimits.MaxTestPixels * 3 : MaxFieldBytes;
                byte[]? read = await ReadPartAsync(section.Body, limit, context.RequestAborted).ConfigureAwait(false);
                if (read is null)
                {
                    return (null, TooLarge());
                }

                total += read.Length;
                if (total > MaxRequestBytes)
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
                    case "pixels":
                        pixels = read;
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

        if (!int.TryParse(width, NumberStyles.None, CultureInfo.InvariantCulture, out int w) || !int.TryParse(height, NumberStyles.None, CultureInfo.InvariantCulture, out int h)
            || w <= 0 || h <= 0 || Math.Max(w, h) > ModelLimits.MaxTestSide || (long)w * h > ModelLimits.MaxTestPixels)
        {
            return (null, Problems.Invalid(new FieldError("width", string.Create(CultureInfo.InvariantCulture,
                $"Give the picture's width and height, at most {ModelLimits.MaxTestSide} pixels on its long side and {ModelLimits.MaxTestPixels} pixels in all."))));
        }

        if (pixels is null || pixels.Length != (long)w * h * 3)
        {
            return (null, Problems.Invalid(new FieldError("pixels", "The picture's rows must be width × height × 3 bytes of BGR.")));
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
/// the face's vector, in memory only, each under a random token, for the manager who uploaded it and the module it was for. A save of a
/// held photo is remembered with it, so the same save again answers the same. At most <see cref="MostHeld"/>, each for
/// <see cref="HeldFor"/>; nothing is written to the disk until a save, and nothing is kept of a photo never saved.
/// </summary>
public sealed class FacePhotoHolds(TimeProvider time)
{
    /// <summary>How long a preview may be saved.</summary>
    public static readonly TimeSpan HeldFor = TimeSpan.FromMinutes(10);

    /// <summary>The most photos held at once; the oldest goes first.</summary>
    public const int MostHeld = 32;

    /// <summary>The most photos one manager holds at once; their oldest goes first.</summary>
    public const int MostPerUser = 4;

    /// <summary>How often expired photos are swept out of memory, a request or not.</summary>
    public static readonly TimeSpan SweepEvery = TimeSpan.FromMinutes(1);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, FacePhotoHold> _held = new(StringComparer.Ordinal);

    /// <summary>Holds a face found in a photo; returns its token.</summary>
    public string Hold(string userId, string module, byte[] crop, IReadOnlyList<float> vector, string model, string modelVersion, double quality, int sizePx)
    {
        string token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        DateTimeOffset now = time.GetUtcNow();
        lock (_gate)
        {
            Sweep(now);
            while (_held.Count >= MostHeld)
            {
                _held.Remove(_held.MinBy(each => each.Value.At).Key);
            }

            _held[token] = new FacePhotoHold(userId, module, crop, [.. vector], model, modelVersion, quality, sizePx, now);
        }

        return token;
    }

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

    /// <summary>The photo held under the token for this manager and module; null when there is none (gone, saved long ago, or another's).</summary>
    public FacePhotoHold? Get(string? token, string userId, string module)
    {
        if (string.IsNullOrEmpty(token))
        {
            return null;
        }

        lock (_gate)
        {
            Sweep(time.GetUtcNow());
            return _held.TryGetValue(token, out FacePhotoHold? held) && held.UserId == userId && held.Module == module ? held : null;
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

/// <summary>A face held from an uploaded photo; <see cref="Saved"/> once a save made it a sample: the person, and whether the save made them.</summary>
public sealed class FacePhotoHold(string userId, string module, byte[] crop, float[] vector, string model, string modelVersion, double quality, int sizePx, DateTimeOffset at)
{
    public string UserId { get; } = userId;

    public string Module { get; } = module;

    public byte[] Crop { get; } = crop;

    public float[] Vector { get; } = vector;

    public string Model { get; } = model;

    public string ModelVersion { get; } = modelVersion;

    public double Quality { get; } = quality;

    public int SizePx { get; } = sizePx;

    public DateTimeOffset At { get; } = at;

    public (string IdentityId, bool Created)? Saved { get; set; }
}
