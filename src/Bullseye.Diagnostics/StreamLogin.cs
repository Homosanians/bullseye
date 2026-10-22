using System.Text;

namespace Bullseye.Diagnostics;

/// <summary>
/// A stream address typed with its login in it, and the stored form of it.
/// <list type="bullet">
/// <item>A login before the host (<c>rtsp://user:pass@host/path</c>) is taken out: the address is kept
/// without it, and the user name and password go where typed ones go. A password may hold <c>@</c> and
/// <c>:</c> as typed; <c>/</c>, <c>?</c> and <c>#</c> must be percent-encoded, and a raw <c>@</c>
/// after the host is refused (<see cref="TakeProblem.RawAt"/>), so a link such as
/// <c>rtsp://admin:12#34@host</c> is never read with <c>admin</c> as its host.</item>
/// <item>A login in the query (<c>?user=…&amp;password=…</c>, <c>?username=…&amp;pwd=…</c>, or a user
/// name alone), for cameras that accept nothing else, is taken out the same way, and its values are
/// replaced by the placeholders <see cref="UserPlaceholder"/> and <see cref="PasswordPlaceholder"/>.
/// The address is stored with them, and <see cref="Fill"/> puts the login back only when the stream
/// is dialled.</item>
/// <item>A login in the path (<c>/user=admin_password=abc123_channel=1_stream=0.sdp</c>, with <c>_</c>,
/// <c>&amp;</c> or <c>;</c> between the tokens), as cheap cameras write it, is taken out the same way. Its values are
/// kept as written (an <c>@</c>, <c>%</c> or <c>_</c> stays), and <see cref="Fill"/> puts them back as written, encoding
/// only what would end the path (<see cref="EncodePathValue"/>). A user name alone in the path is not taken.</item>
/// </list>
/// A placeholder counts only as the whole value of a query pair named for its kind (a user name or a
/// password). Anywhere else (the path, another parameter, part of a value) it is a login that cannot
/// be taken out, and <see cref="SecretRedactor.HoldsLogin"/> refuses the address.
/// </summary>
public static class StreamLogin
{
    /// <summary>Where the user name was in a query, as stored: <c>{username}</c>, percent-encoded.</summary>
    public const string UserPlaceholder = "%7Busername%7D";

    /// <summary>Where the password was in a query, as stored: <c>{password}</c>, percent-encoded.</summary>
    public const string PasswordPlaceholder = "%7Bpassword%7D";

    private const string RawUser = "{username}";
    private const string RawPassword = "{password}";

    private static readonly string[] UserNames = ["user", "username", "usr", "login", "loginuse", "account"];

    private static readonly string[] PasswordNames = ["password", "passwd", "pwd", "pass", "psw", "pswd", "loginpas"];

    /// <summary>Why a typed link could not be read.</summary>
    public enum TakeProblem
    {
        None,

        /// <summary>The login before the host and the one in the query differ, or the query names one twice with different values.</summary>
        Conflict,

        /// <summary>A raw <c>@</c> after the host: a <c>/</c>, <c>?</c> or <c>#</c> in the password was not percent-encoded.</summary>
        RawAt,
    }

    /// <summary>What <see cref="Take"/> found.</summary>
    /// <param name="Address">The text with the login taken out; the input itself when it held none.</param>
    /// <param name="UserName">The user name the text held, decoded; null when it held no login.</param>
    /// <param name="Password">The password the text held, decoded; empty when only a user name was there.</param>
    /// <param name="FromUserInfo">True when a login before the host was taken out.</param>
    /// <param name="FromQuery">True when a login in the query was replaced by placeholders.</param>
    /// <param name="Problem">Why the link cannot be used, if it cannot.</param>
    public sealed record Taken(string Address, string? UserName, string? Password, bool FromUserInfo, bool FromQuery, TakeProblem Problem)
    {
        /// <summary>True when a login in the path (<c>/user=admin_password=…_channel=1</c>) was replaced by placeholders.</summary>
        public bool FromPath { get; init; }

        /// <summary>True when the link held a login.</summary>
        public bool HasLogin => UserName is not null || Password is not null;

        /// <summary>Prints none of its members: they hold a login.</summary>
        public override string ToString() => nameof(Taken);
    }

    /// <summary>The words for a <see cref="TakeProblem.RawAt"/>, for the person who typed the link.</summary>
    public const string EncodingHint = "A /, ? or # in the password must be percent-encoded (%2F, %3F, %23), and an @ after the host is not taken.";

    /// <summary>Takes the login out of a typed rtsp:// or rtsps:// address. Anything else is handed back as it is.</summary>
    public static Taken Take(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        int schemeEnd = text.IndexOf("://", StringComparison.Ordinal);
        string scheme = schemeEnd > 0 ? text[..schemeEnd] : string.Empty;
        if (!scheme.Equals("rtsp", StringComparison.OrdinalIgnoreCase) && !scheme.Equals("rtsps", StringComparison.OrdinalIgnoreCase))
        {
            return new Taken(text, null, null, false, false, TakeProblem.None);
        }

        string rest = text[(schemeEnd + 3)..];
        string? user = null;
        string? password = null;
        bool fromUserInfo = false;

        // The host starts after the last '@' before the path; '@' and ':' in the password may stay as typed.
        int authorityEnd = rest.IndexOfAny(['/', '?', '#']);
        string authority = authorityEnd < 0 ? rest : rest[..authorityEnd];
        int at = authority.LastIndexOf('@');
        if (at >= 0)
        {
            string login = authority[..at];
            int colon = login.IndexOf(':', StringComparison.Ordinal);
            user = Decode(colon < 0 ? login : login[..colon]);
            password = colon < 0 ? string.Empty : Decode(login[(colon + 1)..]);
            rest = rest[(at + 1)..];
            fromUserInfo = true;
        }

        // A login in the path (cheap cameras of the Xiongmai kind): its values are taken as written, since
        // the camera reads them as written, and replaced by the same placeholders as in a query.
        bool fromPath = false;
        string? pathUser = null;
        string? pathPassword = null;
        int pathBegin = rest.IndexOfAny(['/', '?', '#']);
        if (pathBegin >= 0 && rest[pathBegin] == '/')
        {
            int pathStop = rest.IndexOfAny(['?', '#'], pathBegin);
            if (pathStop < 0)
            {
                pathStop = rest.Length;
            }

            List<PathToken> tokens = FindPathTokens(rest, pathBegin, pathStop);
            for (int index = tokens.Count - 1; index >= 0; index--)
            {
                PathToken token = tokens[index];
                string value = rest[token.ValueStart..token.ValueEnd];
                string raw = token.IsPassword ? RawPassword : RawUser;
                if (Decode(value) == raw)
                {
                    continue;
                }

                ref string? slot = ref token.IsPassword ? ref pathPassword : ref pathUser;
                if (slot is not null && slot != value)
                {
                    return new Taken(text, null, null, false, false, TakeProblem.Conflict);
                }

                slot = value;
                rest = rest[..token.ValueStart] + (token.IsPassword ? PasswordPlaceholder : UserPlaceholder) + rest[token.ValueEnd..];
                fromPath = true;
            }

            if (fromPath)
            {
                if (fromUserInfo && ((pathUser is not null && pathUser != user) || (pathPassword is not null && pathPassword != password)))
                {
                    return new Taken(text, null, null, false, false, TakeProblem.Conflict);
                }

                user ??= pathUser;
                password ??= pathPassword;
            }
        }

        // Past the host an '@' is a login cut short by a raw '/', '?' or '#', or something the box will not guess at.
        int pathStart = rest.IndexOfAny(['/', '?', '#']);
        if (pathStart >= 0 && rest.IndexOf('@', pathStart) >= 0)
        {
            return new Taken(text, null, null, false, false, TakeProblem.RawAt);
        }

        bool fromQuery = false;
        int question = rest.IndexOf('?', StringComparison.Ordinal);
        int hash = rest.IndexOf('#', StringComparison.Ordinal);
        if (question >= 0 && (hash < 0 || question < hash))
        {
            string query = hash < 0 ? rest[(question + 1)..] : rest[(question + 1)..hash];
            string[] pairs = query.Split('&');
            string? queryUser = null;
            string? queryPassword = null;
            for (int index = 0; index < pairs.Length; index++)
            {
                (string? name, string value, int equals) = Pair(pairs[index]);
                bool isPassword = name is not null && PasswordNames.Contains(name);
                bool isUser = name is not null && UserNames.Contains(name);
                if (!isPassword && !isUser)
                {
                    continue;
                }

                string placeholder = isPassword ? PasswordPlaceholder : UserPlaceholder;
                if (value != (isPassword ? RawPassword : RawUser))
                {
                    ref string? slot = ref isPassword ? ref queryPassword : ref queryUser;
                    if (slot is not null && slot != value)
                    {
                        return new Taken(text, null, null, false, false, TakeProblem.Conflict);
                    }

                    slot = value;
                }

                pairs[index] = pairs[index][..(equals + 1)] + placeholder;
                fromQuery = true;
            }

            if (fromQuery)
            {
                if ((fromUserInfo || fromPath) && ((queryUser is not null && queryUser != user) || (queryPassword is not null && queryPassword != password)))
                {
                    return new Taken(text, null, null, false, false, TakeProblem.Conflict);
                }

                user ??= queryUser;
                password ??= queryPassword;
                rest = rest[..(question + 1)] + string.Join('&', pairs) + (hash < 0 ? string.Empty : rest[hash..]);
            }
        }

        // A query whose login pairs were all placeholders already holds no login of its own.
        if (user is null && password is not null)
        {
            user = string.Empty;
        }

        if (user is not null && password is null)
        {
            password = string.Empty;
        }

        return new Taken($"{scheme}://{rest}", user, password, fromUserInfo, fromQuery, TakeProblem.None) { FromPath = fromPath };
    }

    /// <summary>True when the address keeps a login's place with a placeholder of <see cref="Take"/>, in a query pair named for it.</summary>
    public static bool HasPlaceholders(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return Pairs(address.OriginalString).Any(pair => pair.Placeholder is not null) || PathPlaceholders(address.OriginalString).Count > 0;
    }

    /// <summary>True when the address keeps a login's place in its path. Once filled, such an address holds a login written as the camera reads it, which only its text carries over to the wire unchanged.</summary>
    public static bool HasPathPlaceholders(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return PathPlaceholders(address.OriginalString).Count > 0;
    }

    /// <summary>The login tokens of the path that hold a placeholder of their own kind, in order.</summary>
    private static List<PathToken> PathPlaceholders(string address)
    {
        (int start, int end) = PathRange(address);
        return start < 0 ? [] : [.. FindPathTokens(address, start, end).Where(token => Decode(address[token.ValueStart..token.ValueEnd]) == (token.IsPassword ? RawPassword : RawUser))];
    }

    /// <summary>A recognised login in a path: <c>user=…</c> or <c>password=…</c>, in text positions.</summary>
    private readonly record struct PathToken(int NameStart, int ValueStart, int ValueEnd, bool IsPassword);

    /// <summary>Where the path of an address is (from its '/' to its '?' or '#'), or (-1, -1). A text with no "://" is a bare path.</summary>
    private static (int Start, int End) PathRange(string address)
    {
        int scheme = address.IndexOf("://", StringComparison.Ordinal);
        int start = scheme < 0 ? 0 : address.IndexOfAny(['/', '?', '#'], scheme + 3);
        if (start < 0 || address[start] != '/')
        {
            return (-1, -1);
        }

        int end = address.IndexOfAny(['?', '#'], start);
        return (start, end < 0 ? address.Length : end);
    }

    /// <summary>
    /// The user name and password tokens in a path: a name of <see cref="UserNames"/> or
    /// <see cref="PasswordNames"/>, an '=', then a value that ends at a '/', or before a '_', '&amp;' or ';'
    /// that begins the next <c>name=</c> (the shape of <c>/user=admin_password=x_channel=1_stream=0.sdp</c>).
    /// A path without a password token yields none: a lone <c>user=1</c> is not known to be a login.
    /// </summary>
    private static List<PathToken> FindPathTokens(string text, int start, int end)
    {
        var tokens = new List<PathToken>();
        int i = start;
        while (i < end)
        {
            if (!char.IsAsciiLetter(text[i]))
            {
                i++;
                continue;
            }

            bool boundary = i == start || text[i - 1] is '/' or '_' or '&' or ';';
            int j = i;
            while (j < end && char.IsAsciiLetter(text[j]))
            {
                j++;
            }

            if (boundary && j < end && text[j] == '=')
            {
                string name = text[i..j].ToLowerInvariant();
                bool isPassword = PasswordNames.Contains(name);
                if (isPassword || UserNames.Contains(name))
                {
                    int valueEnd = PathValueEnd(text, j + 1, end);
                    tokens.Add(new PathToken(i, j + 1, valueEnd, isPassword));
                    i = Math.Max(valueEnd, j + 1);
                    continue;
                }
            }

            i = j;
        }

        return tokens.Any(token => token.IsPassword) ? tokens : [];
    }

    private static int PathValueEnd(string text, int from, int end)
    {
        for (int p = from; p < end; p++)
        {
            char c = text[p];
            if (c == '/' || (c is '&' or ';' && NamesNext(text, p + 1, end, allowDigits: true)) || (c == '_' && NamesNext(text, p + 1, end, allowDigits: false)))
            {
                return p;
            }
        }

        return end;
    }

    private static bool NamesNext(string text, int from, int end, bool allowDigits)
    {
        int p = from;
        while (p < end && (char.IsAsciiLetter(text[p]) || (allowDigits && (char.IsAsciiDigit(text[p]) || text[p] is '_' or '-' or '.'))))
        {
            p++;
        }

        return p > from && p < end && text[p] == '=';
    }

    /// <summary>
    /// True when the address holds a placeholder anywhere but as the whole value of a query pair
    /// named for its kind: in the path, under another name, or as part of a value. Such a link
    /// would put the login where nothing redacts it, so it is refused as holding a login.
    /// </summary>
    public static bool HasStrayPlaceholder(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return MentionsPlaceholder(WithoutPlaceholders(address));
    }

    /// <summary>The address as written, with every query pair that holds a placeholder of its own kind left out: what is judged for a login.</summary>
    public static string WithoutPlaceholders(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        List<PathToken> inPath = PathPlaceholders(address);
        for (int index = inPath.Count - 1; index >= 0; index--)
        {
            address = address.Remove(inPath[index].NameStart, inPath[index].ValueEnd - inPath[index].NameStart);
        }

        (int question, int end) = QueryOf(address);
        if (question < 0)
        {
            return address;
        }

        string[] kept = [.. address[(question + 1)..end].Split('&').Where(pair => PlaceholderOf(pair) is null)];
        return address[..(question + 1)] + string.Join('&', kept) + address[end..];
    }

    /// <summary>
    /// The address to dial: each placeholder pair given its value, in one pass, so that nothing a
    /// value holds is read as a placeholder again. Values are encoded only where a query value must
    /// be (<c>&amp;</c>, <c>#</c>, <c>%</c>, <c>+</c>, spaces, controls and non-ASCII), so a camera
    /// that compares the raw query gets the login as typed. Only for the connection itself; what is
    /// logged is the stored address, redacted.
    /// </summary>
    public static Uri Fill(Uri address, string? userName, string? password)
    {
        ArgumentNullException.ThrowIfNull(address);
        string text = address.OriginalString;
        if (!HasPlaceholders(address))
        {
            return address;
        }

        // The path first: its values go in as written, apart from what would end the path.
        List<PathToken> inPath = PathPlaceholders(text);
        for (int index = inPath.Count - 1; index >= 0; index--)
        {
            PathToken token = inPath[index];
            text = text[..token.ValueStart] + EncodePathValue(token.IsPassword ? password ?? string.Empty : userName ?? string.Empty) + text[token.ValueEnd..];
        }

        (int question, int end) = QueryOf(text);
        if (question < 0 || !Pairs(text).Any(pair => pair.Placeholder is not null))
        {
            return new Uri(text, UriKind.Absolute);
        }

        string[] pairs = text[(question + 1)..end].Split('&');
        for (int index = 0; index < pairs.Length; index++)
        {
            string? placeholder = PlaceholderOf(pairs[index]);
            if (placeholder is null)
            {
                continue;
            }

            int equals = pairs[index].IndexOf('=', StringComparison.Ordinal);
            pairs[index] = pairs[index][..(equals + 1)] + EncodeValue(placeholder == RawPassword ? password ?? string.Empty : userName ?? string.Empty);
        }

        return new Uri(text[..(question + 1)] + string.Join('&', pairs) + text[end..], UriKind.Absolute);
    }

    /// <summary>
    /// A login value made safe to put back into a path, for the cameras that read it as written:
    /// only what would end the path or break the address is encoded (<c>/</c>, <c>?</c>, <c>#</c>,
    /// spaces, controls and non-ASCII). An <c>@</c>, <c>%</c> or <c>_</c> stays as typed.
    /// </summary>
    public static string EncodePathValue(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var encoded = new StringBuilder(value.Length);
        Span<byte> bytes = stackalloc byte[4];
        foreach (Rune rune in value.EnumerateRunes())
        {
            if (rune.Value is > 0x20 and < 0x7F && rune.Value is not ('/' or '?' or '#'))
            {
                encoded.Append((char)rune.Value);
                continue;
            }

            int length = rune.EncodeToUtf8(bytes);
            foreach (byte part in bytes[..length])
            {
                encoded.Append('%').Append(part.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        return encoded.ToString();
    }

    /// <summary>A query value made safe to put back: only what would end or change the value is encoded.</summary>
    public static string EncodeValue(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var encoded = new StringBuilder(value.Length);
        Span<byte> bytes = stackalloc byte[4];
        foreach (Rune rune in value.EnumerateRunes())
        {
            if (rune.Value is > 0x20 and < 0x7F && rune.Value is not ('&' or '#' or '%' or '+'))
            {
                encoded.Append((char)rune.Value);
                continue;
            }

            int length = rune.EncodeToUtf8(bytes);
            foreach (byte part in bytes[..length])
            {
                encoded.Append('%').Append(part.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        return encoded.ToString();
    }

    /// <summary>The raw placeholder a pair holds as its whole value under a name of its kind, or null.</summary>
    private static string? PlaceholderOf(string pair)
    {
        (string? name, string value, _) = Pair(pair);
        return name switch
        {
            not null when PasswordNames.Contains(name) && value == RawPassword => RawPassword,
            not null when UserNames.Contains(name) && value == RawUser => RawUser,
            _ => null,
        };
    }

    private static IEnumerable<(string Pair, string? Placeholder)> Pairs(string address)
    {
        (int question, int end) = QueryOf(address);
        return question < 0 ? [] : address[(question + 1)..end].Split('&').Select(pair => (pair, PlaceholderOf(pair)));
    }

    /// <summary>Where the query starts ('?') and ends (the '#' or the end), or (-1, -1).</summary>
    private static (int Question, int End) QueryOf(string address)
    {
        int hash = address.IndexOf('#', StringComparison.Ordinal);
        int question = address.IndexOf('?', StringComparison.Ordinal);
        if (question < 0 || (hash >= 0 && hash < question))
        {
            return (-1, -1);
        }

        return (question, hash < 0 ? address.Length : hash);
    }

    /// <summary>True when the text names a placeholder in any spelling: raw, percent-encoded, in any case. A camera's own text that does is not trusted with a login.</summary>
    public static bool MentionsPlaceholder(string text)
    {
        string decoded = Decode(text);
        return decoded.Contains(RawUser, StringComparison.OrdinalIgnoreCase) || decoded.Contains(RawPassword, StringComparison.OrdinalIgnoreCase)
            || Decode(decoded).Contains(RawUser, StringComparison.OrdinalIgnoreCase) || Decode(decoded).Contains(RawPassword, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The lower-case, decoded name and the decoded value of a <c>name=value</c> pair; a null name when it has no '='.</summary>
    private static (string? Name, string Value, int EqualsAt) Pair(string pair)
    {
        int equals = pair.IndexOf('=', StringComparison.Ordinal);
        return equals <= 0 ? (null, string.Empty, -1) : (Decode(pair[..equals]).ToLowerInvariant(), Decode(pair[(equals + 1)..]), equals);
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
