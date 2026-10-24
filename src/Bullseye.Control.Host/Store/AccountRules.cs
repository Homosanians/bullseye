using System.Globalization;
using System.Text;

namespace Bullseye.Control.Host.Store;

/// <summary>What is wrong with a user name or a password. The message is plain text and never holds the value.</summary>
/// <param name="Path">The field of the request it is about: <c>username</c> or <c>password</c>.</param>
/// <param name="Message">A sentence for the user.</param>
public sealed record AccountProblem(string Path, string Message);

/// <summary>
/// What a user name and a password must be, and when two names are the same name.
/// <para>
/// A name is 1 to <see cref="MaxNameLength"/> characters after the spaces around it are dropped,
/// well-formed text, with no control characters and no invisible formatting characters (a
/// zero-width space, a direction override: two names must not look alike and differ). Two names
/// are the same when their comparison forms are equal (<see cref="NameKey"/>): Unicode
/// normalisation form KC, then upper case by the invariant culture. So <c>José</c>, <c>JOSÉ</c>
/// and the same letters typed with a separate accent are one name. The store keeps that form in
/// a unique column and the sign-in throttle counts by it: there is one idea of "the same name".
/// </para>
/// <para>
/// A password is <see cref="PasswordHasher.MinPasswordLength"/> to
/// <see cref="PasswordHasher.MaxPasswordLength"/> characters in normalisation form KC, well-formed
/// text, not only spaces and not the user name. No kind of character is asked for: length is what
/// makes a password hard to guess, and a rule about digits and signs only makes it hard to remember.
/// </para>
/// </summary>
public static class AccountRules
{
    public const int MaxNameLength = 64;

    public const string NameField = "username";
    public const string PasswordField = "password";

    /// <summary>Every problem with the two; empty when both are fine.</summary>
    public static IReadOnlyList<AccountProblem> Check(string? name, string? password)
    {
        var problems = new List<AccountProblem>(2);
        if (CheckName(name) is { } nameProblem)
        {
            problems.Add(nameProblem);
        }

        if (CheckPassword(password, name) is { } passwordProblem)
        {
            problems.Add(passwordProblem);
        }

        return problems;
    }

    public static AccountProblem? CheckName(string? name)
    {
        string trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length is 0 or > MaxNameLength)
        {
            return new AccountProblem(NameField, $"Give a user name of 1 to {MaxNameLength} characters.");
        }

        if (NameKey(trimmed) is null)
        {
            return new AccountProblem(NameField, "The user name holds something that is not text.");
        }

        if (trimmed.Any(char.IsControl))
        {
            return new AccountProblem(NameField, "The user name must not hold control characters such as a tab or a line break.");
        }

        return trimmed.Any(character => char.GetUnicodeCategory(character) == UnicodeCategory.Format)
            ? new AccountProblem(NameField, "The user name must not hold invisible characters.")
            : null;
    }

    /// <param name="password">The password.</param>
    /// <param name="name">The user name it is for, when known: the password must not be that name.</param>
    public static AccountProblem? CheckPassword(string? password, string? name = null)
    {
        string typed = password ?? string.Empty;
        if (!IsWellFormed(typed))
        {
            return new AccountProblem(PasswordField, "The password holds something that is not text.");
        }

        if (!PasswordHasher.TryPrepare(typed, out string prepared))
        {
            return new AccountProblem(PasswordField, $"The password must have at most {PasswordHasher.MaxPasswordLength} characters.");
        }

        if (prepared.Length < PasswordHasher.MinPasswordLength)
        {
            return new AccountProblem(PasswordField, $"The password must have at least {PasswordHasher.MinPasswordLength} characters.");
        }

        if (string.IsNullOrWhiteSpace(prepared))
        {
            return new AccountProblem(PasswordField, "The password must not be spaces only.");
        }

        return NameKey(name) is { } nameKey && NameKey(prepared) == nameKey
            ? new AccountProblem(PasswordField, "The password must not be the user name.")
            : null;
    }

    /// <summary>
    /// The comparison form of a name: the spaces around it dropped, normalisation form KC, upper
    /// case by the invariant culture. Null when the text cannot be a name's (empty, longer than
    /// <see cref="MaxNameLength"/>, not well-formed UTF-16). Never throws.
    /// </summary>
    public static string? NameKey(string? name)
    {
        string trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length is 0 or > MaxNameLength || !IsWellFormed(trimmed))
        {
            return null;
        }

        try
        {
            return trimmed.Normalize(NormalizationForm.FormKC).ToUpperInvariant();
        }
        catch (ArgumentException)
        {
            // Normalize refuses a few code points the surrogate check lets by; such a text is nobody's name.
            return null;
        }
    }

    /// <summary>
    /// Makes sure this process normalises text at all. Under invariant globalization
    /// (<c>DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1</c>, <c>InvariantGlobalization</c> in a project
    /// file, or an image without the ICU libraries) <see cref="string.Normalize()"/> gives its
    /// input back unchanged and reports nothing. Names would then be compared, and passwords
    /// hashed, as they were typed: the stored format would depend on the image. So whatever keeps
    /// names or hashes checks this once when it is made, and refuses to start without it.
    /// </summary>
    /// <returns>True, always: for a field initialiser.</returns>
    /// <exception cref="InvalidOperationException">Text is not normalised in this process.</exception>
    internal static bool RequireNormalisation() =>
        RequireNormalisation(static text => text.Normalize(NormalizationForm.FormKC));

    /// <summary>The same check against a given normaliser, so that a test can stand in one that does nothing.</summary>
    internal static bool RequireNormalisation(Func<string, string> normalise)
    {
        ArgumentNullException.ThrowIfNull(normalise);

        // A letter and its accent, typed apart, must become the one character.
        return string.Equals(normalise("é"), "é", StringComparison.Ordinal)
            ? true
            : throw new InvalidOperationException(
                "This process does not normalise Unicode text: it runs with invariant globalization "
                + "(DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 or InvariantGlobalization), or the ICU libraries are missing. "
                + "User names and passwords would be stored in another form than on a full installation. "
                + "Turn invariant globalization off and install ICU.");
    }

    public const int MaxEmailLength = 254;

    public const string EmailField = "email";

    /// <summary>
    /// What is wrong with an e-mail address, or null when it is fine (or empty: an empty address is none). The
    /// rule is deliberately plain: one <c>@</c>, something before it, a dotted domain after it, no spaces, no
    /// control characters, at most <see cref="MaxEmailLength"/> characters. Whether it is delivered is the mail
    /// server's affair.
    /// </summary>
    public static AccountProblem? CheckEmail(string? email)
    {
        string trimmed = (email ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        bool plain = trimmed.Length <= MaxEmailLength
            && IsWellFormed(trimmed)
            && !trimmed.Any(character => char.IsControl(character) || char.IsWhiteSpace(character) || character is ',' or ';' or '<' or '>' or '"');
        int at = trimmed.IndexOf('@', StringComparison.Ordinal);
        bool shaped = plain
            && at is > 0 and <= 64
            && at == trimmed.LastIndexOf('@')
            && trimmed[(at + 1)..] is { Length: >= 3 } domain
            && domain.Contains('.', StringComparison.Ordinal)
            && !domain.StartsWith('.')
            && !domain.EndsWith('.')
            && !domain.Contains("..", StringComparison.Ordinal);
        return shaped ? null : new AccountProblem(EmailField, "Give an e-mail address such as name@example.com, or leave it empty.");
    }

    /// <summary>The comparison form of an e-mail address (trimmed, normalisation form KC, lower case), or null for none. Two addresses are the same when their forms are equal.</summary>
    public static string? EmailKey(string? email)
    {
        string trimmed = (email ?? string.Empty).Trim();
        if (trimmed.Length is 0 or > MaxEmailLength || !IsWellFormed(trimmed))
        {
            return null;
        }

        try
        {
            return trimmed.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>True when the text is well-formed UTF-16: every half of a surrogate pair has its other half.</summary>
    internal static bool IsWellFormed(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1]))
                {
                    return false;
                }

                i++;
            }
            else if (char.IsLowSurrogate(text[i]))
            {
                return false;
            }
        }

        return true;
    }
}
