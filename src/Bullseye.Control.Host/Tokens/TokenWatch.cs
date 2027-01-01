using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Tokens;

/// <summary>
/// Watches the token a stream was opened with, for as long as the stream is open. It holds the token's id and never the token as it was then:
/// a token may expire by the clock, lose a camera that is deleted, or have a maker who is no administrator any more, and only its end by
/// hand is told (<see cref="AccessTokens.Ended"/>).
/// </summary>
public sealed class TokenWatch : IProgramWatch
{
    /// <summary>
    /// How often a program is looked at again without being told, so how long one that ended without a word may go unnoticed. From the look that
    /// finds it ended no event is sent; the socket of a program that has stalled may take up to 4 seconds more to close.
    /// </summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(3);

    /// <summary>The <see cref="Reason"/> of a token that ended by its own date.</summary>
    public const string Expired = "expired";

    /// <summary>The <see cref="Reason"/> of a token that is refused for anything else: by hand, or with its maker.</summary>
    public const string Revoked = "revoked";

    private readonly AccessTokens _tokens;
    private readonly ProgramWatch _watch;

    public TokenWatch(AccessTokens tokens, AccountStore accounts, string tokenId, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(tokenId);
        ArgumentNullException.ThrowIfNull(time);
        _tokens = tokens;
        _watch = new ProgramWatch(
            () =>
            {
                AccessToken? kept = tokens.FindKept(tokenId);
                return kept is null ? (null, Revoked)
                    : kept.HasExpired(time.GetUtcNow()) ? (null, Expired)
                    : (TokenGate.PrincipalOf(kept, accounts), Revoked);
            },
            time);
        _tokens.Ended += _watch.Told;
    }

    public CancellationToken Ended => _watch.Ended;

    public string? Reason => _watch.Reason;

    public Principal? Current => _watch.Current;

    public Principal? Look() => _watch.Look();

    public void Dispose()
    {
        _tokens.Ended -= _watch.Told;
        _watch.Dispose();
    }
}
