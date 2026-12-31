namespace Bullseye.Control.Host.Stills;

/// <summary>
/// A share of the picture making for callers that may not take all of it: <paramref name="count"/> places. A place is held from before the
/// slice is read from the recorder until the picture is encoded, so a caller without one reads no slice and takes nothing from the encoder.
/// Where the keyframe is, is looked up before, and that may still take a read of the recorder. A caller waits for a place as long as a
/// picture waits for the encoder (<see cref="FfmpegStillEncoder.WaitForPlace"/>). With a place it then stands in the encoder's own line like
/// everybody, and may wait there as long again when other callers have the encoder. Threads: any.
/// </summary>
public sealed class StillPlaces(int count, TimeProvider time) : IDisposable
{
    private readonly SemaphoreSlim _places = new(count, count);
    private int _waiting;

    /// <summary>How many wait for a place.</summary>
    public int Waiting => Volatile.Read(ref _waiting);

    public void Dispose() => _places.Dispose();

    /// <summary>A place, to be disposed when the picture is made; null when none came free in time.</summary>
    public async Task<IDisposable?> EnterAsync(CancellationToken cancellation) =>
        _places.Wait(0, CancellationToken.None) || await WaitAsync(cancellation).ConfigureAwait(false) ? new Place(_places) : null;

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

    private sealed class Place(SemaphoreSlim places) : IDisposable
    {
        private int _left;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _left, 1) == 0)
            {
                places.Release();
            }
        }
    }
}
