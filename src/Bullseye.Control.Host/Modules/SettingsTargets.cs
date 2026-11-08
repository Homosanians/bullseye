using System.Reflection;
using System.Text.Json;
using Bullseye.Control.Domain.Modules;

namespace Bullseye.Control.Host.Modules;

/// <summary>
/// The settings targets a module may contribute to: <c>src/Bullseye.Contracts/settings-targets.json</c>, embedded, the same list the
/// web app draws its <c>ModuleSettings</c> slots at.
/// </summary>
public static class SettingsTargets
{
    private const string ResourceName = "settings-targets.json";

    private static readonly Lazy<IReadOnlyList<SettingsTarget>> Shipped = new(() =>
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The settings targets are not part of this build.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    });

    /// <summary>The targets that ship with this build.</summary>
    public static IReadOnlyList<SettingsTarget> Builtin => Shipped.Value;

    /// <summary>The targets of a <c>settings-targets.json</c> text.</summary>
    public static IReadOnlyList<SettingsTarget> Parse(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return
        [
            .. document.RootElement.GetProperty("targets").EnumerateArray().Select(target => new SettingsTarget(
                target.GetProperty("id").GetString()!,
                target.GetProperty("kind").GetString() switch
                {
                    "page" => SettingsTargetKind.Page,
                    "card" => SettingsTargetKind.Card,
                    "camera" => SettingsTargetKind.CameraGroup,
                    "modules" => SettingsTargetKind.ModulePanel,
                    string other => throw new InvalidOperationException($"The settings target kind {other} is not known."),
                    null => throw new InvalidOperationException("A settings target has no kind."),
                })),
        ];
    }
}
