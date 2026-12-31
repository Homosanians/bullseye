using Bullseye.Control.Host.Stills;

namespace Bullseye.Control.Host.Integration;

/// <summary>
/// The encoder as programs have it: all but one of its places, so that one is always left for people. A picture that finds none waits as
/// long here as it would there, and is told <see cref="StillEncoding.Busy"/>; the encoder's own line, which is short, is not filled with
/// them. Threads: any.
/// </summary>
public sealed class ProgramStillEncoder(IStillEncoder encoder, TimeProvider time) : IStillEncoder, IDisposable
{
    /// <summary>The most pictures the encoder makes for programs at once.</summary>
    public static readonly int Places = Math.Max(1, FfmpegStillEncoder.MaxRuns - 1);

    private readonly SemaphoreSlim _places = new(Places, Places);
    private int _waiting;

    /// <summary>How many pictures wait here for a place.</summary>
    public int Waiting => Volatile.Read(ref _waiting);

    public void Dispose() => _places.Dispose();

    public Task<StillEncoding> EncodeAsync(Stream slice, int widthPx, CancellationToken cancellation) => EncodeAsync(slice, widthPx, null, cancellation);

    public Task<StillEncoding> EncodeAsync(Stream slice, int widthPx, string? maskAddress, CancellationToken cancellation) =>
        InPlaceAsync(() => encoder.EncodeAsync(slice, widthPx, maskAddress, cancellation), cancellation);

    public Task<StillEncoding> MaskAsync(byte[] jpeg, string maskAddress, CancellationToken cancellation) =>
        InPlaceAsync(() => encoder.MaskAsync(jpeg, maskAddress, cancellation), cancellation);

    private async Task<StillEncoding> InPlaceAsync(Func<Task<StillEncoding>> make, CancellationToken cancellation)
    {
        if (!_places.Wait(0, CancellationToken.None) && !await WaitAsync(cancellation).ConfigureAwait(false))
        {
            return new StillEncoding.Busy();
        }

        try
        {
            return await make().ConfigureAwait(false);
        }
        finally
        {
            _places.Release();
        }
    }

    /// <summary>True when a place came free in time.</summary>
    private async Task<bool> WaitAsync(CancellationToken cancellation)
    {
        using var patience = new CancellationTokenSource(FfmpegStillEncoder.WaitForPlace, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellation, patience.Token);
        Interlocked.Increment(ref _waiting);
        try
        {
            await _places.WaitAsync(either.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            Interlocked.Decrement(ref _waiting);
        }
    }
}
