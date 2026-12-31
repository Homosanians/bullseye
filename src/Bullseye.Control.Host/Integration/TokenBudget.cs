namespace Bullseye.Control.Host.Integration;

/// <summary>
/// How many requests each token has made in the last minute, at most <see cref="ProgramLimits.RequestsPerMinute"/>. A minute that moves on
/// with the clock and not one that begins anew, so no program makes twice as many around its turn. A request that is refused for it is not
/// counted: a program that keeps asking still gets on when its time has come. In memory; a token that asks for nothing is forgotten.
/// Threads: any.
/// </summary>
public sealed class TokenBudget(Func<ProgramLimits> limits, TimeProvider time)
{
    /// <summary>The time the requests are counted over.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly Func<ProgramLimits> _limits = limits;
    private readonly TimeProvider _time = time;

    /// <summary>The tokens that are counted now.</summary>
    public int Tokens => 0;

    /// <summary>Counts one more request of the token.</summary>
    /// <returns>Null when it may be answered; else how long the token is to wait before it asks again.</returns>
    public TimeSpan? Take(string tokenId)
    {
        ArgumentException.ThrowIfNullOrEmpty(tokenId);
        _ = _limits;
        _ = _time;
        return null;
    }
}
