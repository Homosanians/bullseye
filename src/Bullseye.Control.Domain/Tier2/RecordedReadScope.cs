using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Domain.Tier2;

/// <summary>One of the core's own tier-2 job classes that reads recordings, and what puts it on for a camera.</summary>
/// <param name="Klass">The job class (<see cref="Tier2Classes"/>).</param>
/// <param name="Settings">The settings <paramref name="On"/> reads, beside the modules' switches.</param>
/// <param name="On">Whether the class can queue work for a camera with these settings, given the tier-2 modules.</param>
public sealed record CoreReadKind(string Klass, IReadOnlyList<string> Settings, Func<EffectiveSettings, IReadOnlyList<ModuleManifest>, bool> On);

/// <summary>
/// The one list of what reads a camera's recordings, and so of the cameras the media core lets the AI host read (<c>CameraSettings.tier2_reads</c>,
/// the interim scope until signed grants alone decide). Every tier-2 job reads recordings: a module's own jobs (<see cref="ModuleClasses"/>) where
/// its switch is on, and the core's (<see cref="CoreKinds"/>) where their settings put them on; besides them the analysis replay (<see cref="Replay"/>),
/// which may read any camera. A new job class, a new tier-2 module, a new switch or a new kind of read grant fails <c>RecordedReadScopeTests</c> until it
/// is listed here and bound to the push.
/// </summary>
public static class RecordedReadScope
{
    /// <summary>The classes a module's own jobs are queued under: each is on for a camera where the module's switch is.</summary>
    public static IReadOnlyList<string> ModuleClasses { get; } = [Tier2Classes.Alert, Tier2Classes.Detection, Tier2Classes.Reindex, Tier2Classes.Catchup];

    /// <summary>The core's own classes, each with what puts it on.</summary>
    public static IReadOnlyList<CoreReadKind> CoreKinds { get; } =
    [
        // The second look at skipped frames (detection.recheck_skipped): queued while the detector and the option are both on.
        new(Tier2Classes.Recheck, [SettingPaths.DetectionEnabled, SettingPaths.DetectionRecheckSkipped],
            (settings, _) => settings is { DetectionEnabled: true, DetectionRecheckSkipped: true }),

        // The offset measurement (1f Task 8) serves the modules' jobs on the main stream: on wherever one of them is.
        new(Tier2Classes.Offset, [], (settings, modules) => AnyModuleOn(settings, modules)),
    ];

    /// <summary>
    /// The analysis replay (<c>POST devices/{id}/replay</c>): an administrator runs a span of any camera's recording through its analysis again, the
    /// detector turned on for the replay alone. No switch is its precondition, so it opens the recordings of every camera the media core runs; each of
    /// its reads is still bounded by the signed grant it carries (that camera, both streams over the span, minutes long, audited).
    /// </summary>
    public const string Replay = "replay";

    /// <summary>Every reader of recordings: each job class, and the replay. Every way the control host signs a read grant is for one of them.</summary>
    public static IReadOnlyList<string> Readers { get; } = [.. ModuleClasses, .. CoreKinds.Select(kind => kind.Klass), Replay];

    /// <summary>
    /// Whether a camera's recordings may be read: a queued job that reads them is on (<see cref="JobsRead"/>), or a replay may be started, which it
    /// always may. So every camera the media core runs is open, and the grant each read carries is what bounds the read.
    /// </summary>
    public static bool Grants(EffectiveSettings settings, IReadOnlyList<ModuleManifest> modules) => JobsRead(settings, modules) || ReplayOn(settings);

    /// <summary>Whether an analysis replay may read the camera: always (see <see cref="Replay"/>).</summary>
    public static bool ReplayOn(EffectiveSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return true;
    }

    /// <summary>Whether any queued job that reads recordings is on for a camera with these settings: with none, no queued job reads it (least privilege).</summary>
    public static bool JobsRead(EffectiveSettings settings, IReadOnlyList<ModuleManifest> modules)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(modules);
        return AnyModuleOn(settings, modules) || CoreKinds.Any(kind => kind.On(settings, modules));
    }

    /// <summary>Every setting <see cref="Grants"/> reads, a coming-later module's switch included so its push is wired when it ships: a change to any of them must push a configuration.</summary>
    public static IReadOnlyList<string> Settings(IReadOnlyList<ModuleManifest> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        return [.. modules.Where(module => module.Tier2 is not null).Select(module => module.Switch.Setting).Concat(CoreKinds.SelectMany(kind => kind.Settings)).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>A tier-2 module switched on: one still coming later (faces) queues nothing, so a switch stored on for it opens nothing.</summary>
    private static bool AnyModuleOn(EffectiveSettings settings, IReadOnlyList<ModuleManifest> modules) =>
        modules.Any(module => module.Tier2 is not null && !module.ComingLater && ModuleState.IsOnIn(module, settings));
}
