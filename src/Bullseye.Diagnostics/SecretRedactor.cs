using System.Text.RegularExpressions;

namespace Bullseye.Diagnostics;

/// <summary>
/// Removes credentials from text before it is logged or printed: the user name and password in
/// front of the host, and a login written into the path or the query, as some cameras want it
/// (<c>/user=admin&amp;password=x&amp;channel=1.sdp</c>, <c>?user=admin&amp;pwd=x</c>,
/// <c>/user=admin_password=x_channel=1.sdp</c>).
/// </summary>
public static partial class SecretRedactor
{
    private const string Mask = "***";

    /// <summary>
    /// Returns the address without its user name and password. In the path and query, the value of
    /// every parameter named password, passwd, pwd or pass is replaced by <c>***</c>, and so is the
    /// value of user, username and usr when such a parameter stands next to them; everything else
    /// stays readable. Names are matched without regard to case and only as whole names. Text that
    /// is not an absolute address is treated the same way, so a sentence that quotes one is covered.
    /// </summary>
    public static string RedactAddress(string? address)
    {
        if (string.IsNullOrEmpty(address))
        {
            return string.Empty;
        }

        string text = address;
        if (Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) && !string.IsNullOrEmpty(uri.UserInfo))
        {
            text = new UriBuilder(uri) { UserName = string.Empty, Password = string.Empty }.Uri.ToString();
        }

        if (!PasswordParameter().IsMatch(text))
        {
            return text;
        }

        text = PasswordParameter().Replace(text, "${name}=" + Mask);
        return UserParameter().Replace(text, "${name}=" + Mask);
    }

    public static string RedactAddress(Uri? address) => address is null ? string.Empty : RedactAddress(address.OriginalString);

    /// <summary>True when the text carries a parameter that is named like a password, in a path, a query or anywhere else.</summary>
    public static bool HoldsPasswordParameter(string? text) => !string.IsNullOrEmpty(text) && PasswordParameter().IsMatch(text);

    // A value ends at the next separator, or where "_name=" begins: some cameras join parameters with underscores.
    [GeneratedRegex(@"(?<![A-Za-z])(?<name>password|passwd|pwd|pass)=[^&;/?#\s]*?(?=$|[&;/?#\s]|_[A-Za-z]+=)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PasswordParameter();

    [GeneratedRegex(@"(?<![A-Za-z])(?<name>username|user|usr)=[^&;/?#\s]*?(?=$|[&;/?#\s]|_[A-Za-z]+=)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UserParameter();
}
