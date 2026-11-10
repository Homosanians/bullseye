using System.Globalization;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Domain.Modules;

/// <summary>
/// A module's own settings (its manifest's <c>settings</c>) as one camera has them, by path, in invariant text: what a tier-2 job carries
/// to the module's family on the AI host (1f Task 11), so the core passes them on without naming one. Pure.
/// </summary>
public static class ModuleSettingValues
{
    public static IReadOnlyDictionary<string, string> For(ModuleManifest manifest, EffectiveSettings settings)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(settings);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string path in manifest.Settings)
        {
            if (SettingsCodec.IsSetting(path) && Text(SettingsCodec.ValueOf(settings, path)) is { } text)
            {
                values[path] = text;
            }
        }

        return values;
    }

    private static string? Text(object? value) => value switch
    {
        null => null,
        string text => text,
        bool flag => flag ? "true" : "false",
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => JsonSerializer.Serialize(value),
    };
}
