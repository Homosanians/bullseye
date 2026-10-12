using System.Text;
using System.Text.RegularExpressions;

namespace Bullseye.Diagnostics;

/// <summary>
/// Removes credentials from text before it is logged or printed: the user name and password in
/// front of the host, and a login written into the path, the query or the fragment, as some cameras
/// want it (<c>/user=admin&amp;password=x&amp;channel=1.sdp</c>, <c>?user=admin&amp;pwd=x</c>,
/// <c>/user=admin_password=x_channel=1.sdp</c>).
/// <para>
/// <b>Masking is best effort.</b> It guesses where a value ends, and no guess is right for every
/// camera: a password that holds a raw <c>&amp;</c>, <c>;</c>, <c>/</c> or <c>_</c> cannot be told from a
/// separator, a name that is spelled in a way not listed here (<c>apikey</c>, <c>"password":"x"</c>) is not
/// found, and an escape that is itself percent-encoded twice is decoded only once. The rules below err
/// on the side of masking too much. The real protection is that the host refuses such addresses in its
/// configuration (a login belongs in environment variables), so a secret reaches this type only through
/// an address that came from somewhere else, such as a camera's own reply.
/// </para>
/// <para>
/// Rules. A parameter is a name followed at once by <c>=</c> or <c>:</c>. The name is a run of letters; a
/// run of letters that is longer than the name does not count (<c>compass</c>, <c>monkey</c>, <c>keyboard</c>
/// are left alone), but a hyphen, underscore, digit or other mark in front ends the run, so <c>x-password</c>,
/// <c>first_pass</c> and <c>api-key</c> are masked. The names are password, passwd, pwd, pass, pw, psw,
/// pswd, passphrase, secret, token, key, auth and authorization, in any case, and any run of letters that
/// ends in password, passwd or pwd (<c>userpassword</c>). Names are matched on a copy of the text in which
/// percent-escapes of letters, digits and <c>-_.=:</c> are decoded; the text outside the masked values is
/// returned as written, never decoded. A name inside the host part of an address (<c>rtsp://key:554</c>) is
/// not a parameter, and neither is <c>name:</c> followed by nothing, a space or <c>/</c>.
/// </para>
/// <para>
/// A value runs to whitespace or the end of the text. In the query and the fragment (the fragment is treated
/// like the query) it runs to the end of the query, past <c>&amp;</c>, <c>/</c>, <c>?</c> and <c>#</c>, stopping early only
/// at a <c>;</c> that is followed by another <c>name=</c>. In the path it ends at the segment (<c>/</c>, <c>?</c>,
/// <c>#</c>), and earlier at <c>&amp;</c> or <c>;</c> followed by <c>name=</c>, or at <c>_name=</c> where a camera joins
/// its parameters with underscores. The value of an <c>Authorization:</c> header, with its scheme, runs to the end of
/// the line. The value of user, username and usr is masked, up to the next separator, whenever a password was
/// masked in the same text.
/// </para>
/// </summary>
public static partial class SecretRedactor
{
    private const string Mask = "***";
    private const int RegexTimeoutMilliseconds = 2000;

    private const byte Path = 0;
    private const byte Query = 1;
    private const byte Authority = 2;

    private static readonly string[] SecretNames =
    [
        "pass", "pw", "psw", "pswd", "secret", "token", "key", "auth", "authorization", "passphrase",
    ];

    private static readonly string[] SecretSuffixes = ["password", "passwd", "pwd"];

    private static readonly string[] AuthorizationSchemes = ["basic", "bearer", "digest", "negotiate", "ntlm"];

    /// <summary>
    /// Returns the address without its user name and password and with the secret parameters of its
    /// path, query and fragment masked as <c>***</c>; see the type's remarks for the rules and for what
    /// they cannot do. Text that is not an absolute address is treated the same way, so a sentence that
    /// quotes one is covered.
    /// </summary>
    public static string RedactAddress(string? address)
    {
        if (string.IsNullOrEmpty(address))
        {
            return string.Empty;
        }

        try
        {
            string text = UserInfo().Replace(address, string.Empty);
            List<(int Start, int End)> spans = FindSecretValues(text);
            if (spans.Count == 0)
            {
                return text;
            }

            var masked = new StringBuilder(text.Length);
            int copied = 0;
            foreach ((int start, int end) in spans)
            {
                masked.Append(text, copied, start - copied).Append(Mask);
                copied = end;
            }

            masked.Append(text, copied, text.Length - copied);
            return UserParameter().Replace(masked.ToString(), "${name}=" + Mask);
        }
        catch (RegexMatchTimeoutException)
        {
            // Better to show nothing than something that may be a secret.
            return Mask;
        }
    }

    public static string RedactAddress(Uri? address) => address is null ? string.Empty : RedactAddress(address.OriginalString);

    /// <summary>True when the text carries a parameter that is named like a secret, in a path, a query, a fragment or anywhere else.</summary>
    public static bool HoldsPasswordParameter(string? text) => !string.IsNullOrEmpty(text) && FindSecretValues(text).Count > 0;

    // The user info is everything between "://" and the last '@' before the first '/', '?', '#' or whitespace.
    [GeneratedRegex(@"(?<=://)[^/?#\s]*@", RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex UserInfo();

    [GeneratedRegex(@"(?<![A-Za-z])(?<name>username|user|usr)=[^&;/?#\s]*?(?=$|[&;/?#\s]|_[A-Za-z]+=)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeoutMilliseconds)]
    private static partial Regex UserParameter();

    /// <summary>The spans of the original text that hold secret values, in order and apart.</summary>
    private static List<(int Start, int End)> FindSecretValues(string text)
    {
        (char[] decoded, int[] origin) = Decode(text);
        int n = decoded.Length;
        byte[] region = Regions(decoded);
        var spans = new List<(int Start, int End)>();

        int i = 0;
        while (i < n)
        {
            if (!char.IsAsciiLetter(decoded[i]))
            {
                i++;
                continue;
            }

            int end = i;
            while (end < n && char.IsAsciiLetter(decoded[end]))
            {
                end++;
            }

            int next = end;
            if (end < n && region[i] != Authority && (decoded[end] is '=' or ':') && IsSecretName(decoded.AsSpan(i, end - i)))
            {
                int valueEnd = ValueEnd(decoded, region, i, end, out int valueStart);
                if (valueEnd >= 0)
                {
                    spans.Add((origin[valueStart], origin[valueEnd]));
                    next = Math.Max(end, valueEnd);
                }
            }

            i = next;
        }

        return spans;
    }

    /// <summary>Returns where the value ends, or -1 when there is no value to mask.</summary>
    private static int ValueEnd(char[] d, byte[] region, int nameStart, int separator, out int valueStart)
    {
        int n = d.Length;
        valueStart = separator + 1;
        bool colon = d[separator] == ':';
        if (colon && (valueStart >= n || d[valueStart] == '/'))
        {
            return -1;
        }

        ReadOnlySpan<char> name = d.AsSpan(nameStart, separator - nameStart);
        bool authorization = colon && (name.Equals("authorization", StringComparison.OrdinalIgnoreCase) || name.Equals("auth", StringComparison.OrdinalIgnoreCase));
        if (authorization)
        {
            // A header: "Authorization: Bearer abc" holds the secret after the scheme, and a Digest header holds several.
            while (valueStart < n && d[valueStart] is ' ' or '\t')
            {
                valueStart++;
            }

            int p = valueStart;
            while (p < n && d[p] is not ('\r' or '\n'))
            {
                p++;
            }

            return p > valueStart ? p : -1;
        }

        if (colon && char.IsWhiteSpace(d[valueStart]))
        {
            return -1;
        }

        bool inPath = region[nameStart] == Path;
        for (int p = valueStart; p < n; p++)
        {
            char c = d[p];
            if (char.IsWhiteSpace(c))
            {
                return p;
            }

            if (inPath)
            {
                if (c is '/' or '?' or '#')
                {
                    return p;
                }

                if (c is '&' or ';' && StartsParameter(d, p + 1, allowDigits: true))
                {
                    return p;
                }

                if (c == '_' && StartsParameter(d, p + 1, allowDigits: false))
                {
                    return p;
                }
            }
            else if (c == ';' && StartsParameter(d, p + 1, allowDigits: true))
            {
                return p;
            }
        }

        return n;
    }

    /// <summary>True when "name=" begins at <paramref name="from"/>.</summary>
    private static bool StartsParameter(char[] d, int from, bool allowDigits)
    {
        int p = from;
        while (p < d.Length && (char.IsAsciiLetter(d[p]) || (allowDigits && (char.IsAsciiDigit(d[p]) || d[p] is '_' or '-' or '.'))))
        {
            p++;
        }

        return p > from && p < d.Length && d[p] == '=';
    }

    private static bool IsSecretName(ReadOnlySpan<char> name)
    {
        foreach (string secret in SecretNames)
        {
            if (name.Equals(secret, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        foreach (string suffix in SecretSuffixes)
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>For each character: the part of an address it stands in, so that a host is not mistaken for a parameter.</summary>
    private static byte[] Regions(char[] d)
    {
        byte[] region = new byte[d.Length];
        byte current = Path;
        for (int k = 0; k < d.Length; k++)
        {
            char c = d[k];
            if (char.IsWhiteSpace(c))
            {
                current = Path;
            }
            else if (current == Authority)
            {
                if (c == '/')
                {
                    current = Path;
                }
                else if (c is '?' or '#')
                {
                    current = Query;
                }
            }
            else if (c is '?' or '#')
            {
                current = Query;
            }

            region[k] = current;
            if (current == Path && c == '/' && k >= 2 && d[k - 1] == '/' && d[k - 2] == ':')
            {
                current = Authority;
            }
        }

        return region;
    }

    /// <summary>
    /// A copy of the text in which the percent-escapes of letters, digits and <c>-_.=:</c> are decoded, with the
    /// position in the original of each character and of the end. Escapes of anything else stay as written, so
    /// that an escaped separator is never taken for one.
    /// </summary>
    private static (char[] Decoded, int[] Origin) Decode(string text)
    {
        char[] decoded = new char[text.Length];
        int[] origin = new int[text.Length + 1];
        int count = 0;
        for (int i = 0; i < text.Length;)
        {
            if (text[i] == '%' && i + 2 < text.Length && TryHex(text[i + 1], text[i + 2], out char c) && IsDecodable(c))
            {
                decoded[count] = c;
                origin[count++] = i;
                i += 3;
            }
            else
            {
                decoded[count] = text[i];
                origin[count++] = i++;
            }
        }

        origin[count] = text.Length;
        return (decoded[..count], origin[..(count + 1)]);
    }

    private static int HexValue(char digit) => char.IsAsciiDigit(digit) ? digit - '0' : (char.ToLowerInvariant(digit) - 'a') + 10;

    private static bool IsDecodable(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '=' or ':';

    private static bool TryHex(char high, char low, out char value)
    {
        value = default;
        if (!char.IsAsciiHexDigit(high) || !char.IsAsciiHexDigit(low))
        {
            return false;
        }

        value = (char)((HexValue(high) << 4) | HexValue(low));
        return true;
    }
}
