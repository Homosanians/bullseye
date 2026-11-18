using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Bullseye.Control.Domain.SmartSearch;

/// <summary>A place a sentence may name: a camera, or a zone (with its camera), by its id and its name as the user gave it.</summary>
public sealed record QueryPlace(string Id, string Name, string? CameraId = null);

/// <summary>
/// One word lifted out of a sentence (1g D16): a <see cref="Camera"/> or <see cref="Zone"/> by its id, or a <see cref="Day"/> as the span of
/// that day on the box's clock. <paramref name="Phrase"/> is the words as written, so the user sees what was lifted and can take it back.
/// </summary>
public sealed record QueryChip(string Kind, string Phrase, string? Id = null, DateTimeOffset? From = null, DateTimeOffset? To = null)
{
    public const string Camera = "camera", Zone = "zone", Day = "day";
}

/// <summary>A sentence split by <see cref="QueryWords.Split"/>: what is left to encode, and the words lifted out of it, in the sentence's order.</summary>
public sealed record QuerySplit(string Rest, IReadOnlyList<QueryChip> Chips);

/// <summary>
/// Time and place words in a sentence (1g D16, the spec's "at the gate yesterday"): camera and zone names, and the day words "today",
/// "yesterday" and the weekdays in English and Russian, are lifted out into chips the user sees and can remove; the rest is encoded. A
/// name is lifted only as a whole word or words, any case, with a preposition or article just before it ("at the gate", "у калитки" is
/// not a name and stays). A place's name right after "a", "this" and their like is an ordinary noun ("parked in an entrance"), not the
/// camera, and stays: a lift narrows the search, so a wrong one hides results while a missed one only leaves a word to read. A preposition
/// or article left right against a lifted phrase goes with it, and no other word ever does. Nothing else is parsed. Pure.
/// </summary>
public static partial class QueryWords
{
    /// <summary>The day words and how many days back each is from today, or the weekday it names.</summary>
    private static readonly (string Word, int? DaysBack, DayOfWeek? Weekday)[] Days =
    [
        ("today", 0, null), ("yesterday", 1, null), ("сегодня", 0, null), ("вчера", 1, null),
        ("monday", null, DayOfWeek.Monday), ("tuesday", null, DayOfWeek.Tuesday), ("wednesday", null, DayOfWeek.Wednesday),
        ("thursday", null, DayOfWeek.Thursday), ("friday", null, DayOfWeek.Friday), ("saturday", null, DayOfWeek.Saturday),
        ("sunday", null, DayOfWeek.Sunday),
        ("понедельник", null, DayOfWeek.Monday), ("вторник", null, DayOfWeek.Tuesday), ("среда", null, DayOfWeek.Wednesday),
        ("среду", null, DayOfWeek.Wednesday), ("четверг", null, DayOfWeek.Thursday), ("пятница", null, DayOfWeek.Friday),
        ("пятницу", null, DayOfWeek.Friday), ("суббота", null, DayOfWeek.Saturday), ("субботу", null, DayOfWeek.Saturday),
        ("воскресенье", null, DayOfWeek.Sunday),
    ];

    /// <summary>The words that go with a lifted name or day when they stand just before it: a preposition, then an article.</summary>
    private const string Lead = @"(?:(?:at|on|in|near|by|from|last|в|во|на|у|возле|около)\s+)?(?:the\s+)?";

    /// <summary>The words after which a place's name is an ordinary noun, English and Russian.</summary>
    private const string Determiners = "a|an|this|that|these|those|my|our|your|his|her|their|some|any|each|every|one|"
        + "этот|эта|это|эти|этой|этом|тот|та|те|мой|моя|моё|наш|наша|наше|ваш|ваша|какой|какая|какое|каждый|каждая|одна|один";

    /// <summary>What may not hang right before a lifted phrase: prepositions, the longest first, and articles.</summary>
    private const string Hanging = "in front of|on top of|next to|close to|out of|рядом с|"
        + "of|to|at|on|in|near|by|from|with|for|into|onto|behind|beside|the|a|an|"
        + "в|во|на|у|возле|около|напротив|с|со|к|ко|из|от|по|за|под|над|при|для|перед";

    /// <summary>What goes with a day word when it stands just before it, besides <see cref="Lead"/>: "this Monday", "эту пятницу".</summary>
    private const string DayLead = @"(?:(?:this|этот|эта|эту|это)\s+)?";

    /// <summary>
    /// Lifts the camera and zone names and the day words out of <paramref name="text"/>. A weekday is the latest such day, today
    /// included. <paramref name="keep"/> are phrases the user took back from chips: they stay in the sentence.
    /// </summary>
    public static QuerySplit Split(
        string text, IReadOnlyList<QueryPlace> cameras, IReadOnlyList<QueryPlace> zones, DateTimeOffset now, TimeZoneInfo boxZone,
        IReadOnlyCollection<string>? keep = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(cameras);
        ArgumentNullException.ThrowIfNull(zones);
        ArgumentNullException.ThrowIfNull(boxZone);
        var kept = new HashSet<string>((keep ?? []).Select(Fold), StringComparer.Ordinal);

        // Longest first, so "Back gate" is lifted before "gate"; a name that is also a day word is a place. A name several cameras (or
        // zones) share is one word that lifts a chip for each of them.
        var words = new List<(string Word, bool Place, Func<string, IEnumerable<QueryChip>> Chips)>();
        words.AddRange(Places(cameras, QueryChip.Camera).Select(place => (place.Word, true, place.Chips)));
        words.AddRange(Places(zones, QueryChip.Zone).Select(place => (place.Word, true, place.Chips)));
        words.AddRange(Days.Select(day => (day.Word, false, (Func<string, IEnumerable<QueryChip>>)(phrase => [DayChip(phrase, day.DaysBack, day.Weekday, now, boxZone)]))));

        var found = new List<(int At, QueryChip Chip)>();
        string rest = text;
        foreach ((string word, bool place, Func<string, IEnumerable<QueryChip>> chips) in words.OrderByDescending(word => word.Word.Length))
        {
            if (kept.Contains(Fold(word)))
            {
                continue;
            }

            string noun = place ? $@"(?<!(?<![\p{{L}}\p{{N}}])(?:{Determiners})\s+)" : string.Empty;
            string lead = place ? Lead : Lead + DayLead;
            var pattern = new Regex($@"(?<![\p{{L}}\p{{N}}]){noun}{lead}(?<name>{Regex.Escape(word)})(?![\p{{L}}\p{{N}}])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            rest = pattern.Replace(rest, match =>
            {
                found.AddRange(chips(match.Groups["name"].Value).Select(chip => (match.Index, chip)));
                return new string('\u0001', match.Length);
            });
        }

        return new QuerySplit(Tidy(rest), [.. found.OrderBy(hit => hit.At).Select(hit => hit.Chip)]);
    }

    /// <summary>The places' names, each once (any case), with a chip for every place of that name.</summary>
    private static IEnumerable<(string Word, Func<string, IEnumerable<QueryChip>> Chips)> Places(IReadOnlyList<QueryPlace> places, string kind) =>
        places.Where(place => place.Name.Trim().Length > 0)
            .GroupBy(place => Fold(place.Name), StringComparer.Ordinal)
            .Select(named => (named.First().Name.Trim(),
                (Func<string, IEnumerable<QueryChip>>)(phrase => named.Select(place => new QueryChip(kind, phrase, place.Id)).ToList())));

    private static QueryChip DayChip(string phrase, int? daysBack, DayOfWeek? weekday, DateTimeOffset now, TimeZoneInfo boxZone)
    {
        DateTime today = TimeZoneInfo.ConvertTime(now, boxZone).Date;
        int back = daysBack ?? (((int)today.DayOfWeek - (int)weekday!.Value) + 7) % 7;
        DateTime day = today.AddDays(-back);
        return new QueryChip(QueryChip.Day, phrase, null, Start(day, boxZone), Start(day.AddDays(1), boxZone));
    }

    /// <summary>The moment a local day starts on the box's clock (a start skipped by a clock change is its first moment that exists).</summary>
    private static DateTimeOffset Start(DateTime day, TimeZoneInfo boxZone)
    {
        DateTime local = DateTime.SpecifyKind(day, DateTimeKind.Unspecified);
        while (boxZone.IsInvalidTime(local))
        {
            local = local.AddMinutes(30);
        }

        return new DateTimeOffset(local, boxZone.GetUtcOffset(local));
    }

    /// <summary>The rest of the sentence: the lifted spans gone, spaces made single, and commas or dots left alone at an edge dropped.</summary>
    private static string Tidy(string rest)
    {
        string spaced = HangingWords().Replace(rest, "\u0001");
        spaced = Lifted().Replace(spaced, " ");
        spaced = Spaces().Replace(spaced, " ");
        spaced = LoosePunctuation().Replace(spaced, "$1");
        return spaced.Trim().Trim(',', ';', '.', ' ').Trim();
    }

    private static string Fold(string phrase) => phrase.Trim().ToLower(CultureInfo.InvariantCulture).Normalize(NormalizationForm.FormC);

    [GeneratedRegex("\u0001+")]
    private static partial Regex Lifted();

    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?:" + Hanging + @")\s+\u0001", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HangingWords();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\s+([,;.])(?=\s|$)|(?<=^|[,;.])\s*[,;.]")]
    private static partial Regex LoosePunctuation();
}
