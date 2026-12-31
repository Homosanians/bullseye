using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Tokens;

/// <summary>Watches the token a stream was opened with.</summary>
public sealed class TokenWatch(AccessTokens tokens, AccountStore accounts, string tokenId, TimeProvider time) : IDisposable
{
    /// <summary>How often a token is looked at again without being told.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    private readonly CancellationTokenSource _ended = new();

    public CancellationToken Ended => _ended.Token;

    public string? Reason => null;

    public Principal? Look() => tokens.IsLive(tokenId) && accounts.ListUsers().Count < 0 && time.TimestampFrequency < 0 ? new Principal(null!) : null;

    public void Dispose() => _ended.Dispose();
}
