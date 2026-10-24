namespace Bullseye.Control.Host.Audit;

/// <summary>
/// Decides how a refused sign-in is audited. Refusals from one address within a minute are one row with a count (fold key per
/// address). When more than <see cref="MostAddresses"/> distinct addresses are refused within a minute, the rest go to one row
/// between them, with the count and the address that has been refused most, so that a flood from many addresses cannot fill the log.
/// </summary>
public sealed class RefusedSignInFold
{
    /// <summary>How many distinct addresses get a row of their own in a minute.</summary>
    public const int MostAddresses = 20;

    private static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);
    private DateTimeOffset _windowStart;

    /// <summary>The entry to write for a refusal from <paramref name="address"/> (null when unknown) at <paramref name="now"/>.</summary>
    public AuditEntry Entry(string? address, DateTimeOffset now)
    {
        string key = address ?? "-";
        bool flood;
        string top;
        lock (_gate)
        {
            if (_counts.Count == 0 || now - _windowStart >= Window || now < _windowStart)
            {
                _counts.Clear();
                _windowStart = now;
            }

            _counts[key] = _counts.GetValueOrDefault(key) + 1;
            flood = _counts.Count > MostAddresses;
            top = _counts.MaxBy(pair => pair.Value).Key;
        }

        if (flood)
        {
            return new AuditEntry(AuditActions.SignInRefused, "refused", "user", null, null, null, null, $"Sign-ins were refused from more than {MostAddresses} addresses; most from {top}.", top == "-" ? null : top)
            {
                FoldKey = "sign_in_refused|*",
                FoldWithin = Window,
            };
        }

        return new AuditEntry(AuditActions.SignInRefused, "refused", "user", null, null, null, null, "A sign-in was refused.", address)
        {
            FoldKey = "sign_in_refused|" + key,
            FoldWithin = Window,
        };
    }
}
