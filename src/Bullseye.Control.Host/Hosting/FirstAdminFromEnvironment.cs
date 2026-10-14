using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Hosting;

/// <summary>What the two variables came to at this start.</summary>
public enum FirstAdminOutcome
{
    /// <summary>No password is set. With no account, the web app's first-run screen makes one.</summary>
    NotAsked,

    /// <summary>An account exists already. The variables were not looked at further and changed nothing.</summary>
    AccountExists,

    /// <summary>The admin was made from the variables.</summary>
    Created,

    /// <summary>The variables are set and cannot be used; nobody was made. See <see cref="FirstAdminResult.Problems"/>.</summary>
    Refused,
}

/// <summary>The outcome, the user when one was made, and what is wrong when the variables were refused.</summary>
/// <param name="Outcome">What happened.</param>
/// <param name="User">The admin, when <see cref="FirstAdminOutcome.Created"/>.</param>
/// <param name="Problems">Sentences that name the variable at fault and never its value; safe to log.</param>
public sealed record FirstAdminResult(FirstAdminOutcome Outcome, UserRecord? User, IReadOnlyList<string> Problems);

/// <summary>
/// The first admin from <c>BULLSEYE_ADMIN_USER</c> and <c>BULLSEYE_ADMIN_PASSWORD</c> (decision D13),
/// made at the first start, while there is no account. Once an account exists the variables do
/// nothing: a later start with other values changes no name and no password, so the password
/// variable should be removed from the environment (the <c>.env</c> file, the compose file) after
/// the first start; while it stays there it is a password kept in clear beside the installation.
/// <para>
/// Without a password (unset or empty, whatever the user variable holds) nothing is asked of this
/// class: the first-run screen makes the account. The <c>.env</c> file as shipped is like that.
/// </para>
/// <para>
/// The password is never logged and is in no problem text here. A password that is set and
/// outside the rules (<see cref="AccountRules"/>), or set without a user name, makes nobody and is
/// reported as <see cref="FirstAdminOutcome.Refused"/>; the host should stop with that message
/// and not go on to an installation that its operator believes claimed and that whoever reaches
/// it first can claim on the first-run screen.
/// </para>
/// </summary>
public static class FirstAdminFromEnvironment
{
    public const string UserVariable = "BULLSEYE_ADMIN_USER";
    public const string PasswordVariable = "BULLSEYE_ADMIN_PASSWORD";

    /// <param name="accounts">The account store.</param>
    /// <param name="user">The value of <see cref="UserVariable"/>, or null when it is not set.</param>
    /// <param name="password">The value of <see cref="PasswordVariable"/>, or null when it is not set.</param>
    public static FirstAdminResult Apply(AccountStore accounts, string? user, string? password)
    {
        ArgumentNullException.ThrowIfNull(accounts);

        // The shipped .env names a user and leaves the password empty: that is "ask on the first-run screen".
        if (string.IsNullOrEmpty(password))
        {
            return new FirstAdminResult(FirstAdminOutcome.NotAsked, null, []);
        }

        if (accounts.AnyUser())
        {
            return new FirstAdminResult(FirstAdminOutcome.AccountExists, null, []);
        }

        if (string.IsNullOrWhiteSpace(user))
        {
            return Refused($"{PasswordVariable} is set and {UserVariable} is not: set both to make the first admin at start, or leave the password empty to make it on the first-run screen.");
        }

        List<string> problems =
        [
            .. AccountRules.Check(user, password).Select(problem =>
                $"{(problem.Path == AccountRules.NameField ? UserVariable : PasswordVariable)}: {problem.Message}"),
        ];
        if (problems.Count > 0)
        {
            return new FirstAdminResult(FirstAdminOutcome.Refused, null, problems);
        }

        // Null here means another start made the account between the check above and this insert.
        return accounts.CreateFirstAdmin(user!, password!) is { } made
            ? new FirstAdminResult(FirstAdminOutcome.Created, made, [])
            : new FirstAdminResult(FirstAdminOutcome.AccountExists, null, []);
    }

    private static FirstAdminResult Refused(string problem) => new(FirstAdminOutcome.Refused, null, [problem]);
}
