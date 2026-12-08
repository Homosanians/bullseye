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
/// camera: a password that holds a raw <c>&amp;</c>, <c>/</c> or <c>_</c> (in a path) cannot be told from a
/// separator, and a name spelled in a way not described below is not found. The rules err on the side
/// of masking too much. The real protection is that the host refuses such addresses in its
/// configuration (a login belongs in environment variables), so a secret reaches this type only through
/// an address that came from somewhere else, such as a camera's own reply.
/// </para>
/// <para>
/// Names. A parameter is a name followed by <c>=</c> or <c>:</c>. The name is a run of letters, digits,
/// <c>_</c>, <c>-</c> and <c>.</c>, optionally followed by an index such as <c>[]</c> or <c>[0]</c> and by a
/// closing quote. It is cut into words at <c>_ - .</c>, at digits and at camelCase boundaries
/// (<c>accessToken</c>, <c>APIKey</c>, <c>password_confirm</c>, <c>pwd2</c>). It is a secret when a word is
/// password, passwd, pwd, pass, pw, psw, pswd, passphrase, secret, token, key, auth, authorization or apikey, in any case,
/// or when a word is written together with another in lower case and ends in password, passwd, pwd, passphrase,
/// token, secret or apikey (<c>userpassword</c>, <c>clientsecret</c>), starts with password, passwd or passphrase
/// (<c>passwordconfirm</c>), or ends in pass (<c>mypass</c>) except for bypass, compass, overpass, underpass,
/// surpass, trespass, encompass and impass. <c>monkey</c>, <c>keyboard</c>, <c>author</c>, <c>authority</c>,
/// <c>tokens</c> and <c>secrets</c> are left alone. Names are matched on a copy of the text in which
/// percent-escapes of letters, digits and <c>-_.=:</c> are decoded; the text outside the masked values is
/// returned as written, never decoded. So <c>first_pass=2</c> and <c>x-password=1</c> are masked.
/// Not found: a name run together in lower case without one of the endings above (<c>passwdfile</c>,
/// <c>dbkey</c>, <c>apikey2x</c>), a secret that is not a parameter (a bare token in a sentence), a name that is
/// percent-encoded twice, and names in the host part of an address.
/// </para>
/// <para>
/// Values. For the plain names (everything but key, auth and the single word pass) spaces may stand around the
/// separator: <c>password: hunter2</c>, <c>token = x</c>, and so may a quote: <c>"pwd":"x"</c>. The vague names
/// key, auth and pass need the value to follow at once, so that <c>key: not found</c> and <c>Auth: 401
/// Unauthorized</c> are left alone; so does <c>name:</c> followed by nothing or by <c>/</c>. A value in quotes
/// runs to the closing quote. Otherwise it ends at whitespace or a double quote, and:
/// in the query and the fragment (the fragment is treated like the query) at <c>#</c> only, so it runs past
/// <c>&amp;</c>, <c>;</c>, <c>/</c> and <c>?</c> (a password with a raw <c>&amp;</c> or <c>;</c> is masked whole;
/// <c>;</c> separates only in the path); in the path at <c>/</c>, <c>?</c> or <c>#</c>, and earlier at
/// <c>&amp;</c> or <c>;</c> followed by <c>name=</c>, or at <c>_name=</c> where a camera joins its parameters with
/// underscores. An authorization or auth parameter followed by Basic, Bearer, Digest, Negotiate or NTLM has the
/// scheme masked with the credentials (to the end of the line for Digest); without a scheme, Authorization is a
/// plain name and auth a vague one. A bare <c>Bearer</c> followed by spaces and a token (a header quoted on its own, a request
/// line) has the token masked and keeps the word. The value of user, username and usr is masked, up to the next separator,
/// whenever a secret was masked in the same text.
/// </para>
/// </summary>
public static partial class SecretRedactor
{
    private const string Mask = "***";
    private const int RegexTimeoutMilliseconds = 2000;

    private const byte Path = 0;
    private const byte Query = 1;
    private const byte Authority = 2;

    private static readonly string[] SecretWords =
    [
        "password", "passwd", "pwd", "pass", "pw", "psw", "pswd", "passphrase", "secret", "token", "key", "auth", "authorization", "apikey",
    ];

    private static readonly string[] SecretEndings = ["password", "passwd", "pwd", "passphrase", "token", "secret", "apikey"];

    private static readonly string[] SecretStarts = ["password", "passwd", "passphrase"];

    private static readonly string[] NotPass =
        ["bypass", "compass", "overpass", "underpass", "surpass", "trespass", "encompass", "impass"];

    private static readonly string[] Schemes = ["basic", "bearer", "digest", "negotiate", "ntlm"];

    private enum NameKind
    {
        None,
        Vague,
        Plain,
    }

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
            string text = WithoutUserInfo(address);
            Scan scan = Find(text);
            if (scan.Secrets.Count == 0)
            {
                return text;
            }

            List<(int Start, int End)> spans = [.. scan.Secrets, .. scan.Users];
            spans.Sort();
            var masked = new StringBuilder(text.Length);
            int copied = 0;
            foreach ((int start, int end) in spans)
            {
                if (start < copied)
                {
                    // Overlaps what is masked already; at most it reaches further.
                    if (end > copied)
                    {
                        copied = end;
                    }

                    continue;
                }

                masked.Append(text, copied, start - copied).Append(Mask);
                copied = end;
            }

            masked.Append(text, copied, text.Length - copied);
            return masked.ToString();
        }
        catch (RegexMatchTimeoutException)
        {
            // Better to show nothing than something that may be a secret.
            return Mask;
        }
    }

    public static string RedactAddress(Uri? address) => address is null ? string.Empty : RedactAddress(address.OriginalString);

    /// <summary>
    /// Whether <paramref name="name"/>, a parameter or field name, names a secret by the words in the type's remarks
    /// (<c>Password</c>, <c>ApiKey</c>, <c>accessToken</c>, <c>auth</c>), so a value logged under it is masked whole.
    /// </summary>
    internal static bool IsSecretName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Classify(name.AsSpan(), out _, out _) != NameKind.None;
    }

    /// <summary>True when the text carries a parameter that is named like a secret, in a path, a query, a fragment or anywhere else.</summary>
    public static bool HoldsPasswordParameter(string? text) => !string.IsNullOrEmpty(text) && Find(text).Secrets.Count > 0;

    /// <summary>
    /// True when a stream address carries a login: user info before the host, or a parameter named
    /// like a secret anywhere in the address as written. The one rule for "the login is given apart
    /// from the address": the media core refuses such an address, so the adoption wizard refuses it too.
    /// A query parameter whose value is a placeholder of <see cref="StreamLogin"/> holds no login: it
    /// marks where the login is put back when the stream is dialled.
    /// </summary>
    public static bool HoldsLogin(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return !string.IsNullOrEmpty(address.UserInfo)
            || StreamLogin.HasStrayPlaceholder(address.OriginalString)
            || StreamLogin.HoldsAuthBasicLogin(address.OriginalString)
            || HoldsPasswordParameter(StreamLogin.WithoutPlaceholders(address.OriginalString))
            || HoldsRawAt(address.OriginalString);
    }

    /// <summary>
    /// True when an '@' stands after the host, in the path, query or fragment as written: a login
    /// whose password held a raw '/', '?' or '#' (<c>rtsp://admin:12#34@host/x</c>), which a parser
    /// reads with the user name as the host and the rest of the login in the address.
    /// </summary>
    private static bool HoldsRawAt(string address)
    {
        int scheme = address.IndexOf("://", StringComparison.Ordinal);
        int start = scheme < 0 ? 0 : scheme + 3;
        int path = address.IndexOfAny(['/', '?', '#'], start);
        return path >= 0 && address.IndexOf('@', path) >= 0;
    }

    /// <summary>
    /// The text with every user info taken out: everything between a "://" and the last '@' before
    /// the next whitespace. A password with a raw '/', '?' or '#' in it is cut there by a parser, and
    /// is still taken out whole here. One pass over the text, whatever it holds.
    /// </summary>
    private static string WithoutUserInfo(string text)
    {
        var result = new StringBuilder(text.Length);
        int copied = 0;
        int at = 0;
        while ((at = text.IndexOf("://", at, StringComparison.Ordinal)) >= 0)
        {
            int start = at + 3;
            int end = start;
            while (end < text.Length && !char.IsWhiteSpace(text[end]))
            {
                end++;
            }

            // The user info ends at the last '@' ahead of the first login key of a path or query (user=, password=
            // ...), or at the last '@' of the word when there is none. An '@' after that key belongs to the login
            // written there, whose value is masked in place. Over-redacting is fine; leaking is not.
            int last = end > start ? UserInfoEnd(text.Substring(start, end - start)) : -1;
            if (last >= 0)
            {
                last += start;
            }

            if (last >= 0)
            {
                result.Append(text, copied, start - copied);
                copied = last + 1;
            }

            // The rest of this word holds no '@' past the one taken: nothing more to find in it.
            at = last >= 0 ? last + 1 : end;
        }

        return result.Append(text, copied, text.Length - copied).ToString();
    }

    /// <summary>
    /// Where the user info of an address (the text after "://" up to white space) ends: the index of its last '@', or -1.
    /// It ends at the last '@' ahead of the first login key of a path or query (user=, password= ...), or at the last '@' of the
    /// word when there is no key. An '@' after that key belongs to the login written there, whose value is masked in place.
    /// When no '@' stands ahead of the key, and what stands ahead of the first '/' is a user name and a password (<c>user:Yw8</c>,
    /// with a ':' that no port follows), the password held a raw '/', and the key text after it is part of it: the user info ends
    /// at the last '@'. Over-redacting is fine; leaking is not.
    /// </summary>
    internal static int UserInfoEnd(string word)
    {
        ArgumentNullException.ThrowIfNull(word);
        int key = FirstLoginKey(word);
        int limit = key >= 0 ? key : word.Length;
        int last = limit > 0 ? word.LastIndexOf('@', limit - 1) : -1;
        int slash = word.IndexOf('/', StringComparison.Ordinal);
        if (last < 0 && slash > 0 && key > slash)
        {
            string ahead = word[..slash];
            int colon = ahead.LastIndexOf(':');
            bool port = colon >= 0 && colon + 1 < ahead.Length && ahead[(colon + 1)..].All(char.IsAsciiDigit);
            if (colon >= 0 && !port && !ahead.Contains('@', StringComparison.Ordinal) && !ahead.StartsWith('['))
            {
                last = word.LastIndexOf('@');
            }
        }

        return last;
    }

    [GeneratedRegex("(?<![A-Za-z0-9])(user|username|usr|login|loginuse|account|password|passwd|pwd|pass|psw|pswd|loginpas)\\s*[=:]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex LoginKeyPattern();

    /// <summary>
    /// Where the first login key of a path or query begins in a word (an address up to white space): <c>user=</c>, <c>password=</c> ...
    /// or an <c>authbasic</c> whose value is no flag; -1 when there is none. A key counts only where a path or query login
    /// can stand: right after a '/', or after '?', '&amp;', ';' or '_' once a '/' has been seen. So a user name that is
    /// itself called like a key (<c>rtsp://my_password=x:pw@host</c>) does not end the user info early.
    /// </summary>
    internal static int FirstLoginKey(string word)
    {
        ArgumentNullException.ThrowIfNull(word);
        int first = -1;
        try
        {
            foreach (Match match in LoginKeyPattern().Matches(word))
            {
                if (CanStartLogin(word, match.Index))
                {
                    first = match.Index;
                    break;
                }
            }

            int basic = StreamLogin.FirstAuthBasicValue(word);
            if (basic >= 0 && CanStartLogin(word, basic) && (first < 0 || basic < first))
            {
                first = basic;
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // Better to cut too little here than to hang; the masks that follow still take every key.
        }

        return first;
    }

    private static bool CanStartLogin(string word, int index)
    {
        if (index == 0)
        {
            return false;
        }

        char before = word[index - 1];
        return before == '/' || (before is '?' or '&' or ';' or '_' && word.AsSpan(0, index).Contains('/'));
    }

    private sealed record Scan(List<(int Start, int End)> Secrets, List<(int Start, int End)> Users);

    /// <summary>The spans of the original text that hold secret values and user names, each in order and apart.</summary>
    private static Scan Find(string text)
    {
        (char[] d, int[] origin) = Decode(text);
        int n = d.Length;
        byte[] region = Regions(d);
        var secrets = new List<(int Start, int End)>();
        var users = new List<(int Start, int End)>();

        int i = 0;
        while (i < n)
        {
            if (!IsNameChar(d[i]))
            {
                i++;
                continue;
            }

            int j = i;
            while (j < n && IsNameChar(d[j]))
            {
                j++;
            }

            int next = j;
            NameKind kind = Classify(d.AsSpan(i, j - i), out bool authName, out bool userName);
            if (kind == NameKind.None && d.AsSpan(i, j - i).Equals("authbasic", StringComparison.OrdinalIgnoreCase) && StreamLogin.FirstAuthBasicValue(new string(d, i, Math.Min(n - i, 600))) == 0)
            {
                // Dahua's authbasic may hold Base64(user:password); only its flag form (64) and the box's placeholder are harmless.
                kind = NameKind.Plain;
            }

            if (kind == NameKind.None && !userName && d.AsSpan(i, j - i).Equals("bearer", StringComparison.OrdinalIgnoreCase))
            {
                // A bearer credential on its own ("Bearer abc"): the scheme stays, the credential is masked.
                next = FindBearer(d, origin, secrets, j);
                i = Math.Max(next, j);
                continue;
            }

            if (kind != NameKind.None || userName)
            {
                int p = j;
                if (p < n && d[p] == '[')
                {
                    int q = p + 1;
                    while (q < n && q - p <= 16 && d[q] != ']' && !char.IsWhiteSpace(d[q]))
                    {
                        q++;
                    }

                    if (q < n && d[q] == ']')
                    {
                        p = q + 1;
                    }
                }

                if (p < n && d[p] is '"' or '\'')
                {
                    p++;
                }

                int sep = p;
                if (kind == NameKind.Plain)
                {
                    while (sep < n && d[sep] is ' ' or '\t')
                    {
                        sep++;
                    }
                }

                if (sep < n && d[sep] is '=' or ':')
                {
                    next = kind == NameKind.None
                        ? FindUser(d, origin, users, j, sep)
                        : FindSecret(d, origin, region, secrets, i, j, sep, p, kind, authName);
                }
            }

            i = Math.Max(next, j);
        }

        return new Scan(secrets, users);
    }

    /// <summary>
    /// Records the credential after a bare <c>Bearer</c>: spaces or tabs, then a run of token characters (RFC 6750's
    /// <c>b64token</c>). Returns where to go on.
    /// </summary>
    private static int FindBearer(char[] d, int[] origin, List<(int Start, int End)> secrets, int schemeEnd)
    {
        int start = schemeEnd;
        while (start < d.Length && d[start] is ' ' or '\t')
        {
            start++;
        }

        int end = start;
        while (end < d.Length && (char.IsAsciiLetterOrDigit(d[end]) || d[end] is '-' or '.' or '_' or '~' or '+' or '/' or '='))
        {
            end++;
        }

        if (start == schemeEnd || end == start)
        {
            return schemeEnd;
        }

        secrets.Add((origin[start], origin[end]));
        return end;
    }

    /// <summary>Records the user name that follows the separator, if it is written directly after the name. Returns where to go on.</summary>
    private static int FindUser(char[] d, int[] origin, List<(int Start, int End)> users, int nameEnd, int sep)
    {
        if (d[sep] != '=' || sep != nameEnd)
        {
            return nameEnd;
        }

        int start = sep + 1;
        int p = start;
        while (p < d.Length)
        {
            char c = d[p];
            // As for a password: only a known key (or another secret) ends the name, in a query as in a path, so a
            // user name with a raw '&amp;' or ';' in it is masked whole.
            if (char.IsWhiteSpace(c) || (c == '"' && EndsString(d, p)) || c is '/' or '?' or '#' || (c is '&' or ';' && StartsKnownParameter(d, p + 1, allowDigits: true)) || (c == '_' && StartsKnownParameter(d, p + 1, allowDigits: false)))
            {
                break;
            }

            p++;
        }

        users.Add((origin[start], origin[p]));
        return p;
    }

    private static int FindSecret(
        char[] d,
        int[] origin,
        byte[] region,
        List<(int Start, int End)> secrets,
        int nameStart,
        int nameEnd,
        int sep,
        int afterName,
        NameKind kind,
        bool authName)
    {
        int n = d.Length;
        bool colon = d[sep] == ':';
        if (colon && region[nameStart] == Authority)
        {
            // rtsp://key:554/: the host and its port.
            return nameEnd;
        }

        int vs = sep + 1;
        bool spaced = sep > afterName;
        if (authName)
        {
            // "Authorization: Bearer x" and "Authorization=Bearer x": the credentials come after a scheme.
            int q = vs;
            while (q < n && d[q] is ' ' or '\t')
            {
                q++;
            }

            if (TryScheme(d, q, out int afterScheme, out bool digest))
            {
                int end = afterScheme;
                if (digest)
                {
                    while (end < n && d[end] is not ('\r' or '\n'))
                    {
                        end++;
                    }
                }
                else
                {
                    while (end < n && d[end] is ' ' or '\t')
                    {
                        end++;
                    }

                    end = ValueEnd(d, region[nameStart], end);
                }

                secrets.Add((origin[q], origin[end]));
                return end;
            }
        }

        if (kind == NameKind.Plain)
        {
            while (vs < n && d[vs] is ' ' or '\t')
            {
                spaced = true;
                vs++;
            }
        }

        if ((colon || spaced) && (vs >= n || char.IsWhiteSpace(d[vs]) || (colon && d[vs] == '/')))
        {
            return nameEnd;
        }

        if (vs < n && d[vs] is '"' or '\'')
        {
            int close = FindClosingQuote(d, vs);
            if (close >= 0)
            {
                secrets.Add((origin[vs + 1], origin[close]));
                return close;
            }

            // Never closed (a truncated line): the secret is all that follows the quote.
            vs++;
        }

        int stop = ValueEnd(d, region[nameStart], vs);
        secrets.Add((origin[vs], origin[stop]));
        return stop;
    }

    /// <summary>Where an unquoted value that begins at <paramref name="from"/> ends.</summary>
    private static int ValueEnd(char[] d, byte nameRegion, int from)
    {
        bool inQuery = nameRegion == Query;
        for (int p = from; p < d.Length; p++)
        {
            char c = d[p];
            if (char.IsWhiteSpace(c) || (c == '"' && EndsString(d, p)))
            {
                return p;
            }

            if (inQuery)
            {
                if (c == '#')
                {
                    return p;
                }
            }
            else if (c is '/' or '?' or '#'
                || (c is '&' or ';' && StartsKnownParameter(d, p + 1, allowDigits: true))
                || (c == '_' && StartsKnownParameter(d, p + 1, allowDigits: false)))
            {
                return p;
            }
        }

        return d.Length;
    }

    /// <summary>
    /// True when the double quote at <paramref name="p"/> can end a JSON string: it is followed by a comma, a closing
    /// bracket or brace, whitespace or the end. Any other quote is part of the value.
    /// </summary>
    private static bool EndsString(char[] d, int p) => !IsEscaped(d, p) && (p + 1 >= d.Length || d[p + 1] is ',' or '}' or ']' || char.IsWhiteSpace(d[p + 1]));

    /// <summary>True when an odd number of backslashes stands right before <paramref name="p"/>: the character is escaped.</summary>
    private static bool IsEscaped(char[] d, int p)
    {
        int slashes = 0;
        for (int k = p - 1; k >= 0 && d[k] == '\\'; k--)
        {
            slashes++;
        }

        return slashes % 2 == 1;
    }

    /// <summary>The quote that closes the one at <paramref name="open"/>, skipping escaped ones; -1 when there is none.</summary>
    private static int FindClosingQuote(char[] d, int open)
    {
        char quote = d[open];
        int from = open + 1;
        while (from < d.Length)
        {
            int at = Array.IndexOf(d, quote, from);
            if (at < 0)
            {
                return -1;
            }

            if (!IsEscaped(d, at))
            {
                return at;
            }

            from = at + 1;
        }

        return -1;
    }

    /// <summary>True when "name=" begins at <paramref name="from"/> and the name is a login name or a parameter a stream path is known to carry (<see cref="StreamLogin.IsPathKey"/>): where a value in a path ends, as <see cref="StreamLogin.Take"/> reads it.</summary>
    private static bool StartsKnownParameter(char[] d, int from, bool allowDigits)
    {
        int p = from;
        while (p < d.Length && (char.IsAsciiLetter(d[p]) || (allowDigits && (char.IsAsciiDigit(d[p]) || d[p] is '_' or '-' or '.'))))
        {
            p++;
        }

        // A name that is itself a secret ends the value too, so that it is found as a secret of its own and not swallowed into this one.
        return p > from && p < d.Length && d[p] == '='
            && (StreamLogin.IsPathKey(new string(d, from, p - from)) || Classify(d.AsSpan(from, p - from), out _, out _) != NameKind.None);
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

    private static bool TryScheme(char[] d, int from, out int after, out bool digest)
    {
        after = from;
        digest = false;
        int p = from;
        while (p < d.Length && char.IsAsciiLetter(d[p]))
        {
            p++;
        }

        if (p == from || p >= d.Length || !char.IsWhiteSpace(d[p]))
        {
            return false;
        }

        ReadOnlySpan<char> word = d.AsSpan(from, p - from);
        foreach (string scheme in Schemes)
        {
            if (word.Equals(scheme, StringComparison.OrdinalIgnoreCase))
            {
                after = p;
                digest = scheme == "digest";
                return true;
            }
        }

        return false;
    }

    private static bool IsNameChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.';

    /// <summary>Cuts a name into words and says whether, and how plainly, it names a secret.</summary>
    private static NameKind Classify(ReadOnlySpan<char> name, out bool authName, out bool userName)
    {
        authName = false;
        userName = false;
        NameKind best = NameKind.None;
        int words = 0;
        bool hasKey = false;
        bool hasUser = false;
        int i = 0;
        while (i < name.Length)
        {
            if (!char.IsAsciiLetter(name[i]))
            {
                i++;
                continue;
            }

            int start = i++;
            while (i < name.Length && char.IsAsciiLetter(name[i]))
            {
                char previous = name[i - 1];
                char current = name[i];
                if (char.IsAsciiLetterLower(previous) && char.IsAsciiLetterUpper(current))
                {
                    break;
                }

                if (char.IsAsciiLetterUpper(previous) && char.IsAsciiLetterUpper(current)
                    && i + 1 < name.Length && char.IsAsciiLetterLower(name[i + 1]))
                {
                    break;
                }

                i++;
            }

            ReadOnlySpan<char> word = name[start..i];
            words++;
            if (word.Equals("key", StringComparison.OrdinalIgnoreCase))
            {
                hasKey = true;
            }
            else if (word.Equals("auth", StringComparison.OrdinalIgnoreCase))
            {
                authName = true;
                best = best == NameKind.None ? NameKind.Vague : best;
            }
            else if (word.Equals("authorization", StringComparison.OrdinalIgnoreCase))
            {
                authName = true;
                best = NameKind.Plain;
            }
            else if (word.Equals("pass", StringComparison.OrdinalIgnoreCase))
            {
                best = best == NameKind.None ? NameKind.Vague : best;
            }
            else if (IsPlainSecretWord(word))
            {
                best = NameKind.Plain;
            }
            else if (EndsWithPass(word))
            {
                best = best == NameKind.None ? NameKind.Vague : best;
            }
            else if (word.Equals("user", StringComparison.OrdinalIgnoreCase)
                || word.Equals("username", StringComparison.OrdinalIgnoreCase)
                || word.Equals("usr", StringComparison.OrdinalIgnoreCase))
            {
                hasUser = true;
            }
        }

        if (hasKey)
        {
            best = words >= 2 ? NameKind.Plain : (best == NameKind.None ? NameKind.Vague : best);
        }

        userName = hasUser && best == NameKind.None;
        return best;
    }

    private static bool IsPlainSecretWord(ReadOnlySpan<char> word)
    {
        foreach (string secret in SecretWords)
        {
            if (secret is "key" or "auth" or "authorization" or "pass")
            {
                continue;
            }

            if (word.Equals(secret, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        foreach (string ending in SecretEndings)
        {
            if (word.Length > ending.Length && word.EndsWith(ending, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        foreach (string start in SecretStarts)
        {
            if (word.Length > start.Length && word.StartsWith(start, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool EndsWithPass(ReadOnlySpan<char> word)
    {
        if (word.Length <= 4 || !word.EndsWith("pass", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        foreach (string exception in NotPass)
        {
            if (word.EndsWith(exception, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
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
                if (c is '/' or ';')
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
