using System.Text;

namespace Bullseye.Diagnostics;

/// <summary>
/// A stream address typed with its login in it, and the stored form of it.
/// <list type="bullet">
/// <item>A login before the host (<c>rtsp://user:pass@host/path</c>) is taken out: the address is kept
/// without it, and the user name and password go where typed ones go. A password may hold <c>@</c> and
/// <c>:</c> as typed, or any character percent-encoded; <c>/</c>, <c>?</c> and <c>#</c> must be encoded.</item>
/// <item>A login in the query (<c>?user=…&amp;password=…</c>, <c>?username=…&amp;pwd=…</c>), for cameras that
/// accept nothing else, is taken out the same way, and its values are replaced by the placeholders
/// <see cref="UserPlaceholder"/> and <see cref="PasswordPlaceholder"/>. The address is stored with the
/// placeholders, and <see cref="Fill"/> puts the login back only when the stream is dialled.</item>
/// </list>
/// A login anywhere else (in the path, in the fragment) is not taken out, and such an address is still refused.
/// </summary>
public static class StreamLogin
{
    /// <summary>Where the user name was in a query, as stored: <c>{username}</c>, percent-encoded.</summary>
    public const string UserPlaceholder = "%7Busername%7D";

    /// <summary>Where the password was in a query, as stored: <c>{password}</c>, percent-encoded.</summary>
    public const string PasswordPlaceholder = "%7Bpassword%7D";

    private static readonly string[] UserNames = ["user", "username", "usr", "login", "loginuse", "account"];

    private static readonly string[] PasswordNames = ["password", "passwd", "pwd", "pass", "psw", "pswd", "loginpas"];

    /// <summary>What <see cref="Take"/> found.</summary>
    /// <param name="Address">The text with the login taken out; the input itself when it held none.</param>
    /// <param name="UserName">The user name the text held, decoded; null when it held none.</param>
    /// <param name="Password">The password the text held, decoded; null when it held none.</param>
    /// <param name="FromUserInfo">True when a login before the host was taken out.</param>
    /// <param name="FromQuery">True when a login in the query was replaced by placeholders.</param>
    /// <param name="Conflict">True when the login before the host and the one in the query differ.</param>
    public sealed record Taken(string Address, string? UserName, string? Password, bool FromUserInfo, bool FromQuery, bool Conflict)
    {
        /// <summary>Prints none of its members: they hold a login.</summary>
        public override string ToString() => nameof(Taken);
    }

    /// <summary>Takes the login out of a typed rtsp:// or rtsps:// address. Anything else is handed back as it is.</summary>
    public static Taken Take(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        int schemeEnd = text.IndexOf("://", StringComparison.Ordinal);
        string scheme = schemeEnd > 0 ? text[..schemeEnd] : string.Empty;
        if (!scheme.Equals("rtsp", StringComparison.OrdinalIgnoreCase) && !scheme.Equals("rtsps", StringComparison.OrdinalIgnoreCase))
        {
            return new Taken(text, null, null, false, false, false);
        }

        string rest = text[(schemeEnd + 3)..];
        string? user = null;
        string? password = null;
        bool fromUserInfo = false;

        // The host starts after the last '@' before the path; '@' and ':' in the password may stay as typed.
        int authorityEnd = rest.IndexOfAny(['/', '?', '#']);
        int at = rest.LastIndexOf('@', authorityEnd < 0 ? rest.Length - 1 : Math.Max(authorityEnd - 1, 0));
        if (at >= 0 && (authorityEnd < 0 || at < authorityEnd))
        {
            string login = rest[..at];
            int colon = login.IndexOf(':', StringComparison.Ordinal);
            user = Decode(colon < 0 ? login : login[..colon]);
            password = colon < 0 ? string.Empty : Decode(login[(colon + 1)..]);
            rest = rest[(at + 1)..];
            fromUserInfo = true;
        }

        bool fromQuery = false;
        bool conflict = false;
        int question = rest.IndexOf('?', StringComparison.Ordinal);
        if (question >= 0)
        {
            int hash = rest.IndexOf('#', question);
            string query = hash < 0 ? rest[(question + 1)..] : rest[(question + 1)..hash];
            string[] pairs = query.Split('&');
            bool hasPassword = pairs.Any(pair => Name(pair) is { } name && PasswordNames.Contains(name));
            if (hasPassword)
            {
                for (int index = 0; index < pairs.Length; index++)
                {
                    string? name = Name(pairs[index]);
                    bool isPassword = name is not null && PasswordNames.Contains(name);
                    bool isUser = name is not null && UserNames.Contains(name);
                    if (!isPassword && !isUser)
                    {
                        continue;
                    }

                    int equals = pairs[index].IndexOf('=', StringComparison.Ordinal);
                    string value = Decode(pairs[index][(equals + 1)..]);
                    string placeholder = isPassword ? PasswordPlaceholder : UserPlaceholder;
                    if (!IsPlaceholder(value))
                    {
                        string? known = isPassword ? password : user;
                        if (fromUserInfo && known is not null && known != value)
                        {
                            conflict = true;
                        }

                        if (isPassword)
                        {
                            password = value;
                        }
                        else
                        {
                            user = value;
                        }
                    }

                    pairs[index] = pairs[index][..(equals + 1)] + placeholder;
                }

                rest = rest[..(question + 1)] + string.Join('&', pairs) + (hash < 0 ? string.Empty : rest[hash..]);
                fromQuery = true;

                // A password without a user name is a login too; the caller says what it lacks.
                user ??= password is null ? null : string.Empty;
            }
        }

        return new Taken($"{scheme}://{rest}", user, password, fromUserInfo, fromQuery, conflict);
    }

    /// <summary>True when the address keeps a login's place with the placeholders of <see cref="Take"/>.</summary>
    public static bool HasPlaceholders(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.OriginalString.Contains(PasswordPlaceholder, StringComparison.OrdinalIgnoreCase)
            || address.OriginalString.Contains(UserPlaceholder, StringComparison.OrdinalIgnoreCase)
            || address.OriginalString.Contains("{password}", StringComparison.Ordinal)
            || address.OriginalString.Contains("{username}", StringComparison.Ordinal);
    }

    /// <summary>The address as written, with every query parameter whose value is a placeholder left out: what is judged for a login.</summary>
    public static string WithoutPlaceholders(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        int question = address.IndexOf('?', StringComparison.Ordinal);
        if (question < 0)
        {
            return address;
        }

        int hash = address.IndexOf('#', question);
        string query = hash < 0 ? address[(question + 1)..] : address[(question + 1)..hash];
        string[] kept = [.. query.Split('&').Where(pair => !(pair.Contains('=', StringComparison.Ordinal) && IsPlaceholder(Decode(pair[(pair.IndexOf('=', StringComparison.Ordinal) + 1)..]))))];
        return address[..(question + 1)] + string.Join('&', kept) + (hash < 0 ? string.Empty : address[hash..]);
    }

    /// <summary>
    /// The address to dial: the placeholders replaced by the login, percent-encoded. Only for the
    /// connection itself; what is logged is the address with the placeholders, redacted.
    /// </summary>
    public static Uri Fill(Uri address, string? userName, string? password)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (!HasPlaceholders(address))
        {
            return address;
        }

        string user = Uri.EscapeDataString(userName ?? string.Empty);
        string secret = Uri.EscapeDataString(password ?? string.Empty);
        var text = new StringBuilder(address.OriginalString);
        text.Replace("{username}", UserPlaceholder).Replace("{password}", PasswordPlaceholder);
        string filled = Replace(Replace(text.ToString(), UserPlaceholder, user), PasswordPlaceholder, secret);
        return new Uri(filled, UriKind.Absolute);
    }

    private static string Replace(string text, string placeholder, string value)
    {
        var result = new StringBuilder();
        int start = 0;
        int found;
        while ((found = text.IndexOf(placeholder, start, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            result.Append(text, start, found - start).Append(value);
            start = found + placeholder.Length;
        }

        return result.Append(text, start, text.Length - start).ToString();
    }

    private static bool IsPlaceholder(string value) => value is "{username}" or "{password}";

    /// <summary>The lower-case, decoded name of a <c>name=value</c> pair; null when it has no '='.</summary>
    private static string? Name(string pair)
    {
        int equals = pair.IndexOf('=', StringComparison.Ordinal);
        return equals <= 0 ? null : Decode(pair[..equals]).ToLowerInvariant();
    }

    private static string Decode(string text)
    {
        try
        {
            // A '+' stays a '+': cameras read it as typed, and a password may hold one.
            return Uri.UnescapeDataString(text);
        }
        catch (UriFormatException)
        {
            return text;
        }
    }
}
