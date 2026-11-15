namespace Bullseye.Control.Host.Stills;

/// <summary>
/// Turns the bytes of one recorded fragment into a JPEG. A seam because there are two: the real one starts ffmpeg, and the
/// unit tests' fake returns a fixed picture, so that no test needs ffmpeg.
/// </summary>
public interface IStillEncoder
{
    /// <summary>
    /// Feeds <paramref name="slice"/> (an init segment plus one fragment) to the encoder on stdin and returns one JPEG,
    /// <paramref name="widthPx"/> wide (one of <see cref="StillWidths"/>), its height keeping the picture's aspect ratio.
    /// </summary>
    Task<StillEncoding> EncodeAsync(Stream slice, int widthPx, CancellationToken cancellation);

    /// <summary>
    /// As <see cref="EncodeAsync(Stream, int, CancellationToken)"/>, with the camera's privacy masks laid over the picture:
    /// <paramref name="maskAddress"/> is their picture as a <c>data:</c> address; none when null.
    /// </summary>
    Task<StillEncoding> EncodeAsync(Stream slice, int widthPx, string? maskAddress, CancellationToken cancellation);

    /// <summary>A JPEG kept on the box (a best frame, a crop) with the privacy masks' picture laid over it, at its own size.</summary>
    Task<StillEncoding> MaskAsync(byte[] jpeg, string maskAddress, CancellationToken cancellation);
}

/// <summary>
/// The widths a still is made at: 320 px, the 1c default for every still, and 640 px for the zone editor's picture (1d Task 12a).
/// Each width is its own picture, with its own place in the cache.
/// </summary>
public static class StillWidths
{
    public const int Default = 320;
    public const int Large = 640;

    public static bool IsAllowed(int widthPx) => widthPx is Default or Large;
}

/// <summary>What the encoder made of a slice.</summary>
public abstract record StillEncoding
{
    /// <summary>One picture.</summary>
    public sealed record Jpeg(byte[] Bytes) : StillEncoding;

    /// <summary>No picture: the exit code was not zero, there was no frame, or the run was killed at the timeout. The reason holds no path.</summary>
    public sealed record Failed(string Reason) : StillEncoding;

    /// <summary>No run was started: as many wait for a place as may. The caller answers 429 and the page asks again.</summary>
    public sealed record Busy : StillEncoding;
}
