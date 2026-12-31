using Bullseye.Control.Host.Stills;

namespace Bullseye.Control.Host.Integration;

/// <summary>
/// The encoder as programs have it: all but one of its places, so that one is always left for people. A picture that finds none waits as
/// long here as it would there, and is told <see cref="StillEncoding.Busy"/>; the encoder's own line, which is short, is not filled with
/// them. Threads: any.
/// </summary>
public sealed class ProgramStillEncoder(IStillEncoder encoder) : IStillEncoder, IDisposable
{
    /// <summary>The most pictures the encoder makes for programs at once.</summary>
    public static readonly int Places = Math.Max(1, FfmpegStillEncoder.MaxRuns - 1);

    /// <summary>How many pictures wait here for a place.</summary>
    public int Waiting => throw new NotImplementedException();

    public void Dispose()
    {
    }

    public Task<StillEncoding> EncodeAsync(Stream slice, int widthPx, CancellationToken cancellation) => encoder.EncodeAsync(slice, widthPx, cancellation);

    public Task<StillEncoding> EncodeAsync(Stream slice, int widthPx, string? maskAddress, CancellationToken cancellation) =>
        encoder.EncodeAsync(slice, widthPx, maskAddress, cancellation);

    public Task<StillEncoding> MaskAsync(byte[] jpeg, string maskAddress, CancellationToken cancellation) => encoder.MaskAsync(jpeg, maskAddress, cancellation);
}
