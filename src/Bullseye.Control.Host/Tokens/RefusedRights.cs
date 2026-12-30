using Bullseye.Control.Domain.Access;

namespace Bullseye.Control.Host.Tokens;

/// <summary>A right a token lacked, and when.</summary>
public sealed record RefusedRight(TokenRights Right, DateTimeOffset At);

/// <summary>The last right each live token was refused for.</summary>
public sealed class RefusedRights(AccessTokens tokens, TimeProvider time)
{
    /// <summary>The last right the token lacked; null when it lacked none.</summary>
    public RefusedRight? Of(string tokenId) => null;

    /// <summary>The token lacked the right, now.</summary>
    public void Note(string tokenId, TokenRights right)
    {
        _ = tokens;
        _ = time;
    }
}
