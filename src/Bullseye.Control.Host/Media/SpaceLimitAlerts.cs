using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Media;

/// <summary>
/// Which of the media core's alerts about the space limit are health warnings: <c>retention-limit-unreachable</c>
/// for a fixed size stays only for a size that fit the disk when it was saved and that the disk later cannot hold because other
/// data grew. A size that was already over when saved (<see cref="SettingsStore.SpaceLimitWasOverWhenSaved"/>) is the Settings row's
/// to say. No room at all beside the other data (finding 1) is the disk's problem whatever the size, so it always stays.
/// </summary>
internal static class SpaceLimitAlerts
{
    /// <summary>True when the alert is left out of health and of the storage events.</summary>
    public static bool Hidden(Wire.Alert alert, Wire.StatusReply status, SettingsStore settings) =>
        alert.Kind == AlertKinds.RetentionLimitUnreachable
        && status.Storage is not { HasFilesystemBytes: true, FilesystemBytes: <= 0 }
        && settings.SpaceLimitWasOverWhenSaved();
}
