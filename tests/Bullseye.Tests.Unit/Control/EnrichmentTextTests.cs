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
        Assert.Equal(EnrichmentText.Fold("A123BC45"), EnrichmentText.Fold("A123BC4S"));
    }

    [Fact]
    public void A_russian_plate_in_cyrillic_and_in_latin_is_one_text_and_one_key()
    {
        // Synthetic, in the Russian shape: letter, three digits, two letters, region.
        const string Cyrillic = "А123ВЕ77";
        const string Latin = "A123BE77";

        Assert.Equal(Latin, EnrichmentText.Normalize(Cyrillic));
        Assert.Equal(EnrichmentText.Fold(Latin), EnrichmentText.Fold(Cyrillic));
        Assert.Equal("KMHOPCTYX", EnrichmentText.Normalize("кмнорстух"));
        Assert.True(EnrichmentText.Matches("а12?ве77", Latin));
        Assert.True(EnrichmentText.Matches("A12?BE77", Cyrillic));
        Assert.Equal("A1***77", EnrichmentText.Redact(Cyrillic));
    }

    [Fact]
    public void Normalizing_keeps_letters_and_digits_upper_case()
    {
        Assert.Equal("QX7KZ93", EnrichmentText.Normalize(" qx7-kz.93 "));
        Assert.Equal(string.Empty, EnrichmentText.Normalize(" - "));
        Assert.Equal(EnrichmentText.MaxLength, EnrichmentText.Normalize(new string('A', 40)).Length);
    }

    [Fact]
    public void A12_question_mark_BC45_finds_A123BC45()
    {
        Assert.True(EnrichmentText.Matches("A12?BC45", "A123BC45"));
        Assert.True(EnrichmentText.Matches("a12?bc4s", "A123BC45"));
        Assert.False(EnrichmentText.Matches("A12?BC45", "A1234BC45"));
        Assert.True(EnrichmentText.Matches("A1*45", "A1234BC45"));
        Assert.True(EnrichmentText.Matches("*BC45", "A123BC45"));
        Assert.False(EnrichmentText.Matches("*BC46", "A123BC45"));
    }

    [Fact]
    public void An_entry_without_a_wildcard_matches_only_its_folded_text()
    {
        Assert.True(EnrichmentText.Matches("A123BC45", "A123BC4S"));
        Assert.False(EnrichmentText.Matches("A123BC45", "A123BC46"));
        Assert.False(EnrichmentText.Matches(string.Empty, string.Empty));
    }

    [Fact]
    public void Without_a_wildcard_one_edit_is_found_and_ranked_after_exact()
    {
        DateTimeOffset at = new(2026, 11, 9, 8, 0, 0, TimeSpan.Zero);
        (string Text, DateTimeOffset At)[] reads =
        [
            ("A123BC46", at.AddMinutes(5)),   // one change
            ("A123BC45", at),                 // exact
            ("A123BC4", at.AddMinutes(3)),    // one deletion
            ("A123BC4S", at.AddMinutes(1)),   // exact once folded
            ("X99", at.AddMinutes(9)),        // far
        ];

        IReadOnlyList<(string Text, DateTimeOffset At)> ranked = EnrichmentText.Rank("A123BC45", reads, read => read.Text, read => read.At);

        Assert.Equal(["A123BC4S", "A123BC45", "A123BC46", "A123BC4"], ranked.Select(read => read.Text));
        Assert.Null(EnrichmentText.Distance("A12?BC45", "A124BC46"));
        Assert.Equal(1, EnrichmentText.Distance("A123BC45", "A1238C451"));
    }

    [Fact]
    public void A_plate_in_a_log_line_keeps_two_characters_each_end()
    {
        Assert.Equal("A1***45", EnrichmentText.Redact("A1 23 BC45"));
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
