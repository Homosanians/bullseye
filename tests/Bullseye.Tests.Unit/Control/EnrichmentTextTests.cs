using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Modules;

namespace Bullseye.Tests.Unit.Control;

/// <summary>1f Task 12 (Q4, D9): plate text normalized, folded, matched with wildcards, ranked by one edit, and redacted. Synthetic plates only.</summary>
public sealed class EnrichmentTextTests
{
    [Fact]
    public void Folding_maps_O_to_0_and_S_to_5()
    {
        Assert.Equal("0", EnrichmentText.Fold("O"));
        Assert.Equal("5", EnrichmentText.Fold("S"));
        Assert.Equal("0001125586", EnrichmentText.Fold("ODQILZSSBG"));
        Assert.Equal(EnrichmentText.Fold("A123QW45"), EnrichmentText.Fold("A123QW4S"));
    }

    [Fact]
    public void A_russian_plate_in_cyrillic_and_in_latin_is_one_text_and_one_key()
    {
        // Synthetic, in the Russian shape: letter, three digits, two letters, region.
        const string Cyrillic = "А123ВЕ00";
        const string Latin = "A123BE00";

        Assert.Equal(Latin, EnrichmentText.Normalize(Cyrillic));
        Assert.Equal(EnrichmentText.Fold(Latin), EnrichmentText.Fold(Cyrillic));
        Assert.Equal("KMHOPCTYX", EnrichmentText.Normalize("кмнорстух"));
        Assert.True(EnrichmentText.Matches("а12?ве00", Latin));
        Assert.True(EnrichmentText.Matches("A12?BE00", Cyrillic));
        Assert.Equal("A1***00", EnrichmentText.Redact(Cyrillic));
    }

    [Fact]
    public void Look_alikes_of_cyrillic_beyond_russian_and_of_greek_are_their_latin_twins()
    {
        // Invented texts: Ukrainian and Belarusian І, Serbian Ј, Macedonian Ѕ; Greek capitals and small letters.
        Assert.Equal("IJS", EnrichmentText.Normalize("ІЈЅ"));
        Assert.Equal("ABEZHIKMNOPTYX", EnrichmentText.Normalize("ΑΒΕΖΗΙΚΜΝΟΡΤΥΧ"));
        Assert.Equal("ABE", EnrichmentText.Normalize("αβε"));
        Assert.True(EnrichmentText.Matches("ΑΒΕ01", "ABE01"));
        Assert.True(EnrichmentText.Matches("AІ1ВС", "AI1BC"));

        // A letter with no Latin twin stays itself: typed in its script, it finds only itself.
        Assert.Equal("Ж1Ө2Λ", EnrichmentText.Normalize("ж1ө2λ"));
    }

    [Fact]
    public void A_key_stored_before_the_scripts_still_matches_and_is_the_same_key()
    {
        // An existing-style row: the text as the reader gave it (Latin), its search key as stored then: Fold of the Latin text.
        const string StoredText = "A123BE00";
        const string StoredKey = "A1238E00";

        Assert.Equal(StoredKey, EnrichmentText.Fold(StoredText));
        Assert.Equal(StoredKey, EnrichmentText.Fold("А123ВЕ00"));
        Assert.Equal(StoredKey, EnrichmentText.FoldPattern("а123ве00"));
        Assert.True(EnrichmentText.Matches("А123ВЕ00", StoredText));
        Assert.True(EnrichmentText.Matches("A12?BE00", StoredText));
    }

    [Fact]
    public void Each_script_s_look_alikes_land_on_distinct_latin_capitals()
    {
        foreach ((string script, IReadOnlyDictionary<char, char> table) in EnrichmentText.LookAlikes)
        {
            Assert.All(table, pair => Assert.True(char.IsAsciiLetterUpper(pair.Value), $"{script}: {pair.Key} lands on {pair.Value}"));
            Assert.Equal(table.Count, table.Values.Distinct().Count());
        }

        // No character is in two scripts' tables, so the fold over every script is one map.
        Assert.Equal(EnrichmentText.LookAlikes.Sum(script => script.Value.Count), EnrichmentText.LookAlikes.SelectMany(script => script.Value.Keys).Distinct().Count());
        Assert.Equal(["latin", "cyrillic", "greek", "kana", "other"], EnrichmentText.LookAlikes.Keys);
    }

    [Fact]
    public void Normalizing_keeps_letters_and_digits_upper_case()
    {
        Assert.Equal("QX7KZ93", EnrichmentText.Normalize(" qx7-kz.93 "));
        Assert.Equal(string.Empty, EnrichmentText.Normalize(" - "));
        Assert.Equal(EnrichmentText.MaxLength, EnrichmentText.Normalize(new string('A', 40)).Length);
    }

    [Fact]
    public void A12_question_mark_QW45_finds_A123QW45()
    {
        Assert.True(EnrichmentText.Matches("A12?QW45", "A123QW45"));
        Assert.True(EnrichmentText.Matches("a12?qw4s", "A123QW45"));
        Assert.False(EnrichmentText.Matches("A12?QW45", "A1234QW45"));
        Assert.True(EnrichmentText.Matches("A1*45", "A1234QW45"));
        Assert.True(EnrichmentText.Matches("*QW45", "A123QW45"));
        Assert.False(EnrichmentText.Matches("*QW46", "A123QW45"));
    }

    [Fact]
    public void An_entry_without_a_wildcard_matches_only_its_folded_text()
    {
        Assert.True(EnrichmentText.Matches("A123QW45", "A123QW4S"));
        Assert.False(EnrichmentText.Matches("A123QW45", "A123QW46"));
        Assert.False(EnrichmentText.Matches(string.Empty, string.Empty));
    }

    [Fact]
    public void Without_a_wildcard_one_edit_is_found_and_ranked_after_exact()
    {
        DateTimeOffset at = new(2026, 11, 9, 8, 0, 0, TimeSpan.Zero);
        (string Text, DateTimeOffset At)[] reads =
        [
            ("A123QW46", at.AddMinutes(5)),   // one change
            ("A123QW45", at),                 // exact
            ("A123QW4", at.AddMinutes(3)),    // one deletion
            ("A123QW4S", at.AddMinutes(1)),   // exact once folded
            ("X99", at.AddMinutes(9)),        // far
        ];

        IReadOnlyList<(string Text, DateTimeOffset At)> ranked = EnrichmentText.Rank("A123QW45", reads, read => read.Text, read => read.At);

        // The last character dropped at the end is the read's commonest slip (the plates consensus spike), so it ranks before a change.
        Assert.Equal(["A123QW4S", "A123QW45", "A123QW4", "A123QW46"], ranked.Select(read => read.Text));
        Assert.Null(EnrichmentText.Distance("A12?QW45", "A124QW46"));
        Assert.Equal(1, EnrichmentText.Distance("A123QW45", "A1230W451"));
    }

    [Fact]
    public void A_search_finds_part_of_a_plate_with_look_alikes_and_ranks_exact_prefix_part_then_one_edit_off()
    {
        // Invented plates (a part of a plate finds something; reads miss a character or swap a look-alike).
        DateTimeOffset at = new(2026, 11, 17, 8, 0, 0, TimeSpan.Zero);
        (string Text, DateTimeOffset At)[] reads =
        [
            ("K1234XY", at.AddMinutes(9)),    // holds it, newest
            ("1234XY7", at.AddMinutes(1)),    // starts with it
            ("A1234BC77", at.AddMinutes(5)),  // holds it
            ("A7234BC77", at.AddMinutes(8)),  // one look-alike off: 7 for 1
            ("A1294BC77", at.AddMinutes(6)),  // one other character off
            ("A124BC77", at.AddMinutes(4)),   // a character missing
            ("IZ34", at),                     // the text itself once folded: I as 1, Z as 2
            ("1234", at.AddMinutes(2)),       // the text itself
            ("W9876", at.AddMinutes(7)),      // far
        ];

        Assert.Equal(TextSearchMatch.Exact, EnrichmentText.SearchMatchOf("1234", "IZ34", parts: true));
        Assert.Equal(TextSearchMatch.Prefix, EnrichmentText.SearchMatchOf("1234", "1234XY7", parts: true));
        Assert.Equal(TextSearchMatch.Part, EnrichmentText.SearchMatchOf("1234", "A1234BC77", parts: true));
        Assert.Equal(TextSearchMatch.LookAlike, EnrichmentText.SearchMatchOf("1234", "A7234BC77", parts: true));
        Assert.Equal(TextSearchMatch.Near, EnrichmentText.SearchMatchOf("1234", "A1294BC77", parts: true));
        // Case and look-alikes as everywhere else: Cyrillic В and С are B and C, 8 and B fold alike, O and 0 too.
        Assert.Equal(TextSearchMatch.Part, EnrichmentText.SearchMatchOf("3вс", "A123BC77", parts: true));
        Assert.Equal(TextSearchMatch.Part, EnrichmentText.SearchMatchOf("38C7", "A123BC77", parts: true));
        Assert.Equal(TextSearchMatch.Part, EnrichmentText.SearchMatchOf("x0o", "QX00Z", parts: true));
        Assert.Null(EnrichmentText.SearchMatchOf("124", "A123BC77", parts: true));

        IReadOnlyList<(string Text, DateTimeOffset At)> ranked = EnrichmentText.Rank("1234", reads, read => read.Text, read => read.At);

        Assert.Equal(["1234", "IZ34", "1234XY7", "K1234XY", "A1234BC77", "A7234BC77", "A1294BC77", "A124BC77"], ranked.Select(read => read.Text));
    }

    [Fact]
    public void One_edit_off_a_part_is_a_character_missing_extra_or_swapped_and_the_dropped_last_digit_is_a_look_alike()
    {
        // Invented plates. The spike's one real confusion: a three-digit region read with its last digit dropped.
        Assert.Equal(new TextSearchHit(TextSearchMatch.LookAlike, 0, 8), EnrichmentText.Find("A123BC456", "A123BC45", parts: true));
        // The same character missing elsewhere is an ordinary edit.
        Assert.Equal(TextSearchMatch.Near, EnrichmentText.SearchMatchOf("A123BC456", "A13BC456", parts: true));
        // A character more inside the part, and one swapped, where it sits.
        Assert.Equal(new TextSearchHit(TextSearchMatch.Near, 1, 6), EnrichmentText.Find("12XY7", "K12XXY7", parts: true));
        Assert.Equal(new TextSearchHit(TextSearchMatch.Near, 2, 4), EnrichmentText.Find("12XY", "KK19XY", parts: true));
        Assert.Equal(new TextSearchHit(TextSearchMatch.LookAlike, 2, 4), EnrichmentText.Find("12XY", "KK72XY", parts: true));
        // Two edits are too far.
        Assert.Null(EnrichmentText.SearchMatchOf("1234", "A1994BC77", parts: true));
        Assert.Null(EnrichmentText.SearchMatchOf("A123BC77", "A1X3BCX7", parts: true));
    }

    [Fact]
    public void A_part_is_looked_for_from_three_characters_one_edit_off_from_four_and_never_with_a_wildcard()
    {
        Assert.Equal(3, EnrichmentText.PartMinLength);
        Assert.Equal(4, EnrichmentText.FuzzyMinLength);
        Assert.Equal("123", EnrichmentText.PartQuery("1-2-3"));
        Assert.Equal("A1238C", EnrichmentText.PartQuery("a123bc"));
        Assert.Null(EnrichmentText.PartQuery("12"));
        Assert.Null(EnrichmentText.PartQuery("12?"));
        Assert.Null(EnrichmentText.PartQuery("*123*"));

        // Three characters: never one edit off a part (two characters in a row, as nearly every plate holds); the whole text one off stays.
        Assert.Null(EnrichmentText.SearchMatchOf("123", "A193BC77", parts: true));
        Assert.Equal(TextSearchMatch.Near, EnrichmentText.SearchMatchOf("123", "12", parts: true));
        // Two characters stay today's whole-text search: the text itself and one character off.
        Assert.Null(EnrichmentText.SearchMatchOf("12", "A123BC77", parts: true));
        Assert.Equal(TextSearchMatch.Near, EnrichmentText.SearchMatchOf("12", "123", parts: true));
        // A wildcard is the user's own pattern: matched whole, as before.
        Assert.Null(EnrichmentText.SearchMatchOf("12?", "A123BC77", parts: true));
        Assert.Equal(TextSearchMatch.Exact, EnrichmentText.SearchMatchOf("*12?B*", "A123BC77", parts: true));
    }

    [Fact]
    public void Without_parts_a_search_match_is_the_distance_it_always_was()
    {
        Assert.Null(EnrichmentText.SearchMatchOf("123", "A123BC77", parts: false));
        Assert.Null(EnrichmentText.SearchMatchOf("A123", "A123BC77", parts: false));
        Assert.Null(EnrichmentText.SearchMatchOf("A173BC77", "A123BC777", parts: false));
        Assert.Equal(TextSearchMatch.Exact, EnrichmentText.SearchMatchOf("A123BC77", "A123BC77", parts: false));
        Assert.Equal(TextSearchMatch.Near, EnrichmentText.SearchMatchOf("A123BC7", "A123BC77", parts: false));
        // Watch-lists and Distance are unchanged: a part or one look-alike off is never a list match.
        Assert.False(EnrichmentText.Matches("123", "A123BC77"));
        Assert.False(EnrichmentText.Matches("A173BC77", "A123BC77"));
        Assert.Null(EnrichmentText.Distance("123", "A123BC77"));
    }

    [Fact]
    public void The_hit_is_where_the_folded_query_sits_in_the_text_as_stored()
    {
        Assert.Equal(new TextSearchHit(TextSearchMatch.Part, 1, 3), EnrichmentText.Find("123", "A123BC77", parts: true));
        Assert.Equal(new TextSearchHit(TextSearchMatch.Part, 3, 3), EnrichmentText.Find("38C", "A123BC77", parts: true));
        Assert.Equal(new TextSearchHit(TextSearchMatch.Prefix, 0, 3), EnrichmentText.Find("a12", "A123BC77", parts: true));
        Assert.Null(EnrichmentText.Find("999", "A123BC77", parts: true));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(8)]
    public void The_index_phrases_reach_every_text_a_search_finds(int length)
    {
        // Invented keys in a plate's shape; every text Find finds holds one of the phrases, so an index of three-character runs answers it.
        var random = new Random(length);
        const string Alphabet = "0123456789ACEHKMPTXY";
        string Key(int size) => new([.. Enumerable.Range(0, size).Select(_ => Alphabet[random.Next(Alphabet.Length)])]);
        string[] keys = [.. Enumerable.Range(0, 4000).Select(_ => Key(random.Next(5, 10)))];
        for (int round = 0; round < 25; round++)
        {
            string query = string.Concat(keys[random.Next(keys.Length)].AsSpan(0, Math.Min(length, 5)), Key(Math.Max(0, length - 5)));
            IReadOnlyList<string> phrases = EnrichmentText.CandidatePhrases(query);
            foreach (string key in keys)
            {
                if (EnrichmentText.Find(query, key, parts: true) is not null)
                {
                    Assert.True(phrases.Any(phrase => key.Contains(phrase, StringComparison.Ordinal)), $"{query} finds {key}, which holds no phrase");
                }
            }
        }
    }

    [Fact]
    public void A_plate_in_a_log_line_keeps_two_characters_each_end()
    {
        Assert.Equal("A1***45", EnrichmentText.Redact("A1 23 QW45"));
        Assert.Equal("***", EnrichmentText.Redact("AB12"));
        Assert.Equal("***", EnrichmentText.Redact(null));
    }

    [Fact]
    public void Only_vehicles_that_are_not_weak_get_plate_jobs()
    {
        ModuleTier2 plates = ModuleRegistry.Builtin().Find("plates")!.Tier2!;

        Assert.True(Tier2Tracks.Wanted(plates, DetectorLabels.Vehicle, weak: false));
        Assert.True(Tier2Tracks.Wanted(plates, "truck", weak: false));
        Assert.False(Tier2Tracks.Wanted(plates, DetectorLabels.Vehicle, weak: true));
        Assert.False(Tier2Tracks.Wanted(plates, DetectorLabels.Person, weak: false));
        Assert.Equal(("server_analytics", "plate"), plates.EventParts);
        Assert.Equal(512, plates.CropCapMiB);
    }

    [Fact]
    public void The_plate_event_kind_is_a_switch_of_its_own()
    {
        Assert.True(EventRecordPaths.IsValid("events.record.server_analytics.plate"));
        Assert.True(EventRecordPaths.DefaultOf("events.record.server_analytics.plate", detectionEnabled: true));
        Assert.False(EventRecordPaths.IsValid("events.record.server_analytics.licence"));
    }

    [Fact]
    public void The_module_event_kinds_are_the_built_in_manifests()
    {
        string[] fromManifests = [.. ModuleRegistry.Builtin().All
            .Where(module => module.Tier2?.EventParts.Source == AnalysisSources.ServerAnalytics)
            .Select(module => module.Tier2!.EventParts.Kind)
            .Distinct()
            .Order(StringComparer.Ordinal)];

        Assert.Equal(fromManifests, EventRecordPaths.ModuleKinds);
    }

    [Fact]
    public void A_tier2_block_must_name_one_of_its_event_kinds_and_settings()
    {
        ModuleManifest plates = ModuleRegistry.Builtin().Find("plates")!;
        ModuleManifest wrong = plates with { Tier2 = plates.Tier2! with { Event = "server_analytics.other", MinConfidence = "other.setting" } };

        Assert.Empty(ModuleTier2Rules.Problems(plates));
        Assert.Equal(2, ModuleTier2Rules.Problems(wrong).Count());
    }
}
