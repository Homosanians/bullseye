using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Domain.Privacy;

/// <summary>One starting value of a preset: the setting, its value as the settings API takes it, and why.</summary>
public sealed record PresetValue(string Path, JsonElement Value, string Reason);

/// <summary>
/// A jurisdiction preset (1h D12): starting values for the privacy settings, what it rests on, and whether a qualified person has checked
/// it (<see cref="Verified"/>, false for every preset until someone does). Hosted search is never allowed today; the field says so.
/// </summary>
public sealed record JurisdictionPreset(
    string Id,
    string Name,
    bool Verified,
    bool HostedSearch,
    string Summary,
    IReadOnlyList<PresetValue> Values,
    IReadOnlyList<string> Sources)
{
    /// <summary>The preset's value of <paramref name="path"/>; it sets every path of <see cref="JurisdictionPresets.Paths"/>.</summary>
    public JsonElement ValueOf(string path) => Values.Single(value => string.Equals(value.Path, path, StringComparison.Ordinal)).Value;
}

/// <summary>
/// The jurisdiction presets (1h D12), data in <c>presets.json</c>. A preset suggests and warns and never locks: choosing one sets the values
/// still at their starting value (<see cref="Choose"/>), and a save that takes a value past the preset is held for a confirmation
/// (<see cref="Beyond"/>). <c>privacy.jurisdiction</c> holds the preset's id; <see cref="None"/>, and any id no preset has, is no preset.
/// </summary>
public static class JurisdictionPresets
{
    /// <summary>No preset: nothing suggested, nothing beyond.</summary>
    public const string None = "none";

    /// <summary>The settings a preset gives a starting value to, each with an order from the least kept to the most.</summary>
    public static IReadOnlyList<string> Paths { get; } = [SettingPaths.UnknownFaceDays, SettingPaths.FaceEmbeddingDays, SettingPaths.Audio];

    private static readonly (string Notice, IReadOnlyList<JurisdictionPreset> Presets) Loaded = Load();

    /// <summary>What every preset is and is not: not legal advice, not checked, and the owner's responsibility.</summary>
    public static string Notice => Loaded.Notice;

    /// <summary>Every preset, in the file's order.</summary>
    public static IReadOnlyList<JurisdictionPreset> All => Loaded.Presets;

    /// <summary>The preset with the id; null for <see cref="None"/>, null and an unknown id.</summary>
    public static JurisdictionPreset? Find(string? id) =>
        All.FirstOrDefault(preset => string.Equals(preset.Id, id, StringComparison.Ordinal));

    /// <summary>
    /// What choosing <paramref name="to"/> after <paramref name="from"/> sets in the global layer: each value of <paramref name="to"/> whose
    /// setting is still at its starting value, that of <paramref name="from"/> or, with no preset, the built-in one. A value someone set stays.
    /// No preset sets nothing.
    /// </summary>
    /// <param name="global">The global settings as they are before the choice.</param>
    public static IReadOnlyDictionary<string, JsonElement> Choose(EffectiveSettings global, string? from, string? to)
    {
        ArgumentNullException.ThrowIfNull(global);
        var changes = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (Find(to) is not { } next)
        {
            return changes;
        }

        JurisdictionPreset? previous = Find(from);
        foreach (string path in Paths)
        {
            long starting = previous is null ? Rank(BuiltInDefaults.Settings, path) : Rank(path, previous.ValueOf(path));
            long wanted = Rank(path, next.ValueOf(path));
            long now = Rank(global, path);
            if (now == starting && now != wanted)
            {
                changes[path] = next.ValueOf(path);
            }
        }

        return changes;
    }

    /// <summary>
    /// The settings a save takes beyond <paramref name="preset"/>: changed by it, and kept longer (or sound on) than the preset's value. A
    /// value that was beyond already and is left as it was is not listed: no save is held up by what it does not change.
    /// </summary>
    public static IReadOnlyList<string> Beyond(EffectiveSettings before, EffectiveSettings after, string? preset)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        if (Find(preset) is not { } chosen)
        {
            return [];
        }

        return
        [
            .. Paths.Where(path => Rank(after, path) != Rank(before, path) && Rank(after, path) > Rank(path, chosen.ValueOf(path))),
        ];
    }

    /// <summary>The value of <paramref name="path"/> in words, for the audit log: days, "indefinitely", "on" or "off". Never face data.</summary>
    public static string Describe(EffectiveSettings settings, string path)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return path switch
        {
            SettingPaths.UnknownFaceDays => settings.UnknownFaceRetention.IsIndefinite ? "indefinitely" : Days(settings.UnknownFaceRetention.Days),
            SettingPaths.FaceEmbeddingDays => settings.FaceEmbeddingDays == 0 ? "as long as their objects" : Days(settings.FaceEmbeddingDays),
            SettingPaths.Audio => settings.Audio ? "on" : "off",
            _ => throw new ArgumentException($"{path} is not a preset's setting.", nameof(path)),
        };
    }

    private static string Days(int days) => string.Create(CultureInfo.InvariantCulture, $"{days} {(days == 1 ? "day" : "days")}");

    // How much a value keeps, comparable within one path: a longer keep and sound on rank higher. Indefinite unknown faces and face vectors
    // kept as long as their objects (0) rank above any number of days.
    private static long Rank(EffectiveSettings settings, string path) => path switch
    {
        SettingPaths.UnknownFaceDays => settings.UnknownFaceRetention.IsIndefinite ? long.MaxValue : settings.UnknownFaceRetention.Days,
        SettingPaths.FaceEmbeddingDays => settings.FaceEmbeddingDays == 0 ? long.MaxValue : settings.FaceEmbeddingDays,
        SettingPaths.Audio => settings.Audio ? 1 : 0,
        _ => throw new ArgumentException($"{path} is not a preset's setting.", nameof(path)),
    };

    private static long Rank(string path, JsonElement value)
    {
        var problems = new List<SettingProblem>();
        SettingsLayer layer = SettingsCodec.Apply(SettingsLayer.Empty, new Dictionary<string, JsonElement> { [path] = value }, problems);
        return problems.Count == 0
            ? Rank(SettingsResolver.Resolve(BuiltInDefaults.Settings, layer).Settings, path)
            : throw new InvalidOperationException($"A preset's value of {path} is not one the setting takes.");
    }

    private static (string, IReadOnlyList<JurisdictionPreset>) Load()
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Privacy/presets.json")
            ?? throw new InvalidOperationException("The jurisdiction presets are not in the build.");
        using JsonDocument document = JsonDocument.Parse(stream);
        JsonElement root = document.RootElement;
        var presets = new List<JurisdictionPreset>();
        foreach (JsonElement preset in root.GetProperty("presets").EnumerateArray())
        {
            var loaded = new JurisdictionPreset(
                preset.GetProperty("id").GetString()!,
                preset.GetProperty("name").GetString()!,
                preset.GetProperty("verified").GetBoolean(),
                preset.GetProperty("hostedSearch").GetBoolean(),
                preset.GetProperty("summary").GetString()!,
                [
                    .. preset.GetProperty("values").EnumerateArray().Select(value => new PresetValue(
                        value.GetProperty("path").GetString()!,
                        value.GetProperty("value").Clone(),
                        value.GetProperty("reason").GetString()!)),
                ],
                [.. preset.GetProperty("sources").EnumerateArray().Select(source => source.GetString()!)]);
            if (loaded.Values.Select(value => value.Path).Order(StringComparer.Ordinal).SequenceEqual(Paths.Order(StringComparer.Ordinal)) is false)
            {
                throw new InvalidOperationException($"The preset {loaded.Id} must set exactly the preset settings.");
            }

            presets.Add(loaded);
        }

        return (root.GetProperty("notice").GetString()!, presets);
    }
}
