using System.Net;
using Bullseye.Control.Host.Stills;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>An encoder that returns a fixed picture (or what the test says) and counts its calls: no ffmpeg anywhere.</summary>
internal sealed class FakeStillEncoder : IStillEncoder
{
    /// <summary>The bytes of a picture: the JPEG start marker and some more.</summary>
    public static readonly byte[] Picture = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 0xFF, 0xD9];

    private int _calls;
    private int _active;

    public int Calls => Volatile.Read(ref _calls);

    /// <summary>Encodes running now (entered, not returned).</summary>
    public int Active => Volatile.Read(ref _active);

    /// <summary>What every call answers.</summary>
    public StillEncoding Answer { get; set; } = new StillEncoding.Jpeg(Picture);

    /// <summary>Set: a call waits for it before it answers.</summary>
    public TaskCompletionSource? Hold { get; set; }

    /// <summary>The slices received, as bytes, oldest first.</summary>
    public List<byte[]> Slices { get; } = [];

    /// <summary>The widths asked for, oldest first.</summary>
    public List<int> Widths { get; } = [];

    /// <summary>Set: every call answers a JPEG whose frame header says the width asked for (<see cref="SizedJpeg"/>), not <see cref="Answer"/>.</summary>
    public bool Sized { get; set; }

    /// <summary>
    /// The smallest JPEG that says its size: the start marker, a baseline frame header (SOF0) of <paramref name="width"/> by
    /// <paramref name="width"/> × 9 / 16 pixels with one component, and the end marker. Enough for <see cref="WidthOf"/>, as for any reader of JPEG headers.
    /// </summary>
    public static byte[] SizedJpeg(int width)
    {
        int height = width * 9 / 16;
        return [0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x0B, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 0x01, 0x01, 0x11, 0x00, 0xFF, 0xD9];
    }

    /// <summary>The width a JPEG's baseline or progressive frame header says, or null when it has none.</summary>
    public static int? WidthOf(byte[] jpeg)
    {
        int at = 2;
        while (at + 9 < jpeg.Length && jpeg[at] == 0xFF)
        {
            byte marker = jpeg[at + 1];
            int length = (jpeg[at + 2] << 8) | jpeg[at + 3];
            if (marker is 0xC0 or 0xC2)
            {
                return (jpeg[at + 7] << 8) | jpeg[at + 8];
            }

            at += 2 + length;
        }

        return null;
    }

    /// <summary>The privacy masks' pictures each call was given (null for none), oldest first.</summary>
    public List<string?> Masks { get; } = [];

    /// <summary>The JPEGs <see cref="MaskAsync"/> was given, oldest first.</summary>
    public List<byte[]> Masked { get; } = [];

    /// <summary>What <see cref="MaskAsync"/> answers: its input with these bytes after it unless set.</summary>
    public StillEncoding? MaskAnswer { get; set; }

    /// <summary>The bytes <see cref="MaskAsync"/> adds to say it masked.</summary>
    public static readonly byte[] MaskedMark = [0xFF, 0xFE, 0x4D];

    public Task<StillEncoding> EncodeAsync(Stream slice, int widthPx, CancellationToken cancellation) => EncodeAsync(slice, widthPx, null, cancellation);

    public Task<StillEncoding> MaskAsync(byte[] jpeg, string maskAddress, CancellationToken cancellation)
    {
        lock (Slices)
        {
            Masked.Add(jpeg);
            Masks.Add(maskAddress);
        }

        return Task.FromResult(MaskAnswer ?? new StillEncoding.Jpeg([.. jpeg, .. MaskedMark]));
    }

    public async Task<StillEncoding> EncodeAsync(Stream slice, int widthPx, string? maskAddress, CancellationToken cancellation)
    {
        using var copy = new MemoryStream();
        await slice.CopyToAsync(copy, cancellation);
        lock (Slices)
        {
            Slices.Add(copy.ToArray());
            Widths.Add(widthPx);
            Masks.Add(maskAddress);
        }

        Interlocked.Increment(ref _calls);
        Interlocked.Increment(ref _active);
        try
        {
            if (Hold is { } hold)
            {
                await hold.Task.WaitAsync(cancellation);
            }

            return Sized ? new StillEncoding.Jpeg(SizedJpeg(widthPx)) : Answer;
        }
        finally
        {
            Interlocked.Decrement(ref _active);
        }
    }
}

/// <summary>The media core's answers to a still request.</summary>
internal static class StillAnswers
{
    public const string AtHeader = "X-Bullseye-Still-At";

    /// <summary>The slice a media core would send: bytes that stand for the init segment and one fragment.</summary>
    public static readonly byte[] Slice = [.. Enumerable.Range(0, 300).Select(i => (byte)(i % 251))];

    /// <summary>The answer to a HEAD: the place.</summary>
    public static HttpResponseMessage Place(long keyframeMs, int length = 300)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
        response.Headers.Add(AtHeader, keyframeMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
        response.Content.Headers.ContentLength = length;
        response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("video/mp4");
        return response;
    }

    /// <summary>The answer to a GET: the slice.</summary>
    public static HttpResponseMessage Bytes(long keyframeMs, byte[]? slice = null)
    {
        slice ??= Slice;
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(slice) };
        response.Headers.Add(AtHeader, keyframeMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
        response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("video/mp4");
        return response;
    }

    /// <summary>A moment the media core answers a place for, and a slice for.</summary>
    public static Func<string, string, long, bool, HttpResponseMessage> KeyframeAt(long keyframeMs) =>
        (_, _, _, head) => head ? Place(keyframeMs) : Bytes(keyframeMs);

    public static HttpResponseMessage Status(HttpStatusCode status) => new(status);
}
