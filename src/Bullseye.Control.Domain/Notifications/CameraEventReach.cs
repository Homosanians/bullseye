using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Domain.Notifications;

/// <summary>
/// Whether a camera event can reach a notification under one camera's effective settings (or the global ones). The dispatcher and
/// the matrix's notes ask the same two questions here, so what the matrix says of detecting and counting never drifts from what is sent.
/// The dispatcher asks one more, which the notes do not show yet: <see cref="Analysis.CameraEventGate"/>, by which a camera with our
/// detector on does not alert on its own objects and motion. Its "turn on Alert" advice would be wrong there, so the gate is not folded in.
/// </summary>
public static class CameraEventReach
{
    /// <summary>
    /// False for an alarm type that the settings do not detect (<c>events.record.&lt;source&gt;.&lt;kind&gt;</c>): it makes no event,
    /// so nothing can be told. True for every other source and kind.
    /// </summary>
    public static bool IsDetected(EffectiveSettings settings, string source, string kind)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return EventClasses.Of(source, kind) != EventClasses.Alarm || settings.RecordsEvent(source, kind);
    }

    /// <summary>
    /// Whether an event of this source and kind may alert at all: a source <c>events.counted</c> can name only when it counts (is an
    /// Alert); the box's own sources always may.
    /// </summary>
    public static bool MayAlert(EffectiveSettings settings, string source, string? kind)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return !EventSourceNames.TryParse(source, out _) || settings.Counts(source, kind);
    }
}
