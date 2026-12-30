using Bullseye.Control.Domain.Access;

namespace Bullseye.Control.Host.Tokens;

/// <summary>A right a token lacked, and when.</summary>
public sealed record RefusedRight(TokenRights Right, DateTimeOffset At);

/// <summary>
/// The last right each token was refused for, to show beside the token: whoever set the program up sees what its token needs. In memory: a
/// restart forgets it, and the program's next try brings it back. Only the ids of tokens that are not revoked are kept, so there are never
/// more entries than tokens. Threads: any.
/// </summary>
public sealed class RefusedRights
{
    private readonly AccessTokens _tokens;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, RefusedRight> _last = new(StringComparer.Ordinal);

    public RefusedRights(AccessTokens tokens, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(time);
        _tokens = tokens;
        _time = time;
        tokens.Ended += ForgetRevoked;
    }

    /// <summary>The last right the token lacked; null when it lacked none since the start.</summary>
    public RefusedRight? Of(string tokenId)
    {
        ArgumentNullException.ThrowIfNull(tokenId);
        lock (_gate)
        {
            return _last.GetValueOrDefault(tokenId);
        }
    }

    /// <summary>The live token lacked the right, now.</summary>
    public void Note(string tokenId, TokenRights right)
    {
        ArgumentNullException.ThrowIfNull(tokenId);
        bool first;
        lock (_gate)
        {
            first = !_last.ContainsKey(tokenId);
            _last[tokenId] = new RefusedRight(right, _time.GetUtcNow());
        }

        // Revoked while it was being refused: its end has been told already, and would not be told again.
        if (first && !_tokens.IsLive(tokenId))
        {
            lock (_gate)
            {
                _last.Remove(tokenId);
            }
        }
    }

    /// <summary>An expired token stays: it is still listed, and may be extended.</summary>
    private void ForgetRevoked()
    {
        lock (_gate)
        {
            if (_last.Count == 0)
            {
                return;
            }

            // Read inside the lock: a token made and refused after the list was read would be taken for a revoked one.
            HashSet<string> kept = [.. _tokens.List().Select(token => token.Id)];
            foreach (string id in _last.Keys.Where(id => !kept.Contains(id)).ToList())
            {
                _last.Remove(id);
            }
        }
    }
}
