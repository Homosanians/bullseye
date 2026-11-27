namespace Bullseye.Control.Host.Audit;

/// <summary>
/// The structured references an audit row's target holds. A row about a person stores <c>identity:&lt;id&gt;</c> in its
/// target and <see cref="Placeholder"/> in its words where the name was; the name is read when the row is shown (<see cref="AuditRenderer"/>),
/// so a person deleted later is never named by the log, and a rename shows in every row.
/// </summary>
public static class AuditTargets
{
    /// <summary>Where a row's words name the person its target refers to.</summary>
    public const string Placeholder = "{target}";

    /// <summary>What a typed text holding <see cref="Placeholder"/> says in its place, so it never stands for the person.</summary>
    private const string Neutral = "(target)";

    private const string IdentityPrefix = "identity:";

    /// <summary>The target of a row about the identity <paramref name="id"/>.</summary>
    /// <exception cref="ArgumentException">The id is not an id (letters, digits, '-' and '_'), or the reference would not fit a target.</exception>
    public static string Identity(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (!IsId(id) || IdentityPrefix.Length + id.Length > AuditLog.MaxTarget)
        {
            throw new ArgumentException("An identity's id is letters, digits, '-' and '_', short enough to fit an audit target.", nameof(id));
        }

        return IdentityPrefix + id;
    }

    /// <summary>The identity id a target refers to; false for any other target (a cut one too).</summary>
    public static bool TryIdentity(string? target, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? id)
    {
        id = null;
        if (target is null || !target.StartsWith(IdentityPrefix, StringComparison.Ordinal) || target.Length > AuditLog.MaxTarget)
        {
            return false;
        }

        string rest = target[IdentityPrefix.Length..];
        if (!IsId(rest))
        {
            return false;
        }

        id = rest;
        return true;
    }

    /// <summary>A typed text (a list's name, a user's name) as a person row's words hold it: never with <see cref="Placeholder"/>.</summary>
    public static string Plain(string? text) => (text ?? string.Empty).Replace(Placeholder, Neutral, StringComparison.Ordinal);

    private static bool IsId(string value) =>
        value.Length > 0 && value.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or '-' or '_');
}
