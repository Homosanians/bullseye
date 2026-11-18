using System.Text.Json.Nodes;

namespace Bullseye.Control.Domain.SmartSearch;

/// <summary>The cosines from which a match of one model reads "good" and "strong" (1g D13), for one query language.</summary>
public sealed record ScoreBand(double Good, double Strong);

/// <summary>
/// One embedding model's bands per query language (1g D13, amended): the catalogue entry's <c>scoreBands</c>,
/// <c>{ "&lt;language&gt;": { "good": g, "strong": s }, ... }</c>, measured per model and version. A query takes its language's band; a
/// query whose language is mixed, unknown or not measured for the model takes <see cref="Lower"/>.
/// </summary>
public sealed class ScoreBands
{
    private ScoreBands(IReadOnlyDictionary<string, ScoreBand> byLanguage)
    {
        ByLanguage = byLanguage;
        Lower = new ScoreBand(byLanguage.Values.Min(band => band.Good), byLanguage.Values.Min(band => band.Strong));
    }

    /// <summary>The band of each measured language, by its code (<see cref="QueryLanguage"/>).</summary>
    public IReadOnlyDictionary<string, ScoreBand> ByLanguage { get; }

    /// <summary>The lowest good and strong over the measured languages: the band of a query whose language is not one of them.</summary>
    public ScoreBand Lower { get; }

    /// <summary>The band a query of this text is read by.</summary>
    public ScoreBand For(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return QueryLanguage.Of(text) is { } language && ByLanguage.TryGetValue(language, out ScoreBand? band) ? band : Lower;
    }

    /// <summary>
    /// The bands of a catalogue entry's <c>scoreBands</c>; null when there are none, or when a language lacks either number or its good is above its strong (no word is
    /// then better than a guessed one).
    /// </summary>
    public static ScoreBands? Parse(JsonNode? node)
    {
        if (node is not JsonObject languages || languages.Count == 0)
        {
            return null;
        }

        var bands = new Dictionary<string, ScoreBand>(StringComparer.Ordinal);
        foreach ((string language, JsonNode? value) in languages)
        {
            if (value is not JsonObject band || Number(band["good"]) is not { } good || Number(band["strong"]) is not { } strong || good > strong)
            {
                return null;
            }

            bands[language] = new ScoreBand(good, strong);
        }

        return new ScoreBands(bands);
    }

    private static double? Number(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue(out double number) && double.IsFinite(number) ? number : null;
}

/// <summary>A query's language, read from its letters alone (1g D13, amended): any Cyrillic letter makes it Russian, else any Latin letter English.</summary>
public static class QueryLanguage
{
    public const string English = "en";
    public const string Russian = "ru";

    /// <summary>The language of the text's letters; null when it has neither Cyrillic nor Latin ones (the lower band then).</summary>
    public static string? Of(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        bool latin = false, cyrillic = false;
        foreach (char letter in text)
        {
            if (!char.IsLetter(letter))
            {
                continue;
            }

            if (letter is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') || (letter is >= 'À' and <= 'ɏ'))
            {
                latin = true;
            }
            else if (letter is >= 'Ѐ' and <= 'ӿ')
            {
                cyrillic = true;
            }
        }

        // A Russian sentence often names a make or a word in Latin letters ("красная BMW"): any Cyrillic makes it Russian.
        return cyrillic ? Russian : latin ? English : null;
    }
}

/// <summary>
/// The word a vector score earns (1g D13): <see cref="Strong"/>, <see cref="Good"/>, or none; shown with the number. A ranked result under
/// good that its query's floor let through reads <see cref="Possible"/> (<see cref="OfRanked"/>); a condition never does.
/// </summary>
public static class StrengthWords
{
    public const string Strong = "strong";
    public const string Good = "good";

    /// <summary>A ranked result under good: it stands out of what its query scored (<see cref="RelativeFloor"/>), and is shown as the weaker match it is.</summary>
    public const string Possible = "possible";

    /// <summary>
    /// The probability from which an attribute's value reads "strong" (D13, a constant of the plan); from the camera's least confidence it
    /// reads "good", and below it the value passes nothing.
    /// </summary>
    public const double AttributeStrong = 0.8;

    /// <summary>The cosine a strength word asks of a band: <see cref="ScoreBand.Good"/> or <see cref="ScoreBand.Strong"/>; null for any other word.</summary>
    public static double? Least(string word, ScoreBand band)
    {
        ArgumentNullException.ThrowIfNull(band);
        return word switch
        {
            Strong => band.Strong,
            Good => band.Good,
            _ => null,
        };
    }

    /// <summary>The word of <paramref name="score"/> in <paramref name="band"/>; null below good, which passes no condition.</summary>
    public static string? Of(double score, ScoreBand band)
    {
        ArgumentNullException.ThrowIfNull(band);
        return score >= band.Strong ? Strong : score >= band.Good ? Good : null;
    }

    /// <summary>The word of a ranked result: as <see cref="Of"/>, and <see cref="Possible"/> under good.</summary>
    public static string OfRanked(double score, ScoreBand band) => Of(score, band) ?? Possible;
}
