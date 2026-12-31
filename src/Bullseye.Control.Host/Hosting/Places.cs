namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// A share of some work for callers that may not take all of it: <paramref name="count"/> places. Who finds them all taken waits
/// for one as long as <paramref name="patience"/>, or, when that is <see cref="Timeout.InfiniteTimeSpan"/>, until there is one. Threads: any.
/// </summary>
public sealed class Places(int count, TimeSpan patience, TimeProvider time) : IDisposable
{
    private readonly SemaphoreSlim _places = new(count, count);
    private int _waiting;

    /// <summary>How many wait for a place.</summary>
    public int Waiting => Volatile.Read(ref _waiting);

    public void Dispose() => _places.Dispose();

    /// <summary>A place, to be disposed when the work is done; null when none came free in time.</summary>
    public async Task<IDisposable?> EnterAsync(CancellationToken cancellation) =>
        _places.Wait(0, CancellationToken.None) || await WaitAsync(cancellation).ConfigureAwait(false) ? new Place(_places) : null;

    private async Task<bool> WaitAsync(CancellationToken cancellation)
    {
        // Without a limit there is nothing to time, so no timer is started.
        using CancellationTokenSource over = patience == Timeout.InfiniteTimeSpan ? new() : new(patience, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellation, over.Token);

        // Counted once it stands in the line: whoever reads the count may rely on that. When the call itself throws, nobody waits.
        Task place = _places.WaitAsync(either.Token);
        Interlocked.Increment(ref _waiting);
        try
        {
            await place.ConfigureAwait(false);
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
