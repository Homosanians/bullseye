using System.Text.Json;
using Bullseye.Control.Domain.Privacy;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Control;

public class JurisdictionPresetsTests
{
    private static EffectiveSettings Defaults => BuiltInDefaults.Settings;

    private static EffectiveSettings With(Func<EffectiveSettings, EffectiveSettings> change) => change(Defaults);

    [Fact]
    public void Every_preset_is_marked_unverified()
    {
        Assert.NotEmpty(JurisdictionPresets.All);
        Assert.All(JurisdictionPresets.All, preset => Assert.False(preset.Verified));
    }

    [Fact]
    public void Every_preset_sets_only_the_privacy_settings_with_valid_values_and_names_its_sources()
    {
        string[] allowed = [SettingPaths.UnknownFaceDays, SettingPaths.FaceEmbeddingDays, SettingPaths.Audio];
        foreach (JurisdictionPreset preset in JurisdictionPresets.All)
        {
            Assert.NotEqual(JurisdictionPresets.None, preset.Id);
            Assert.False(preset.HostedSearch);
            Assert.NotEmpty(preset.Sources);
            Assert.Equal(allowed.Order(), preset.Values.Select(value => value.Path).Order());
            var problems = new List<SettingProblem>();
            SettingsLayer layer = SettingsCodec.Apply(SettingsLayer.Empty, preset.Values.ToDictionary(value => value.Path, value => value.Value), problems);
            Assert.Empty(problems);
            Assert.Empty(SettingsValidator.Validate(layer, SettingLayer.Global));
            Assert.All(preset.Values, value => Assert.False(string.IsNullOrWhiteSpace(value.Reason)));
        }

        // Owner: no middle dot in any text, and the notice says who is responsible.
        const char MiddleDot = (char)0xB7;
        IEnumerable<string> texts = JurisdictionPresets.All
            .SelectMany(preset => preset.Values.Select(value => value.Reason).Concat(preset.Sources).Append(preset.Name).Append(preset.Summary))
            .Append(JurisdictionPresets.Notice);
        Assert.All(texts, text => Assert.DoesNotContain(MiddleDot, text));
        Assert.Contains("responsible", JurisdictionPresets.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public void No_preset_changes_nothing()
    {
        Assert.Null(JurisdictionPresets.Find(JurisdictionPresets.None));
        Assert.Null(JurisdictionPresets.Find("no-such-preset"));
        Assert.Empty(JurisdictionPresets.Choose(Defaults, "eu-gdpr", JurisdictionPresets.None));
        Assert.Empty(JurisdictionPresets.Choose(Defaults, JurisdictionPresets.None, JurisdictionPresets.None));
        Assert.Empty(JurisdictionPresets.Choose(Defaults, JurisdictionPresets.None, "no-such-preset"));
    }

    [Fact]
    public void Choosing_a_preset_changes_only_values_still_at_their_starting_value()
    {
        // Face vectors were set by hand; the other two are still at the built-in starting values.
        EffectiveSettings global = With(settings => settings with { FaceEmbeddingDays = 30 });

        IReadOnlyDictionary<string, JsonElement> changes = JurisdictionPresets.Choose(global, JurisdictionPresets.None, "eu-gdpr");

        JurisdictionPreset eu = JurisdictionPresets.Find("eu-gdpr")!;
        Assert.Equal([SettingPaths.UnknownFaceDays], changes.Keys.Order());
        Assert.Equal(eu.ValueOf(SettingPaths.UnknownFaceDays).GetRawText(), changes[SettingPaths.UnknownFaceDays].GetRawText());
    }

    [Fact]
    public void Moving_to_another_preset_follows_the_values_still_at_the_first_presets_values()
    {
        JurisdictionPreset eu = JurisdictionPresets.Find("eu-gdpr")!;
        JurisdictionPreset illinois = JurisdictionPresets.Find("us-il-bipa")!;
        var problems = new List<SettingProblem>();
        SettingsLayer euLayer = SettingsCodec.Apply(SettingsLayer.Empty, eu.Values.ToDictionary(value => value.Path, value => value.Value), problems);
        EffectiveSettings atEu = SettingsResolver.Resolve(Defaults, euLayer).Settings with { FaceEmbeddingDays = 2 };

        IReadOnlyDictionary<string, JsonElement> changes = JurisdictionPresets.Choose(atEu, "eu-gdpr", "us-il-bipa");

        Assert.Equal(illinois.ValueOf(SettingPaths.UnknownFaceDays).GetRawText(), changes[SettingPaths.UnknownFaceDays].GetRawText());
        Assert.False(changes.ContainsKey(SettingPaths.FaceEmbeddingDays));
    }

    [Fact]
    public void A_longer_keep_more_sound_or_a_zero_that_means_as_long_as_the_objects_is_beyond_the_preset()
    {
        EffectiveSettings before = With(settings => settings with { Jurisdiction = "eu-gdpr" });

        Assert.Equal(
            [SettingPaths.FaceEmbeddingDays, SettingPaths.UnknownFaceDays, SettingPaths.Audio],
            JurisdictionPresets.Beyond(before, before with { UnknownFaceRetention = UnknownFaceRetention.Indefinite, FaceEmbeddingDays = 0, Audio = true }, "eu-gdpr").Order(StringComparer.Ordinal));
        Assert.Equal(
            [SettingPaths.UnknownFaceDays],
            JurisdictionPresets.Beyond(before, before with { UnknownFaceRetention = UnknownFaceRetention.OfDays(60) }, "eu-gdpr"));
    }

    [Fact]
    public void A_value_within_the_preset_or_left_as_it_was_is_not_beyond()
    {
        // Already beyond before this save: an unrelated change is never held up by it.
        EffectiveSettings before = With(settings => settings with { Jurisdiction = "eu-gdpr", Audio = true, UnknownFaceRetention = UnknownFaceRetention.OfDays(1) });

        Assert.Empty(JurisdictionPresets.Beyond(before, before with { UnknownFaceRetention = UnknownFaceRetention.OfDays(0) }, "eu-gdpr"));
        Assert.Empty(JurisdictionPresets.Beyond(before, before with { FaceEmbeddingDays = 1 }, "eu-gdpr"));
        Assert.Empty(JurisdictionPresets.Beyond(before, before with { Audio = true, FaceEmbeddingDays = 0 }, JurisdictionPresets.None));
        Assert.Empty(JurisdictionPresets.Beyond(before, before with { FaceEmbeddingDays = 0 }, "no-such-preset"));
    }

    [Fact]
    public void A_value_is_described_in_words_for_the_audit_log()
    {
        Assert.Equal("indefinitely", JurisdictionPresets.Describe(With(s => s with { UnknownFaceRetention = UnknownFaceRetention.Indefinite }), SettingPaths.UnknownFaceDays));
        Assert.Equal("3 days", JurisdictionPresets.Describe(With(s => s with { UnknownFaceRetention = UnknownFaceRetention.OfDays(3) }), SettingPaths.UnknownFaceDays));
        Assert.Equal("as long as their objects", JurisdictionPresets.Describe(With(s => s with { FaceEmbeddingDays = 0 }), SettingPaths.FaceEmbeddingDays));
        Assert.Equal("on", JurisdictionPresets.Describe(With(s => s with { Audio = true }), SettingPaths.Audio));
    }
}
