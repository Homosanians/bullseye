using System.Text;

namespace Bullseye.Control.Domain.Tier2;

/// <summary>
/// How a search's query found a read's text, in the order Search ranks them (<see cref="EnrichmentText.Rank{T}"/>): the text itself (folded),
/// one character off, then, from <see cref="EnrichmentText.PartMinLength"/> characters, a text that starts with the query, then one that holds
/// it. One character off comes before a part: it is the whole plate typed, read with one character wrong.
/// </summary>
public enum TextSearchMatch
{
    Exact = 0,
    Near = 1,
    Prefix = 2,
    Part = 3,
}

/// <summary>
/// The text of a module's read (a module whose manifest's <c>tier2.text</c> is on: licence plates in 1f) as the box keeps, matches and
/// logs it (1f Q4, D9):
/// <list type="bullet">
/// <item><see cref="Normalize"/>: upper case, letters and digits only (spaces, dashes and dots dropped), each script's look-alikes of a
/// Latin capital as their Latin twins (<see cref="LookAlikes"/>): what a read is stored as.</item>
/// <item><see cref="Fold"/>: the normalized text with the characters an OCR confuses folded to one (0/O/D/Q, 1/I/L, 2/Z, 5/S, 8/B,
/// 6/G): the search key, and what alerts match on, never an edit distance (Q4).</item>
/// <item><see cref="Matches"/>: a pattern with <c>?</c> (one character) and <c>*</c> (any run, none included), on the folded forms.</item>
/// <item><see cref="Distance"/> and <see cref="Rank{T}"/>: Search's tolerance (D9): without a wildcard, the reads within one edit of the
/// folded query are found too, ranked after the exact ones, newest first within each.</item>
/// <item><see cref="Redact"/>: every such text in a log line (<c>A1***45</c>): it is personal data (1f Global Constraints).</item>
/// </list>
/// </summary>
public static class EnrichmentText
{
    /// <summary>One character of any kind in a pattern.</summary>
    public const char One = '?';

    /// <summary>Any run of characters in a pattern, none included.</summary>
    public const char Any = '*';

    /// <summary>The longest text kept; a longer read is cut there.</summary>
    public const int MaxLength = 16;

    /// <summary>Upper case, letters and digits only. Empty when nothing is left.</summary>
    public static string Normalize(string? text) => Clean(text, wildcards: false);

    /// <summary>The folded form of a text (normalized first): the search key, and what alerts match on.</summary>
    public static string Fold(string? text)
    {
        string normal = Normalize(text);
        return FoldNormal(normal);
    }

    /// <summary>A pattern normalized, its <c>?</c> and <c>*</c> kept: a list entry with a character it cannot read (Q4), as stored.</summary>
    public static string NormalizePattern(string? pattern) => Clean(pattern, wildcards: true);

    /// <summary>A pattern normalized and folded, its <c>?</c> and <c>*</c> kept.</summary>
    public static string FoldPattern(string? pattern) => FoldNormal(Clean(pattern, wildcards: true));

    /// <summary>True when a pattern holds <c>?</c> or <c>*</c>.</summary>
    public static bool HasWildcard(string? pattern) => pattern is not null && (pattern.Contains(One, StringComparison.Ordinal) || pattern.Contains(Any, StringComparison.Ordinal));

    /// <summary>
    /// True when <paramref name="text"/> matches <paramref name="pattern"/> on their folded forms: <c>?</c> is one character, <c>*</c> any
    /// run. A pattern without a wildcard matches its folded text exactly (a list entry, Q4).
    /// </summary>
    public static bool Matches(string? pattern, string? text)
    {
        string p = FoldPattern(pattern);
        string t = Fold(text);
        return p.Length > 0 && Glob(p, t);
    }

    /// <summary>
    /// True when <paramref name="text"/> matches <paramref name="pattern"/> as written: on their normalized forms, nothing folded (<c>?</c> and
    /// <c>*</c> as in <see cref="Matches"/>). A match that needs the fold is a read with similar characters.
    /// </summary>
    public static bool MatchesAsWritten(string? pattern, string? text)
    {
        string p = NormalizePattern(pattern);
        return p.Length > 0 && Glob(p, Normalize(text));
    }

    /// <summary>
    /// How far a read is from a query, on their folded forms: 0 when it matches (with the query's wildcards), 1 when a query without a
    /// wildcard is one insertion, deletion or change away, null otherwise.
    /// </summary>
    public static int? Distance(string? query, string? text)
    {
        if (Matches(query, text))
        {
            return 0;
        }

        if (HasWildcard(query))
        {
            return null;
        }

        string q = Fold(query);
        string t = Fold(text);
        return q.Length > 0 && WithinOneEdit(q, t) ? 1 : null;
    }

    /// <summary>
    /// The folded keys and <c>GLOB</c> patterns that find every text within <see cref="Distance"/> of <paramref name="query"/> in one look-up
    /// of the search key: the folded pattern itself with a wildcard; without one, the folded text, each character changed (<c>?</c> in its
    /// place), each one left out, and one more anywhere (D9). Empty when the query has no letter or digit.
    /// </summary>
    public static IReadOnlyList<string> SearchPatterns(string? query)
    {
        string folded = FoldPattern(query);
        if (folded.Trim(Any).Length == 0)
        {
            return [];
        }

        if (HasWildcard(folded))
        {
            return [folded];
        }

        var patterns = new List<string> { folded };
        void Add(string pattern)
        {
            if (!patterns.Contains(pattern, StringComparer.Ordinal))
            {
                patterns.Add(pattern);
            }
        }

        for (int i = 0; i <= folded.Length; i++)
        {
            Add(folded.Insert(i, "?"));
            if (i < folded.Length)
            {
                Add(string.Concat(folded.AsSpan(0, i), "?", folded.AsSpan(i + 1)));
                if (folded.Length > 1)
                {
                    Add(folded.Remove(i, 1));
                }
            }
        }

        return patterns;
    }

    /// <summary>
    /// The shortest folded query a search looks for as a part of a text. Three: plates are six to nine characters over an alphabet the fold shrinks to about thirty, so two characters sit in
    /// about one plate in a hundred or more (thousands of a busy box's reads), while three narrow that some thirty times; and three is what
    /// a person remembers of a plate (its digits). Shorter queries keep the whole-text search (<see cref="Distance"/>).
    /// </summary>
    public const int PartMinLength = 3;

    /// <summary>
    /// The folded query a search looks for as a part of a text: null when it holds a wildcard (the user's own pattern, matched whole) or is
    /// shorter than <see cref="PartMinLength"/>.
    /// </summary>
    public static string? PartQuery(string? query)
    {
        if (HasWildcard(query))
        {
            return null;
        }

        string folded = Fold(query);
        return folded.Length >= PartMinLength ? folded : null;
    }

    /// <summary>
    /// How a search's query found a text, best first: <see cref="TextSearchMatch.Exact"/> when it matches (<see cref="Distance"/> 0), then
    /// <see cref="TextSearchMatch.Near"/> one edit away, then, with <paramref name="parts"/> and a <see cref="PartQuery"/>, a text that starts
    /// with it (<see cref="TextSearchMatch.Prefix"/>) or holds it (<see cref="TextSearchMatch.Part"/>); null when it does not find it. Without
    /// <paramref name="parts"/> it is <see cref="Distance"/>, as watch-lists and alerts match (never a part).
    /// </summary>
    public static TextSearchMatch? SearchMatchOf(string? query, string? text, bool parts)
    {
        switch (Distance(query, text))
        {
            case 0:
                return TextSearchMatch.Exact;
            case 1:
                return TextSearchMatch.Near;
        }

        if (!parts || PartQuery(query) is not { } part)
        {
            return null;
        }

        string folded = Fold(text);
        return folded.StartsWith(part, StringComparison.Ordinal) ? TextSearchMatch.Prefix
            : folded.Contains(part, StringComparison.Ordinal) ? TextSearchMatch.Part
            : null;
    }

    /// <summary>
    /// Where a search's query sits in a text as a part: its first place and its length, in the text as stored (normalized; the fold keeps
    /// every character in its place). Null when the query is no <see cref="PartQuery"/> or the text does not hold it.
    /// </summary>
    public static (int Start, int Length)? PartAt(string? query, string? text)
    {
        if (PartQuery(query) is not { } part)
        {
            return null;
        }

        int start = Fold(text).IndexOf(part, StringComparison.Ordinal);
        return start < 0 ? null : (start, part.Length);
    }

    /// <summary>
    /// The items a search's query finds (<see cref="SearchMatchOf"/>, parts included), exact matches first, then one edit away, then the
    /// texts that start with it, then those that hold it; newest first within each. The one pure function Search ranks by (D9).
    /// </summary>
    public static IReadOnlyList<T> Rank<T>(string? query, IEnumerable<T> items, Func<T, string?> text, Func<T, DateTimeOffset> at)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(at);
        return [.. items
            .Select(item => (Item: item, Match: SearchMatchOf(query, text(item), parts: true)))
            .Where(each => each.Match is not null)
            .OrderBy(each => each.Match)
            .ThenByDescending(each => at(each.Item))
            .Select(each => each.Item)];
    }

    /// <summary>
    /// A text as a log line may show it: the first two and the last two characters, the rest <c>***</c> (<c>A1***45</c>); a text of four
    /// characters or fewer is all <c>***</c>.
    /// </summary>
    public static string Redact(string? text)
    {
        string normal = Normalize(text);
        return normal.Length <= 4 ? "***" : string.Concat(normal.AsSpan(0, 2), "***", normal.AsSpan(normal.Length - 2));
    }

    private static string Clean(string? text, bool wildcards)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(text.Length, MaxLength));
        foreach (char c in text)
        {
            if (builder.Length == MaxLength)
            {
                break;
            }

            if (char.IsLetterOrDigit(c))
            {
                builder.Append(Latin(char.ToUpperInvariant(c)));
            }
            else if (wildcards && (c == One || c == Any))
            {
                // Two stars in a row are one.
                if (c == Any && builder.Length > 0 && builder[^1] == Any)
                {
                    continue;
                }

                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    private static string FoldNormal(string normal)
    {
        if (normal.Length == 0)
        {
            return normal;
        }

        return string.Create(normal.Length, normal, static (span, source) =>
        {
            for (int i = 0; i < source.Length; i++)
            {
                span[i] = FoldChar(source[i]);
            }
        });
    }

    /// <summary>
    /// Each script's capitals that look like a Latin capital, as their Latin twins (plates of other countries and
    /// alphabets), so a read typed in its plate's own script or in Latin is one text. Cyrillic: the twelve of Russian plates
    /// (А В Е К М Н О Р С Т У Х, unchanged, so every stored key is the same) and І (Ukrainian, Belarusian, Kazakh), Ј (Serbian, Macedonian)
    /// and Ѕ (Macedonian). Greek: the fourteen of Greek plates (Α Β Ε Ζ Η Ι Κ Μ Ν Ο Ρ Τ Υ Χ). A letter with no twin (Ж, Ө, Λ, a kana) stays
    /// itself; one that looks like a twin only in some fonts (Ү, Ұ) is left out, so no two letters of a script land on one twin. Latin, kana
    /// and other have none. The plates module's formats file states the same tables (<c>scripts</c>), kept equal by a test, and names a
    /// format's script from these.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<char, char>> LookAlikes { get; } = new OrderedDictionary<string, IReadOnlyDictionary<char, char>>(StringComparer.Ordinal)
    {
        ["latin"] = new Dictionary<char, char>(),
        ["cyrillic"] = Pairs("АA", "ВB", "ЕE", "КK", "МM", "НH", "ОO", "РP", "СC", "ТT", "УY", "ХX", "ІI", "ЈJ", "ЅS"),
        ["greek"] = Pairs("ΑA", "ΒB", "ΕE", "ΖZ", "ΗH", "ΙI", "ΚK", "ΜM", "ΝN", "ΟO", "ΡP", "ΤT", "ΥY", "ΧX"),
        ["kana"] = new Dictionary<char, char>(),
        ["other"] = new Dictionary<char, char>(),
    };

    /// <summary>Every script's look-alikes in one map: a character is in one script only.</summary>
    private static readonly Dictionary<char, char> Twins = LookAlikes.Values.SelectMany(table => table).ToDictionary(pair => pair.Key, pair => pair.Value);

    private static Dictionary<char, char> Pairs(params string[] pairs) => pairs.ToDictionary(pair => pair[0], pair => pair[1]);

    /// <summary>A capital's Latin twin when its script has one, else itself.</summary>
    private static char Latin(char c) => Twins.TryGetValue(c, out char twin) ? twin : c;

    private static char FoldChar(char c) => c switch
    {
        'O' or 'D' or 'Q' => '0',
        'I' or 'L' => '1',
        'Z' => '2',
        'S' => '5',
        'B' => '8',
        'G' => '6',
        _ => c,
    };

    /// <summary><c>?</c> and <c>*</c> over two folded strings, by the classic two-pointer walk with one backtrack point.</summary>
    private static bool Glob(string pattern, string text)
    {
        int p = 0, t = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && (pattern[p] == One || pattern[p] == text[t]))
            {
                p++;
                t++;
            }
            else if (p < pattern.Length && pattern[p] == Any)
            {
                star = p++;
                mark = t;
            }
            else if (star >= 0)
            {
                p = star + 1;
                t = ++mark;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == Any)
        {
            p++;
        }

        return p == pattern.Length;
    }

    private static bool WithinOneEdit(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 1)
        {
            return false;
        }

        if (a.Length > b.Length)
        {
            (a, b) = (b, a);
        }

        int i = 0;
        while (i < a.Length && a[i] == b[i])
        {
            i++;
        }

        if (i == a.Length)
        {
            return true;
        }

        return a.Length == b.Length
            ? a.AsSpan(i + 1).SequenceEqual(b.AsSpan(i + 1))
            : a.AsSpan(i).SequenceEqual(b.AsSpan(i + 1));
    }
}
