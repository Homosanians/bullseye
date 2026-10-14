namespace Bullseye.Control.Host.Store;

/// <summary>What is wrong with a user name or a password. The message is plain text and never holds the value.</summary>
/// <param name="Path">The field of the request it is about: <c>username</c> or <c>password</c>.</param>
/// <param name="Message">A sentence for the user.</param>
public sealed record AccountProblem(string Path, string Message);

/// <summary>
/// What a user name and a password must be. A name is 1 to <see cref="MaxNameLength"/> characters
/// after the spaces around it are dropped, with no control characters; it is compared without
/// regard to case. A password is <see cref="PasswordHasher.MinPasswordLength"/> to
/// <see cref="PasswordHasher.MaxPasswordLength"/> characters, of any kind: length is what makes a
/// password hard to guess, and a rule about digits and signs only makes it hard to remember.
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

        if (CheckPassword(password) is { } passwordProblem)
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

        return trimmed.Any(char.IsControl)
            ? new AccountProblem(NameField, "The user name must not hold control characters such as a tab or a line break.")
            : null;
    }

    public static AccountProblem? CheckPassword(string? password)
    {
        int length = (password ?? string.Empty).Length;
        if (length < PasswordHasher.MinPasswordLength)
        {
            return new AccountProblem(PasswordField, $"The password must have at least {PasswordHasher.MinPasswordLength} characters.");
        }

        return length > PasswordHasher.MaxPasswordLength
            ? new AccountProblem(PasswordField, $"The password must have at most {PasswordHasher.MaxPasswordLength} characters.")
            : null;
    }
}
