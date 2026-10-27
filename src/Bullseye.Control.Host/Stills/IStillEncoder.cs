namespace Bullseye.Control.Host.Stills;

/// <summary>
/// Turns the bytes of one recorded fragment into a JPEG. A seam because there are two: the real one starts ffmpeg, and the
/// unit tests' fake returns a fixed picture, so that no test needs ffmpeg.
/// </summary>
public interface IStillEncoder
{
    /// <summary>Feeds <paramref name="slice"/> (an init segment plus one fragment) to the encoder on stdin and returns one JPEG.</summary>
    Task<StillEncoding> EncodeAsync(Stream slice, CancellationToken cancellation);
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
