using System.Text;
using System.Text.RegularExpressions;

namespace Bullseye.Diagnostics;

/// <summary>
/// A stream address as a person may be shown it when something about it is wrong: its scheme, its
/// port, its path and the names of its query parameters, and nothing else. The host is shown as
/// <c>&lt;camera&gt;</c>, a user name or password is never shown, a query value is replaced by
/// <c>…</c>, and so is the value of a login written in the path. It is the one way an address that
/// failed a check is named in a log or on a screen.
/// </summary>
public static partial class StreamAddressShape
{
    /// <summary>Shown in place of an address that cannot be read as one.</summary>
    public const string Unreadable = "<unreadable address>";

    /// <summary>What stands in place of a value.</summary>
    public const string Value = "…";

    private const int MaxLength = 240;
    private const int MaxKeyLength = 32;

    /// <summary>The shape of an address, for a log line or a message. Never throws.</summary>
    public static string Of(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return Unreadable;
        }

        try
        {
            int schemeEnd = address.IndexOf("://", StringComparison.Ordinal);
            if (schemeEnd <= 0 || schemeEnd > 8 || !address[..schemeEnd].All(char.IsAsciiLetter))
            {
                return Unreadable;
            }

            string scheme = address[..schemeEnd].ToLowerInvariant();
            string rest = address[(schemeEnd + 3)..];
            // Anything that may hold a login: the real authority is not worth the risk of printing a piece of it.
            if (MayHoldLogin(rest))
            {
                return Clean(ConservativeShape(scheme, rest));
            }

            // The last '@' of the whole text ends a login. One that stands after the first '/', '?' or '#' means the login's
            // password held a raw '/', '?' or '#': what stands ahead of it is then no host, no port and no query, so
            // none is printed. Unless a login written in the path stands there (user=…_password=a@b), whose '@'
            // belongs to the path.
            int at = rest.LastIndexOf('@');
            int firstDelimiter = rest.IndexOfAny(['/', '?', '#']);
            bool ambiguous = false;
            if (at >= 0 && (firstDelimiter < 0 || at < firstDelimiter))
            {
                rest = rest[(at + 1)..];
            }
            else if (at >= 0 && !(rest[firstDelimiter] == '/' && SecretRedactor.HoldsPasswordParameter(rest[firstDelimiter..at])))
            {
                rest = rest[(at + 1)..];
                ambiguous = true;
            }

            int fragment = rest.IndexOf('#', StringComparison.Ordinal);
            if (fragment >= 0)
            {
                rest = rest[..fragment];
            }

            int authorityEnd = rest.IndexOfAny(['/', '?']);
            string authority = authorityEnd < 0 ? rest : rest[..authorityEnd];
            string afterAuthority = authorityEnd < 0 ? string.Empty : rest[authorityEnd..];
            string port = ambiguous ? string.Empty : PortOf(authority);

            int question = afterAuthority.IndexOf('?', StringComparison.Ordinal);
            string path = question < 0 ? afterAuthority : afterAuthority[..question];
            string query = question < 0 || ambiguous ? string.Empty : afterAuthority[(question + 1)..];

            var shape = new StringBuilder(scheme).Append("://<camera>").Append(port).Append(PathShape(path));
            if (query.Length > 0)
            {
                shape.Append('?').Append(string.Join('&', query.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(KeyShape)));
            }

            return Clean(shape.Length > MaxLength ? shape.ToString(0, MaxLength) + "…" : shape.ToString());
        }
        catch (RegexMatchTimeoutException)
        {
            return Unreadable;
        }
    }

    /// <summary>A line break or any control character would let one address pass as several lines of a log.</summary>
    private static string Clean(string shape) => new([.. shape.Select(character => character <= ' ' || character == '\u007F' ? '?' : character)]);

    /// <summary>
    /// True when the text holds an '@' (or its escape), a login key (<c>user=</c>, <c>password=</c> ... anywhere, query included), a
    /// parameter named like a secret, or an <c>authbasic</c> with a value that is no flag.
    /// </summary>
    private static bool MayHoldLogin(string rest) =>
        rest.Contains('@', StringComparison.Ordinal)
        || rest.Contains("%40", StringComparison.OrdinalIgnoreCase)
        || LoginKey().IsMatch(rest)
        || SecretRedactor.HoldsPasswordParameter(rest)
        || StreamLogin.HoldsAuthBasicValue(rest);

    /// <summary>
    /// The shape when a login may be in the address: <c>scheme://&lt;camera&gt;</c> and the path, where the value of every
    /// <c>key=value</c> is <c>…</c>. No port, no query, no name of any parameter in it.
    /// </summary>
    private static string ConservativeShape(string scheme, string rest)
    {
        // User info ends at the last '@' ahead of the first login key; with no key, at the last '@'.
        int firstKey = SecretRedactor.FirstLoginKey(rest);
        int at = firstKey >= 0 ? rest.LastIndexOf('@', firstKey) : rest.LastIndexOf('@');
        string tail = at >= 0 ? rest[(at + 1)..] : rest;

        int slash = tail.IndexOf('/', StringComparison.Ordinal);
        string path = slash < 0 ? string.Empty : tail[slash..];
        path = StreamLogin.MaskPathLogins(path, Value);

        // What is left of a query is no business of a shape; a login may have been written there.
        int cut = path.IndexOfAny(['?', '#']);
        if (cut >= 0)
        {
            path = path[..cut];
        }

        path = SecretRedactor.RedactAddress(path).Replace("***", Value, StringComparison.Ordinal);
        int stray = path.IndexOf('@', StringComparison.Ordinal);
        if (stray >= 0)
        {
            path = path[..(path.LastIndexOf('/', stray) + 1)] + Value;
        }

        path = PathValue().Replace(path, "$1=" + Value);
        return $"{scheme}://<camera>{(path.StartsWith('/') ? path : "/" + path)}";
    }

    [GeneratedRegex("(?<![A-Za-z0-9])(user|username|usr|login|loginuse|account|password|passwd|pwd|pass|psw|pswd|loginpas)\\s*[=:]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex LoginKey();

    [GeneratedRegex("([A-Za-z0-9.-]+)=[^/_&;]*", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex PathValue();

    /// <summary>The shape of an address; see <see cref="Of(string?)"/>.</summary>
    public static string Of(Uri? address) => address is null ? Unreadable : Of(address.OriginalString);

    /// <summary>A camera's word (a parameter name, a code, a token) cut down to letters, digits and <c>_ - . :</c>, at most <paramref name="max"/> long; "?" when nothing is left.</summary>
    public static string Name(string? text, int max = 40)
    {
        string kept = new([.. (text ?? string.Empty).Where(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.' or ':').Take(max)]);
        return kept.Length == 0 ? "?" : kept;
    }

    /// <summary>
    /// A SOAP fault code (<c>ter:InvalidArgVal</c>, <c>env:Receiver</c>) cut down to letters, <c>:</c>, <c>_</c> and <c>-</c>, at most
    /// <paramref name="max"/> long: no digit, so nothing that reads as an address survives; "?" when nothing is left.
    /// </summary>
    public static string Code(string? text, int max = 64)
    {
        string kept = new([.. (text ?? string.Empty).Where(character => char.IsAsciiLetter(character) || character is ':' or '_' or '-').Take(max)]);
        return kept.Length == 0 ? "?" : kept;
    }

    /// <summary>The name of the first parameter in the text that <see cref="SecretRedactor"/> takes for a secret, made harmless by <see cref="Name"/>; null when there is none.</summary>
    public static string? FirstSecretName(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        try
        {
            foreach (Match match in ParameterName().Matches(text))
            {
                if (SecretRedactor.HoldsPasswordParameter(match.Groups[1].Value + "=x"))
                {
                    return Name(match.Groups[1].Value);
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }

        return null;
    }

    private static string PortOf(string authority)
    {
        int colon = authority.LastIndexOf(':');
        if (colon < 0 || colon < authority.LastIndexOf(']'))
        {
            return string.Empty;
        }

        string port = authority[(colon + 1)..];
        return port.Length is > 0 and <= 5 && port.All(char.IsAsciiDigit) ? ":" + port : string.Empty;
    }

    /// <summary>The path with the value of a login token and of anything named like a secret masked, and a raw '@' masked with what follows.</summary>
    private static string PathShape(string path)
    {
        string masked = SecretRedactor.RedactAddress(StreamLogin.MaskPathLogins(path, Value)).Replace("***", Value, StringComparison.Ordinal);
        int at = masked.IndexOf('@', StringComparison.Ordinal);
        return at < 0 ? masked : masked[..(masked.LastIndexOf('/', at) + 1)] + Value;
    }

    private static string KeyShape(string pair)
    {
        int equals = pair.IndexOf('=', StringComparison.Ordinal);
        if (equals <= 0)
        {
            // Without a name it is all value.
            return Value;
        }

        string key = pair[..equals];
        key = key.Length <= MaxKeyLength && key.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.') ? key : "?";
        return key + "=" + Value;
    }

    [GeneratedRegex("([A-Za-z0-9_.-]{1,64})=", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex ParameterName();
}
