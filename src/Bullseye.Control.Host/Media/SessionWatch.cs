using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Media;

/// <summary>
/// Watches the session a live or preview socket was opened with, for as long as the socket is relayed:
/// <see cref="Ended"/> is cancelled once the session no longer opens (<see cref="AccountStore.FindSession"/>
/// answers null). It looks at once when the store says sessions were ended on purpose (sign-out, password
/// change), and every <see cref="Interval"/> on the injected clock for a session that lapsed by time.
/// The token is held only for as long as the socket is, and never logged.
/// </summary>
public sealed class SessionWatch : IDisposable
{
    /// <summary>How often a session is looked at again without being told.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly AccountStore _accounts;
    private readonly string? _token;
    private readonly CancellationTokenSource _ended = new();
    private readonly ITimer _timer;
    private int _disposed;

    public SessionWatch(AccountStore accounts, string? sessionToken, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(time);
        _accounts = accounts;
        _token = sessionToken;
        _accounts.SessionsEnded += Told;
        _timer = time.CreateTimer(_ => Check(), null, Interval, Interval);

        // A session that ended between the upgrade and this watch is not left for the first interval.
        Check();
    }

    /// <summary>Cancelled when the session has ended.</summary>
    public CancellationToken Ended => _ended.Token;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _accounts.SessionsEnded -= Told;
        _timer.Dispose();
        _ended.Dispose();
    }

    /// <summary>Off the thread that ended the sessions: a sign-out does not wait for every open socket's look.</summary>
    private void Told() => ThreadPool.UnsafeQueueUserWorkItem(static watch => watch.Check(), this, preferLocal: false);

    private void Check()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            if (_accounts.FindSession(_token, touch: false) is not null)
            {
                return;
            }
        }
        catch (Exception error) when (error is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or ObjectDisposedException)
        {
            // The database could not be asked just now (or is closing with the host): look again next time.
            return;
        }

        try
        {
            _ended.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The socket ended meanwhile.
        }
    }
}
