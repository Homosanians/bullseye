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
            int fragment = rest.IndexOf('#', StringComparison.Ordinal);
            if (fragment >= 0)
            {
                rest = rest[..fragment];
            }

            // An '@' before the query ends a login. A '/' ahead of it means the login's password held a raw '/'
            // (what stands ahead is then no host and no port), unless a login written in the path stands there
            // (user=…_password=a@b), whose '@' belongs to the path.
            int queryStart = rest.IndexOf('?', StringComparison.Ordinal);
            string beforeQuery = queryStart < 0 ? rest : rest[..queryStart];
            int at = beforeQuery.LastIndexOf('@');
            int firstSlash = beforeQuery.IndexOf('/', StringComparison.Ordinal);
            bool ambiguous = false;
            if (at >= 0 && (firstSlash < 0 || at < firstSlash))
            {
                rest = rest[(at + 1)..];
            }
            else if (at >= 0 && !SecretRedactor.HoldsPasswordParameter(beforeQuery[firstSlash..at]))
            {
                rest = rest[(at + 1)..];
                ambiguous = true;
            }

            int authorityEnd = rest.IndexOfAny(['/', '?']);
            string authority = authorityEnd < 0 ? rest : rest[..authorityEnd];
            string afterAuthority = authorityEnd < 0 ? string.Empty : rest[authorityEnd..];
            string port = ambiguous ? string.Empty : PortOf(authority);

            int question = afterAuthority.IndexOf('?', StringComparison.Ordinal);
            string path = question < 0 ? afterAuthority : afterAuthority[..question];
            string query = question < 0 ? string.Empty : afterAuthority[(question + 1)..];

            var shape = new StringBuilder(scheme).Append("://<camera>").Append(port).Append(PathShape(path));
            if (query.Length > 0)
            {
                shape.Append('?').Append(string.Join('&', query.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(KeyShape)));
            }

            return shape.Length > MaxLength ? shape.ToString(0, MaxLength) + "…" : shape.ToString();
        }
        catch (RegexMatchTimeoutException)
        {
            return Unreadable;
        }
    }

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
        string masked = SecretRedactor.RedactAddress(path).Replace("***", Value, StringComparison.Ordinal);
        masked = LoginInPath().Replace(masked, "$1=" + Value);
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

    [GeneratedRegex("(?<=^|[/_&;])(user|username|usr|login|loginuse|account)=[^/_&;]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex LoginInPath();
}
