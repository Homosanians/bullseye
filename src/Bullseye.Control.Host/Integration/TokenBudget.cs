namespace Bullseye.Control.Host.Integration;

/// <summary>
/// How many requests each program, a token or an added module, has made in the last minute, at most <see cref="ProgramLimits.RequestsPerMinute"/>. A minute that moves on
/// with the clock and not one that begins anew, so no program makes twice as many around its turn. A request that is refused for it is not
/// counted: a program that keeps asking still gets on when its time has come. In memory; a token that asks for nothing is forgotten.
/// Threads: any.
/// </summary>
public sealed class TokenBudget(Func<ProgramLimits> limits, TimeProvider time)
{
    /// <summary>The time the requests are counted over.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly Lock _gate = new();

    /// <summary>When each token made its requests, oldest first.</summary>
    private readonly Dictionary<string, Queue<long>> _made = new(StringComparer.Ordinal);
    private long _swept = time.GetTimestamp();

    /// <summary>The tokens that are counted now.</summary>
    public int Tokens
    {
        get
        {
            lock (_gate)
            {
                return _made.Count;
            }
        }
    }

    /// <summary>Counts one more request of the token.</summary>
    /// <returns>Null when it may be answered; else how long the token is to wait before it asks again.</returns>
    public TimeSpan? Take(string tokenId)
    {
        ArgumentException.ThrowIfNullOrEmpty(tokenId);
        int most = limits().RequestsPerMinute;
        lock (_gate)
        {
            long now = time.GetTimestamp();
            Sweep(now);
            if (!_made.TryGetValue(tokenId, out Queue<long>? made))
            {
                _made[tokenId] = made = new Queue<long>();
            }

            Forget(made, now);
            if (made.Count >= most)
            {
                // More than the limit when it was lowered meanwhile: as many have to go as leave room for one.
                return Window - time.GetElapsedTime(made.ElementAt(made.Count - most), now);
            }

            made.Enqueue(now);
            return null;
        }
    }

    private void Forget(Queue<long> made, long now)
    {
        while (made.TryPeek(out long oldest) && time.GetElapsedTime(oldest, now) >= Window)
        {
            made.Dequeue();
        }
    }

    /// <summary>Lets go of the tokens that made no request in the last minute, once a minute.</summary>
    private void Sweep(long now)
    {
        if (time.GetElapsedTime(_swept, now) < Window)
        {
            return;
        }

        _swept = now;
        foreach ((string token, Queue<long> made) in _made)
        {
            Forget(made, now);
            if (made.Count == 0)
            {
                _made.Remove(token);
            }
        }
    }
}
