namespace Bullseye.Control.Host.Api;

/// <summary>
/// How many filter previews (saved and draft) run at once on the box: <see cref="MaxAtOnce"/>. One more waits up to <see cref="Wait"/>, then is
/// asked to come back (429 with <c>Retry-After</c>), so a burst of editors cannot hold the log database's readers.
/// </summary>
public sealed class FilterPreviewGate : IDisposable
{
    /// <summary>Previews running at once at most (PR 137's review).</summary>
    public const int MaxAtOnce = 2;

    /// <summary>How long one more preview waits for a slot.</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(1);

    /// <summary>What <c>Retry-After</c> says, in seconds.</summary>
    public const int RetryAfterSeconds = 1;

    private readonly SemaphoreSlim _slots = new(MaxAtOnce, MaxAtOnce);

    /// <summary>Takes a slot, waiting up to <see cref="Wait"/>; false when none came free.</summary>
    public Task<bool> EnterAsync(CancellationToken cancellation) => _slots.WaitAsync(Wait, cancellation);

    /// <summary>Gives a slot back.</summary>
    public void Leave() => _slots.Release();

    public void Dispose() => _slots.Dispose();
}
