using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Tokens;

/// <summary>
/// Watches the token a stream was opened with, for as long as the stream is open. It holds the token's id and never the token as it was then:
/// a token may expire by the clock, lose a camera that is deleted, or have a maker who is no administrator any more, and only its end by
/// hand is told (<see cref="AccessTokens.Ended"/>). So it asks the store each time: when it is told, every <see cref="Interval"/>, and at each
/// <see cref="Look"/>.
/// </summary>
public sealed class TokenWatch : IDisposable
{
    /// <summary>
    /// How often a token is looked at again without being told, so how long one that ended without a word may go unnoticed. From the look that
    /// finds it ended no event is sent; the socket of a program that has stalled may take up to 4 seconds more to close.
    /// </summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(3);

    /// <summary>The <see cref="Reason"/> of a token that ended by its own date.</summary>
    public const string Expired = "expired";

    /// <summary>The <see cref="Reason"/> of a token that is refused for anything else: by hand, or with its maker.</summary>
    public const string Revoked = "revoked";

    private readonly AccessTokens _tokens;
    private readonly AccountStore _accounts;
    private readonly string _tokenId;
    private readonly TimeProvider _time;
    private readonly CancellationTokenSource _ended = new();
    private readonly ITimer _timer;
    private readonly Lock _looking = new();
    private Principal? _current;
    private string? _reason;
    private int _disposed;

    public TokenWatch(AccessTokens tokens, AccountStore accounts, string tokenId, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(tokenId);
        ArgumentNullException.ThrowIfNull(time);
        _tokens = tokens;
        _accounts = accounts;
        _tokenId = tokenId;
        _time = time;
        Ended = _ended.Token;
        _tokens.Ended += Told;
        _timer = time.CreateTimer(_ => Check(), null, Interval, Interval);
    }

    /// <summary>Cancelled when the token is refused from now on.</summary>
    public CancellationToken Ended { get; }

    /// <summary>Why it ended: <see cref="Expired"/> or <see cref="Revoked"/>; null while it has not.</summary>
    public string? Reason => Volatile.Read(ref _reason);

    /// <summary>
    /// What the last look found, at most <see cref="Interval"/> ago while the store answers; null before the first, and once the token is refused.
    /// <see cref="Reason"/> says why by then, though <see cref="Ended"/> may be cancelled a moment later.
    /// </summary>
    public Principal? Current => Volatile.Read(ref _current);

    /// <summary>
    /// Whom the token acts for as things are now, with the cameras it still has; null when it is refused, and then <see cref="Ended"/> is
    /// cancelled. It throws when the store cannot be asked.
    /// </summary>
    public Principal? Look()
    {
        Principal? who;
        bool expired;

        // One at a time, so that an older look never takes the place of a newer one.
        lock (_looking)
        {
            AccessToken? kept = _tokens.FindKept(_tokenId);
            expired = kept is not null && kept.HasExpired(_time.GetUtcNow());
            who = kept is null || expired ? null : TokenGate.PrincipalOf(kept, _accounts);
            if (who is null)
            {
                // Before anybody can see that there is nobody: who then ends the stream finds out why. The first reason stands, for it is what
                // ended it.
                Interlocked.CompareExchange(ref _reason, expired ? Expired : Revoked, null);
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

        _tokens.Ended -= Told;
        _timer.Dispose();
        _ended.Dispose();
    }

    /// <summary>Off the thread that revoked the token: that request does not wait for every open stream's look.</summary>
    private void Told() => ThreadPool.UnsafeQueueUserWorkItem(static watch => watch.Check(), this, preferLocal: false);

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
