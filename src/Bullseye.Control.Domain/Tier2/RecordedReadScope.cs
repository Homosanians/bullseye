using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Domain.Tier2;

/// <summary>One of the core's own tier-2 job classes that reads recordings, and what puts it on for a camera.</summary>
/// <param name="Klass">The job class (<see cref="Tier2Classes"/>).</param>
/// <param name="Settings">The settings <paramref name="On"/> reads, beside the modules' switches.</param>
/// <param name="On">Whether the class can queue work for a camera with these settings, given the tier-2 modules.</param>
public sealed record CoreReadKind(string Klass, IReadOnlyList<string> Settings, Func<EffectiveSettings, IReadOnlyList<ModuleManifest>, bool> On);

/// <summary>Red stub: the scope as it is today, plates only.</summary>
public static class RecordedReadScope
{
    public static IReadOnlyList<string> ModuleClasses { get; } = [];

    public static IReadOnlyList<CoreReadKind> CoreKinds { get; } = [];

    public static bool Grants(EffectiveSettings settings, IReadOnlyList<ModuleManifest> modules)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Plates;
    }

    public static IReadOnlyList<string> Settings(IReadOnlyList<ModuleManifest> modules) => [SettingPaths.Plates];
}
