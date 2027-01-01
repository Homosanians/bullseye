using Bullseye.Control.Domain.Access;

namespace Bullseye.Control.Host.Tokens;

/// <summary>Watches the program a stream was opened by, for as long as the stream is open: an access token's, or an added module.</summary>
public interface IProgramWatch : IDisposable
{
    /// <summary>Cancelled when the program is refused from now on.</summary>
    CancellationToken Ended { get; }

    /// <summary>Why it ended, in the word its stream is closed with; null while it has not.</summary>
    string? Reason { get; }

    /// <summary>
    /// What the last look found, at most <see cref="TokenWatch.Interval"/> ago while the store answers; null before the first, and once the program
    /// is refused. <see cref="Reason"/> says why by then, though <see cref="Ended"/> may be cancelled a moment later.
    /// </summary>
    Principal? Current { get; }

    /// <summary>
    /// Whom to decide on as things are now; null when the program is refused, and then <see cref="Ended"/> is cancelled. It throws when the store
    /// cannot be asked.
    /// </summary>
    Principal? Look();
}

/// <summary>
/// The looking that every watch does: when it is told of a change, every <see cref="TokenWatch.Interval"/>, and at each <see cref="Look"/>. It asks
/// each time, as much that ends a program is told to nobody.
/// </summary>
internal sealed class ProgramWatch : IProgramWatch
{
    private readonly Func<(Principal? Who, string? Reason)> _find;
    private readonly CancellationTokenSource _ended = new();
    private readonly ITimer _timer;
    private readonly Lock _looking = new();
    private Principal? _current;
    private string? _reason;
    private int _disposed;

    /// <param name="find">Whom to decide on now, or nobody and the reason.</param>
    public ProgramWatch(Func<(Principal? Who, string? Reason)> find, TimeProvider time)
    {
        _find = find;
        Ended = _ended.Token;
        _timer = time.CreateTimer(_ => Check(), null, TokenWatch.Interval, TokenWatch.Interval);
    }

    public CancellationToken Ended { get; }

    public string? Reason => Volatile.Read(ref _reason);

    public Principal? Current => Volatile.Read(ref _current);

    public Principal? Look()
    {
        Principal? who;

        // One at a time, so that an older look never takes the place of a newer one.
        lock (_looking)
        {
            (who, string? reason) = _find();
            if (who is null)
            {
                // Before anybody can see that there is nobody: who then ends the stream finds out why. The first reason stands, for it is what
                // ended it.
                Interlocked.CompareExchange(ref _reason, reason, null);
            }

            Volatile.Write(ref _current, who);
        }

        if (who is null)
        {
            End();
        }

        return who;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _timer.Dispose();
        _ended.Dispose();
    }

    /// <summary>To be called at a change. Off the thread that made it: that request does not wait for every open stream's look.</summary>
    public void Told() => ThreadPool.UnsafeQueueUserWorkItem(static watch => watch.Check(), this, preferLocal: false);

    private void Check()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            _ = Look();
        }
        catch (Exception error) when (error is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or ObjectDisposedException)
        {
            // The database could not be asked just now (or is closing with the host): looked at again next time.
        }
    }

    /// <summary>Outside the lock: whoever listens may do anything, and look again too.</summary>
    private void End()
    {
        try
        {
            _ended.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The stream ended meanwhile.
        }
    }
}
