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

    public async Task<StillEncoding> EncodeAsync(Stream slice, CancellationToken cancellation)
    {
        using var copy = new MemoryStream();
        await slice.CopyToAsync(copy, cancellation);
        lock (Slices)
        {
            Slices.Add(copy.ToArray());
        }

        Interlocked.Increment(ref _calls);
        Interlocked.Increment(ref _active);
        try
        {
            if (Hold is { } hold)
            {
                await hold.Task.WaitAsync(cancellation);
            }

            return Answer;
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
